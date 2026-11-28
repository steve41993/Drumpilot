using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Drumpilot.App.Views;

/// <summary>The mixer button and its channel strips (#108); the play view and the alignment page (#147) share it.</summary>
public partial class MixerControl : UserControl
{
    public static readonly StyledProperty<string?> TipProperty = AvaloniaProperty.Register<MixerControl, string?>(nameof(Tip));
    public static readonly StyledProperty<PlacementMode> PlacementProperty =
        AvaloniaProperty.Register<MixerControl, PlacementMode>(nameof(Placement), PlacementMode.TopEdgeAlignedRight);

    public MixerControl() => InitializeComponent();

    /// <summary>The button's tooltip (with its shortcut).</summary>
    public string? Tip { get => GetValue(TipProperty); set => SetValue(TipProperty, value); }

    /// <summary>Where the strips unfold: above the button (play view) or below it (alignment page).</summary>
    public PlacementMode Placement { get => GetValue(PlacementProperty); set => SetValue(PlacementProperty, value); }

    /// <summary>A small gap between the button and the strips, on the side they unfold to.</summary>
    public double PopupOffset => Placement is PlacementMode.TopEdgeAlignedRight or PlacementMode.TopEdgeAlignedLeft or PlacementMode.Top ? -8 : 8;
}
