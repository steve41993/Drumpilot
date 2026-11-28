using AlphaTab;
using ArrayBuffer = AlphaTab.Core.EcmaScript.ArrayBuffer;
using AlphaTab.Rendering;
using Drumpilot.Core.Music;
using SkiaImage = AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage;

namespace Drumpilot.Notation;

public readonly record struct LayoutRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;
}

public enum NotationLayoutMode
{
    /// <summary>Systems stacked like sheet music (play view page mode, editor).</summary>
    Page,

    /// <summary>One long system for the horizontal scroll mode.</summary>
    Horizontal,
}

/// <param name="Width">Available width in device-independent pixels.</param>
/// <param name="Scale">Zoom factor (1 = default size).</param>
/// <param name="BarsPerRow">Measures per system; null = fit automatically to the width, the last system unjustified. A fixed number stretches the last system as well (#150).</param>
/// <param name="Sticking">Where the sticking letters go (#92).</param>
/// <param name="Dark">Light staff and symbols for dark paper (the dark theme, #105).</param>
/// <param name="HeadColor">Draws every notehead in this colour (the live-feedback layers, #29); null = normal ink.</param>
/// <param name="Print">For paper (#178): everything in black, bar numbers too.</param>
public sealed record NotationOptions(double Width, double Scale = 1.0, int? BarsPerRow = null, NotationLayoutMode Mode = NotationLayoutMode.Page,
    StickingPlacement Sticking = StickingPlacement.Below, bool Dark = false, RgbColor? HeadColor = null, bool Print = false);

/// <summary>An opaque colour for <see cref="NotationOptions.HeadColor"/>.</summary>
public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>A rendered image tile (BGRA8888 as Skia reads it on Windows, premultiplied) and where it goes on the page.</summary>
public sealed record RenderedPartial(LayoutRect Bounds, int PixelWidth, int PixelHeight, byte[] Bgra);

/// <summary>A drawn notehead, linked to the Core note it represents.</summary>
/// <param name="StemEnd">Outer end of what alphaTab draws on the stem side (stem/beam end, tuplet number): above the note for the
/// hands, below for the feet; null for notes without a stem.</param>
public sealed record NoteLayout(NoteRef Note, LayoutRect Head, double? StemEnd = null);

/// <summary>A drawn beat (onset column) of a measure, used for the cursor.</summary>
/// <param name="Offset">Ticks from the start of the written measure.</param>
/// <param name="X">Horizontal position of the noteheads.</param>
/// <param name="Staff">Vertical extent of the staff of this measure.</param>
public sealed record BeatLayout(int MeasureIndex, long Offset, double X, LayoutRect Staff);

/// <summary>Bounds of a written measure on the page.</summary>
/// <param name="TopLine">Y of the top staff line; <paramref name="HalfSpace"/> is half the distance between two lines (staff steps as in
/// <see cref="DrumGlyph.StaffLine"/>). Zero if unknown.</param>
public sealed record MeasureLayout(int MeasureIndex, LayoutRect Bounds, double TopLine = 0, double HalfSpace = 0)
{
    /// <summary>Y of a staff step (half-spaces below the top line).</summary>
    public double StaffY(int step) => TopLine + step * HalfSpace;
}

public sealed record NotationLayout(
    double Width,
    double Height,
    IReadOnlyList<RenderedPartial> Partials,
    IReadOnlyList<MeasureLayout> Measures,
    IReadOnlyList<BeatLayout> Beats,
    IReadOnlyList<NoteLayout> Notes,
    IReadOnlyList<NotationAnnotation> Annotations,
    IReadOnlyList<LayoutRect>? Systems = null);

/// <summary>
/// Renders a Core <see cref="Song"/> to images with alphaTab (AlphaSkia engine) and returns the layout needed for overlays
/// (noteheads, beats, measures). Thread-safe; rendering takes ~0.5 s for 100 bars, so call it off the UI thread.
/// </summary>
public static class NotationRenderer
{
    /// <summary>
    /// alphaTab is not thread-safe (e.g. its static font metrics are initialised lazily without locking), so every use of it
    /// is serialised through this reentrant lock. Renders take milliseconds, so this is not a bottleneck.
    /// </summary>
    internal static readonly object AlphaTabSync = new();

    /// <summary>Extra system padding (alphaTab units, scaled by the zoom) for the sticking row below the staff.</summary>
    private const double StickingRowPadding = 34;
    private static bool _initialized;

    /// <summary>
    /// Initialises alphaTab and renders a tiny score once, so the first real render (≈ 1 s cold: JIT, font metrics) is fast.
    /// Call it in the background at app start.
    /// </summary>
    public static void WarmUp() =>
        Render(new Song { Metadata = new SongMetadata("warm-up"), Measures = [SampleSongs.Groove()] }, new NotationOptions(600));

