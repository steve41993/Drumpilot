#if DEBUG
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Drumpilot.App.Dev;

/// <summary>
/// A real mouse click for the dev tools (#191): the cursor moves onto the control, rests there (a tooltip opens), and the button goes
/// down and up through Windows input (<c>SendInput</c>), so the click passes hit testing, focus, tooltips and the shortcut handling as a
/// user's does. Unlike <see cref="DevControls.Click"/>, which runs the control's handlers directly. The press, the release and the
/// button's Click are traced, with who handled them.
/// </summary>
internal static class DevPointer
{
    public static async Task<object> ClickAsync(IEnumerable<Window> windows, string target, int index, int hoverMs, CancellationToken ct)
    {
        var trace = new List<string>();
        var (control, point, detach) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var found = DevControls.Find(windows, target, index);
            // A popup (#161: the tag suggestions) belongs to the window it opened from.
            var top = TopLevel.GetTopLevel(found);
            var window = top as Window ?? (top as Avalonia.Controls.Primitives.PopupRoot)?.ParentTopLevel as Window
                ?? throw new InvalidOperationException("The control is in no window.");
            window.Activate(); // input goes to the foreground window
            var center = found.PointToScreen(new Point(found.Bounds.Width / 2, found.Bounds.Height / 2));
            string Who(object? source) => source is Control c ? $"{c.GetType().Name}{(string.IsNullOrEmpty(c.Name) ? "" : "#" + c.Name)}" : source?.GetType().Name ?? "?";
            void Log(string what, RoutedEventArgs e) => trace.Add($"{what}: source {Who(e.Source)}, handled {e.Handled}");
            EventHandler<PointerPressedEventArgs> windowPressed = (_, e) => Log("window pressed (tunnel)", e);
            EventHandler<PointerPressedEventArgs> pressed = (_, e) => Log("control pressed", e);
            EventHandler<PointerReleasedEventArgs> released = (_, e) => Log("control released", e);
            EventHandler<RoutedEventArgs> clicked = (_, e) => Log("button Click", e);
            window.AddHandler(InputElement.PointerPressedEvent, windowPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            found.AddHandler(InputElement.PointerPressedEvent, pressed, RoutingStrategies.Bubble, handledEventsToo: true);
            found.AddHandler(InputElement.PointerReleasedEvent, released, RoutingStrategies.Bubble, handledEventsToo: true);
            if (found is Button button)
                button.Click += clicked;
            void Detach()
            {
                window.RemoveHandler(InputElement.PointerPressedEvent, windowPressed);
                found.RemoveHandler(InputElement.PointerPressedEvent, pressed);
                found.RemoveHandler(InputElement.PointerReleasedEvent, released);
                if (found is Button b)
                    b.Click -= clicked;
            }
            return (found, center, (Action)Detach);
        });

        Move(point.X, point.Y);
        await Task.Delay(Math.Clamp(hoverMs, 0, 5000), ct); // the UI thread runs meanwhile: hover states, the tooltip
        var tooltipOpen = await Dispatcher.UIThread.InvokeAsync(() => ToolTip.GetIsOpen(control));
        Button(down: true);
        await Task.Delay(30, ct);
        Button(down: false);
        await Task.Delay(300, ct); // the input is processed on the UI thread
        await Dispatcher.UIThread.InvokeAsync(detach);
        var described = await Dispatcher.UIThread.InvokeAsync(() => DevControls.Describe(control)); // controls belong to the UI thread
        return new { Target = described, Screen = new { point.X, point.Y }, TooltipOpenBeforeClick = tooltipOpen, Trace = trace };
    }

    // Absolute positions are 0–65535 across the virtual screen.
    private static void Move(int x, int y)
    {
        var (left, top) = (GetSystemMetrics(76), GetSystemMetrics(77)); // SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN
        var (width, height) = (GetSystemMetrics(78), GetSystemMetrics(79));
        Send(new MouseInput
        {
            Dx = (int)Math.Round((x - left) * 65535.0 / Math.Max(1, width - 1)),
            Dy = (int)Math.Round((y - top) * 65535.0 / Math.Max(1, height - 1)),
            Flags = 0x0001 | 0x8000 | 0x4000, // MOVE | ABSOLUTE | VIRTUALDESK
        });
    }

    private static void Button(bool down) => Send(new MouseInput { Flags = down ? 0x0002u : 0x0004u }); // LEFTDOWN / LEFTUP

    private static void Send(MouseInput mouse)
    {
        var input = new Input { Type = 0, Mouse = mouse };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException($"SendInput failed ({Marshal.GetLastWin32Error()}).");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse; // the union's largest member on x64 is MOUSEINPUT
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
#endif
