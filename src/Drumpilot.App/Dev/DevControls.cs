#if DEBUG
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Drumpilot.App.Dev;

/// <summary>
/// Finds and operates the visible interactive controls of all app windows (popups included) for the dev MCP tools
/// <c>get_controls</c>, <c>click</c> and <c>set_value</c> (#109). A control is found by its x:Name, automation name, label
/// (the text label in front of it, e.g. "DRIVER"), its own text or its tooltip, compared without case.
/// </summary>
internal static class DevControls
{
    /// <param name="Size">The rendered size "width×height" in device-independent pixels (#189: consistent control heights).</param>
    public sealed record Info(string Type, string? Name, string? Label, string? Text, string? Value, bool Enabled, string? ToolTip, string? Size = null);

    public static IEnumerable<Control> Visible(IEnumerable<Window> windows) =>
        windows.SelectMany(w => w.GetVisualDescendants().Concat(OpenPopups(w).SelectMany(p => p.GetVisualDescendants().Prepend(p)))).OfType<Control>()
            .Where(c => IsInteractive(c) && c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0);

    // A flyout opens in a popup window of its own, outside the window's visual tree (overlay popups are inside it): what it shows.
    // A menu flyout (#169: the drum removal menu) has no content of its own; its items are in its popup, which is not public.
    // An open submenu (#76: New from preset) is a popup of its own again, inside the menu's popup.
    // A control's own open popup (#161: the suggestions of the tag box) is outside the window's visual tree too.
    private static IEnumerable<Visual> OpenPopups(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Select(b => b.Flyout).OfType<PopupFlyoutBase>().Where(f => f.IsOpen)
            .Select(f => f is Flyout { Content: Visual content } ? content : PopupOf(f)?.Child).OfType<Visual>()
            .Concat(window.GetVisualDescendants().OfType<AutoCompleteBox>().SelectMany(a => a.GetVisualDescendants().OfType<Popup>())
                .Where(p => p.IsOpen).Select(p => p.Child).OfType<Visual>())
            .SelectMany(WithSubmenus);

    private static IEnumerable<Visual> WithSubmenus(Visual popup) =>
        popup.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsSubMenuOpen)
            .SelectMany(m => m.GetVisualDescendants().OfType<Popup>()).Select(p => p.Child).OfType<Visual>()
            .SelectMany(WithSubmenus).Prepend(popup);