    public static NotationLayout Render(Song song, NotationOptions options, DrumKitLayout? kit = null)
    {
        lock (AlphaTabSync)
            return RenderLocked(song, options, kit);
    }

    private static NotationLayout RenderLocked(Song song, NotationOptions options, DrumKitLayout? kit)
    {
        EnsureInitialized();
        kit ??= DrumKitLayout.Weinberg;
        var settings = CreateSettings(options);
        // Make room for our own sticking row below, so it never runs into the next system (alphaTab does not know about it).
        // Above the staff, alphaTab reserves the rows itself (see ScoreConverter rowsAbove).
        if (AnnotationBuilder.HasRowBelow(song, options.Sticking))
            settings.Display.SystemPaddingBottom += StickingRowPadding;
        var converted = ScoreConverter.Convert(song, kit, settings, AnnotationBuilder.RowsAbove(song, options.Sticking));
        if (options.HeadColor is { } head)
        {
            // Same layout, only the heads (and ghost parentheses) change colour: the view copies head rectangles from this render (#29).
            var colour = new AlphaTab.Model.Color(head.R, head.G, head.B, 255);
            foreach (var note in converted.Notes.Keys)
            {
                note.Style = new AlphaTab.Model.NoteStyle();
                note.Style.Colors.Set(AlphaTab.Model.NoteSubElement.StandardNotationNoteHead, colour);
                note.Style.Colors.Set(AlphaTab.Model.NoteSubElement.StandardNotationEffects, colour);
            }
        }

        var renderer = new ScoreRenderer(settings) { Width = options.Width };
        var partials = new List<(RenderedPartial Partial, bool BelongsToBars)>();
        Exception? error = null;
        renderer.PartialRenderFinished.On(p =>
        {
            if (p.RenderResult is SkiaImage image)
                partials.Add((new RenderedPartial(new LayoutRect(p.X, p.Y, p.Width, p.Height), image.Image.Width, image.Image.Height,
                    image.Image.ReadPixels() ?? throw new InvalidOperationException("alphaTab returned an image without pixels.")), p.FirstMasterBarIndex >= 0));
        });
        renderer.Error.On(e => error = e);
        renderer.RenderScore(converted.Score, new List<double> { 0 }, null!);
        if (error is not null)
            throw new InvalidOperationException("Rendering the notation failed.", error);

        var measures = new List<MeasureLayout>();
        var beats = new List<BeatLayout>();
        var notes = new List<NoteLayout>();
        var lookup = renderer.BoundsLookup ?? throw new InvalidOperationException("alphaTab produced no layout (bounds lookup).");
        foreach (var system in lookup.StaffSystems)
            foreach (var masterBar in system.Bars)
            {
                var index = (int)masterBar.Index;
                var lines = masterBar.Bars.Count > 0 && renderer.Layout?.GetRendererForBar(ScoreBarRenderer.StaffId, masterBar.Bars[0].Bar) is ScoreBarRenderer first
                    ? (Top: first.GetScoreY(0) + masterBar.Bars[0].VisualBounds.Y, Half: first.GetScoreY(1) - first.GetScoreY(0))
                    : (Top: 0.0, Half: 0.0);
                measures.Add(new MeasureLayout(index, ToRect(masterBar.VisualBounds), lines.Top, lines.Half));
                foreach (var bar in masterBar.Bars)
                {
                    var staff = ToRect(bar.VisualBounds);
                    // VisualBounds.Y is the origin of the bar renderer, which reports stem ends in its own coordinates.
                    var barRenderer = renderer.Layout?.GetRendererForBar(ScoreBarRenderer.StaffId, bar.Bar) as DrumScoreBarRenderer;
                    foreach (var beat in bar.Beats)
                    {
                        // Empty placeholder beats and grace notes (flam/drag) are not cursor positions.
                        if (beat.Beat.IsEmpty || beat.Beat.GraceType != AlphaTab.Model.GraceType.None)
                            continue;
                        beats.Add(new BeatLayout(index, (long)beat.Beat.PlaybackStart, beat.OnNotesX, staff));
                        foreach (var n in beat.Notes ?? [])
                            if (converted.Notes.TryGetValue(n.Note, out var noteRef))
                                notes.Add(new NoteLayout(noteRef, ToRect(n.NoteHeadBounds), barRenderer?.StemSideEnd(beat.Beat) + bar.VisualBounds.Y));
                    }
                }
            }

        // Tiles without bars are the score header (empty, title etc. are hidden) and a "rendered by alphaTab" footer.
        // Only bar tiles are kept; alphaTab is credited in the app's about/credits instead (MPL-2.0 does not require the footer).
        var tiles = partials.Where(p => p.BelongsToBars).Select(p => p.Partial).ToList();

        beats.Sort((a, b) => a.MeasureIndex != b.MeasureIndex ? a.MeasureIndex.CompareTo(b.MeasureIndex) : a.Offset.CompareTo(b.Offset));
        var width = tiles.Count == 0 ? 0 : tiles.Max(p => p.Bounds.Right);
        var height = tiles.Count == 0 ? 0 : tiles.Max(p => p.Bounds.Bottom);
        var annotations = AnnotationBuilder.Build(song, notes, measures, kit, options.Sticking);
        // The sticking row below the last system may reach beyond the last tile.
        height = Math.Max(height, annotations.Select(a => a.Y + a.Size).DefaultIfEmpty(0).Max());
        // Each system with what alphaTab draws above and below it (#178: pages break between them).
        var systems = lookup.StaffSystems.Select(s => ToRect(s.RealBounds)).ToList();
        return new NotationLayout(width, height, tiles, measures, beats, notes, annotations, systems);
    }

