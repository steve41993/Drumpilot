using Avalonia.Input;
using Avalonia.Interactivity;

namespace Drumpilot.App.Commands;

/// <summary>
/// Runs shortcuts before the focused control sees the key (tunnel), so they work wherever the focus is. A key that ran a
/// shortcut also has its key-up swallowed: a Button clicks on the key-up of Space, so otherwise Space would play and click the
/// last used button too, e.g. the tempo "+" (#115).
/// </summary>
public static class ShortcutKeys
{
    /// <param name="run">Runs the shortcut of a key-down, if any; true if one ran (the key is then handled).</param>
    public static void Attach(InputElement window, Func<KeyEventArgs, bool> run)
    {
        Key? ran = null;
        window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (run(e))
            {
                e.Handled = true;
                ran = e.Key;
            }
        }, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key == ran)
            {
                e.Handled = true;
                ran = null;
            }
        }, RoutingStrategies.Tunnel);
    }
}