    private static readonly System.Reflection.PropertyInfo? PopupProperty =
        typeof(PopupFlyoutBase).GetProperty("Popup", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

    private static Popup? PopupOf(PopupFlyoutBase flyout) => PopupProperty?.GetValue(flyout) as Popup;

    public static Info Describe(Control c) => new(c.GetType().Name, string.IsNullOrEmpty(c.Name) ? null : c.Name, Label(c), Text(c), Value(c),
        c.IsEffectivelyEnabled, ToolTip.GetTip(c) as string,
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(c.Bounds.Width)}×{Math.Round(c.Bounds.Height)}"));

    public static Control Find(IEnumerable<Window> windows, string target, int index)
    {
        var candidates = Visible(windows).ToList();
        bool Is(string? s) => s is not null && string.Equals(s.Trim(), target.Trim(), StringComparison.OrdinalIgnoreCase);
        var matches = candidates.Where(c => Is(c.Name) || Is(AutomationProperties.GetName(c)) || Is(Label(c)) || Is(Text(c))).ToList();
        if (matches.Count == 0)
            matches = candidates.Where(c => Is(ToolTip.GetTip(c) as string)
                                            || (Text(c) ?? "").Contains(target, StringComparison.OrdinalIgnoreCase)).ToList();
        if (index < matches.Count)
            return matches[index];
        throw new ArgumentException(matches.Count == 0
            ? $"No visible control matches '{target}'. Use get_controls."
            : $"Only {matches.Count} controls match '{target}' (index {index}).");
    }

    public static string Click(Control control)
    {
        switch (control)
        {
            case ToggleButton toggle: // CheckBox, ToggleSwitch, toggle buttons
                toggle.IsChecked = toggle.IsChecked != true;
                return $"{Describe(control).Text ?? control.GetType().Name}: {(toggle.IsChecked == true ? "on" : "off")}";
            case Button { Flyout: { } flyout } withFlyout:
                flyout.ShowAt(withFlyout); // split and menu buttons open their menu, as a real click does
                return $"opened the menu of {Describe(control).Text ?? control.Name}";
            case MenuItem { ItemCount: > 0 } parent:
                parent.IsSubMenuOpen = true; // a submenu opens, as hovering it does
                return $"opened the submenu {parent.Header}";
            case MenuItem menuItem:
                menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                if (menuItem.Command is { } menuCommand && menuCommand.CanExecute(menuItem.CommandParameter))
                    menuCommand.Execute(menuItem.CommandParameter);
                return $"chose {menuItem.Header}";
            case Button button:
                // Focus, click handlers (code-behind) and the bound command, as a real click would do them.
                button.Focus();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (button.Command is { } command && command.CanExecute(button.CommandParameter))
                    command.Execute(button.CommandParameter);
                return $"clicked {Describe(control).Text ?? control.Name}";
            case ListBoxItem item:
                item.IsSelected = true;
                return $"selected {Text(item)}";
            default:
                throw new ArgumentException($"A {control.GetType().Name} cannot be clicked; use set_value.");
        }
    }

    public static string SetValue(Control control, string value)
    {
        switch (control)
        {
            case ComboBox combo:
                var items = combo.Items.Cast<object?>().ToList();
                var match = items.FirstOrDefault(i => string.Equals(ItemText(i), value, StringComparison.OrdinalIgnoreCase))
                            ?? items.FirstOrDefault(i => ItemText(i)?.Contains(value, StringComparison.OrdinalIgnoreCase) == true)
                            ?? throw new ArgumentException($"No item '{value}'. Items: {string.Join(" | ", items.Select(ItemText))}");
                combo.SelectedItem = match;
                return $"selected {ItemText(match)}";
            case Slider slider:
                slider.Value = double.Parse(value, CultureInfo.InvariantCulture);
                return $"value {slider.Value}";
            case AutoCompleteBox auto:
                // Typed text: the suggestions open as when typing (#161); Enter or a click on one adds it.
                auto.Focus();
                auto.Text = value;
                return $"text '{value}'";
            case TextBox box:
                // As a user: focus the box, type, leave it (its LostFocus handlers run, e.g. the tempo box #116).
                box.Focus();
                box.Text = value;
                BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
                box.RaiseEvent(new Avalonia.Input.FocusChangedEventArgs(Avalonia.Input.InputElement.LostFocusEvent));
                return $"text '{value}'";
            case ToggleButton toggle:
                toggle.IsChecked = bool.Parse(value);
                return $"{(toggle.IsChecked == true ? "on" : "off")}";
            default:
                throw new ArgumentException($"A {control.GetType().Name} has no value to set.");
        }
    }

    private static bool IsInteractive(Control c) =>
        c is Button or ToggleButton or ComboBox or Slider or TextBox or AutoCompleteBox or MenuItem or ListBoxItem && c is not ComboBoxItem;

    private static string? Value(Control c) => c switch
    {
        ToggleButton t => t.IsChecked == true ? "on" : "off",
        ComboBox combo => ItemText(combo.SelectedItem),
        Slider s => s.Value.ToString("0.##", CultureInfo.InvariantCulture),
        TextBox box => box.Text,
        AutoCompleteBox auto => auto.Text,
        ListBoxItem item => item.IsSelected ? "selected" : null,
        _ => null,
    };

    // The visible text inside a control (button captions, list entries), joined.
    private static string? Text(Control c)
    {
        if (c is TextBox or ComboBox or Slider or AutoCompleteBox)
            return null;
        var texts = c.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Select(t => t.Text ?? string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? []))
            .Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
        return texts.Count == 0 ? null : string.Join(" ", texts).Trim();
    }

    // The nearest text label in front of the control within its panel (or its parent's), e.g. the field label "DRIVER".
    private static string? Label(Control c)
    {
        if (AutomationProperties.GetName(c) is { Length: > 0 } automation)
            return automation;
        Control? child = c;
        for (var level = 0; level < 3 && child?.Parent is Panel panel; level++, child = panel)
        {
            var before = panel.Children.TakeWhile(x => x != child).OfType<TextBlock>().LastOrDefault();
            if (before?.Text is { Length: > 0 } text)
                return text;
        }
        return null;
    }

    private static string? ItemText(object? item) => item switch
    {
        null => null,
        string s => s,
        _ => item.GetType().GetProperty("Label")?.GetValue(item) as string ?? item.ToString(),
    };
}
#endif