    internal static Settings CreateSettings(NotationOptions options)
    {
        lock (AlphaTabSync)
            return CreateSettingsLocked(options);
    }

    private static Settings CreateSettingsLocked(NotationOptions options)
    {
        var settings = new Settings();
        settings.Core.Engine = "skia";
        settings.Core.IncludeNoteBounds = true;
        settings.Core.UseWorkers = false;
        settings.Core.EnableLazyLoading = false;
        settings.Display.Scale = options.Scale;
        settings.Display.BarsPerRow = options.BarsPerRow ?? -1;
        settings.Display.LayoutMode = options.Mode == NotationLayoutMode.Horizontal ? LayoutMode.Horizontal : LayoutMode.Page;
        // A fixed number of bars per row fills every line, the last one too (#150): a one-bar excerpt fills its card.
        settings.Display.JustifyLastSystem = options.BarsPerRow is not null;
        // alphaTab draws a second voice grey; drum notation uses one voice (#94), but imported or future layouts must not fade.
        settings.Display.Resources.SecondaryGlyphColor = settings.Display.Resources.MainGlyphColor;
        // Bar numbers in blue (alphaTab's default is red; it showed blue while the view read the pixels as RGBA, see #29).
        settings.Display.Resources.BarNumberColor = options.Print ? new AlphaTab.Model.Color(0, 0, 0, 255) : new AlphaTab.Model.Color(0, 0, 200, 255);
        if (options.Dark)
        {
            var resources = settings.Display.Resources;
            var ink = new AlphaTab.Model.Color(232, 234, 237, 255);
            var lines = new AlphaTab.Model.Color(140, 146, 158, 255);
            resources.MainGlyphColor = ink;
            resources.SecondaryGlyphColor = ink;
            resources.ScoreInfoColor = ink;
            resources.StaffLineColor = lines;
            resources.BarSeparatorColor = lines;
            resources.BarNumberColor = new AlphaTab.Model.Color(130, 170, 255, 255);
        }
        // Title, artist etc. are shown by our own UI; the staff needs no track name.
        foreach (var element in new[]
                 {
                     NotationElement.ScoreTitle, NotationElement.ScoreSubTitle, NotationElement.ScoreArtist, NotationElement.ScoreAlbum,
                     NotationElement.ScoreWords, NotationElement.ScoreMusic, NotationElement.ScoreWordsAndMusic, NotationElement.ScoreCopyright,
                     NotationElement.TrackNames, NotationElement.GuitarTuning, NotationElement.ChordDiagrams,
                     NotationElement.EffectDynamics, // dynamics are shown as accents/ghost notes (#12), not as p/mf/f marks
                 })
            settings.Notation.Elements.Set(element, false);
        return settings;
    }

    private static void EnsureInitialized()
    {
        lock (AlphaTabSync)
        {
            if (_initialized)
                return;
            // The Bravura music font is embedded in the alphaTab assembly.
            using var font = typeof(Settings).Assembly.GetManifestResourceStream("AlphaTab.Platform.Skia.Bravura.otf")
                             ?? throw new InvalidOperationException("Bravura font resource not found in alphaTab.");
            var bytes = new byte[font.Length];
            font.ReadExactly(bytes);
            AlphaTab.Environment.EnableAlphaSkia(new ArrayBuffer(bytes), null!);
            DrumEngraving.Install();
            _initialized = true;
        }
    }

    private static LayoutRect ToRect(AlphaTab.Rendering.Utils.Bounds b) => new(b.X, b.Y, b.W, b.H);
}
