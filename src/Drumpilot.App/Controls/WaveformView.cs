using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Drumpilot.App.ViewModels;
using Drumpilot.Audio;

namespace Drumpilot.App.Controls;

/// <summary>
/// The waveform of a backing track with the song's bar lines over it (#64): a window of <see cref="ViewLengthMs"/> from
/// <see cref="ViewStartMs"/>, pinned bars highlighted, the playhead. A bar line can be dragged onto its downbeat
/// (<see cref="BarDragged"/>); a click elsewhere reports its time (<see cref="Clicked"/>).
/// </summary>
public sealed class WaveformView : Control
{
    public static readonly StyledProperty<BackingTrack?> TrackProperty = AvaloniaProperty.Register<WaveformView, BackingTrack?>(nameof(Track));
    public static readonly StyledProperty<double> ViewStartMsProperty = AvaloniaProperty.Register<WaveformView, double>(nameof(ViewStartMs));
    public static readonly StyledProperty<double> ViewLengthMsProperty = AvaloniaProperty.Register<WaveformView, double>(nameof(ViewLengthMs), 8000);
    public static readonly StyledProperty<IReadOnlyList<WaveBarLine>?> BarLinesProperty = AvaloniaProperty.Register<WaveformView, IReadOnlyList<WaveBarLine>?>(nameof(BarLines));
    public static readonly StyledProperty<double?> PlayheadMsProperty = AvaloniaProperty.Register<WaveformView, double?>(nameof(PlayheadMs));
    public static readonly StyledProperty<int?> SelectedBarProperty = AvaloniaProperty.Register<WaveformView, int?>(nameof(SelectedBar));
    public static readonly StyledProperty<double?> CursorMsProperty = AvaloniaProperty.Register<WaveformView, double?>(nameof(CursorMs));

    private const double PeakMs = 5;
    private float[] _peaks = [];
    private (int Bar, double Ms)? _drag;

    static WaveformView()
    {
        AffectsRender<WaveformView>(TrackProperty, ViewStartMsProperty, ViewLengthMsProperty, BarLinesProperty, PlayheadMsProperty, SelectedBarProperty, CursorMsProperty);
    }

    public BackingTrack? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public double ViewStartMs { get => GetValue(ViewStartMsProperty); set => SetValue(ViewStartMsProperty, value); }
    public double ViewLengthMs { get => GetValue(ViewLengthMsProperty); set => SetValue(ViewLengthMsProperty, value); }
    public IReadOnlyList<WaveBarLine>? BarLines { get => GetValue(BarLinesProperty); set => SetValue(BarLinesProperty, value); }
    public double? PlayheadMs { get => GetValue(PlayheadMsProperty); set => SetValue(PlayheadMsProperty, value); }
    public int? SelectedBar { get => GetValue(SelectedBarProperty); set => SetValue(SelectedBarProperty, value); }

    /// <summary>Where playback starts (#140), drawn as a dashed line.</summary>
    public double? CursorMs { get => GetValue(CursorMsProperty); set => SetValue(CursorMsProperty, value); }

    /// <summary>A bar line was dragged to a time of the recording: pin the bar there.</summary>
    public event EventHandler<(int Bar, double Ms)>? BarDragged;

    /// <summary>A click away from the bar lines, at a time of the recording.</summary>
    public event EventHandler<double>? Clicked;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TrackProperty)
            _peaks = Peaks(Track);
    }

    // The loudest sample of every 5 ms, so drawing a window never reads the whole recording.
    private static float[] Peaks(BackingTrack? track)
    {
        if (track is null)
            return [];
        var samples = track.Samples;
        var perPeak = Math.Max(1, (int)(track.SampleRate * PeakMs / 1000));
        var peaks = new float[(int)(track.Frames / perPeak) + 1];
        for (var frame = 0L; frame < track.Frames; frame++)
        {
            var value = Math.Max(Math.Abs(samples[(int)(2 * frame)]), Math.Abs(samples[(int)(2 * frame + 1)]));
            ref var peak = ref peaks[frame / perPeak];
            if (value > peak)
                peak = value;
        }
        return peaks;
    }

    private double X(double ms) => (ms - ViewStartMs) / ViewLengthMs * Bounds.Width;
    private double Ms(double x) => ViewStartMs + x / Math.Max(1, Bounds.Width) * ViewLengthMs;

    private IBrush Brush(string key, Color fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : new SolidColorBrush(fallback);

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        context.FillRectangle(Brush("PaperBrush", Colors.White), new Rect(Bounds.Size));
        var mid = height / 2;
        var wave = new Pen(Brush("EarlyBrush", Colors.SteelBlue), 1);
        if (_peaks.Length > 0)
            for (var x = 0; x < width; x++)
            {
                var from = (int)(Ms(x) / PeakMs);
                var to = Math.Max(from + 1, (int)(Ms(x + 1) / PeakMs));
                float peak = 0;
                for (var i = Math.Max(0, from); i < Math.Min(_peaks.Length, to); i++)
                    peak = Math.Max(peak, _peaks[i]);
                if (peak > 0)
                    context.DrawLine(wave, new Point(x + 0.5, mid - peak * mid * 0.95), new Point(x + 0.5, mid + peak * mid * 0.95));
            }

        // Bar lines: pinned ones in the accent colour, the selected one thicker; a number where there is room.
        var muted = Brush("MutedBrush", Colors.Gray);
        var accent = Brush("AccentBrush", Colors.OrangeRed);
        var ink = Brush("InkBrush", Colors.Black);
        double lastLabel = double.NegativeInfinity;
        foreach (var line in BarLines ?? [])
        {
            var ms = _drag is { } d && d.Bar == line.Bar ? d.Ms : line.AudioMs;
            var x = X(ms);
            if (x < -1 || x > width + 1)
                continue;
            var selected = SelectedBar == line.Bar;
            var pen = new Pen(line.IsAnchor || _drag?.Bar == line.Bar ? accent : muted, selected ? 3 : line.IsAnchor ? 2 : 1);
            context.DrawLine(pen, new Point(x, 14), new Point(x, height));
            if (x - lastLabel > 26 || line.IsAnchor)
            {
                var label = new FormattedText((line.Bar + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    Typeface.Default, 10, line.IsAnchor ? accent : ink);
                context.DrawText(label, new Point(x + 2, 0));
                lastLabel = x;
            }
        }
        if (CursorMs is { } cursor && X(cursor) is var cx && cx >= 0 && cx <= width)
            context.DrawLine(new Pen(Brush("PerfectBrush", Colors.SeaGreen), 2, new DashStyle([3, 3], 0)), new Point(cx, 0), new Point(cx, height));
        if (PlayheadMs is { } head && X(head) is var px && px >= 0 && px <= width)
            context.DrawLine(new Pen(Brush("MissedBrush", Colors.Red), 2), new Point(px, 0), new Point(px, height));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var x = e.GetPosition(this).X;
        var near = (BarLines ?? []).Select(l => (Line: l, Distance: Math.Abs(X(l.AudioMs) - x))).Where(l => l.Distance <= 6).OrderBy(l => l.Distance).FirstOrDefault();
        if (near.Line is { } line)
        {
            _drag = (line.Bar, line.AudioMs);
            e.Pointer.Capture(this);
        }
        else
            Clicked?.Invoke(this, Ms(x));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag is { } drag)
        {
            _drag = (drag.Bar, Ms(e.GetPosition(this).X));
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag is { } drag)
        {
            _drag = null;
            e.Pointer.Capture(null);
            BarDragged?.Invoke(this, drag);
        }
    }
}
