// Spike #4: headless alphaTab checks (render time, note bounds, note colouring, GP7 round trip).
using System.Diagnostics;
using AlphaTab;
using AlphaTab.Core.EcmaScript;
using AlphaTab.Importer;
using AlphaTab.Model;
using AlphaTab.Rendering;

var outDir = Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(outDir);

var sw = Stopwatch.StartNew();
using (var font = typeof(Settings).Assembly.GetManifestResourceStream("AlphaTab.Platform.Skia.Bravura.otf")!)
{
    var bytes = new byte[font.Length];
    font.ReadExactly(bytes);
    AlphaTab.Environment.EnableAlphaSkia(new ArrayBuffer(bytes), null!);
}
Console.WriteLine($"EnableAlphaSkia: {sw.ElapsedMilliseconds} ms");

var settings = new Settings();
settings.Core.Engine = "skia";
settings.Core.IncludeNoteBounds = true;
settings.Core.EnableLazyLoading = false;
settings.Display.BarsPerRow = 2;
settings.Display.Scale = 1.4;

sw.Restart();
var score = ScoreLoader.LoadAlphaTex(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "groove.atex")), settings);
Console.WriteLine($"LoadAlphaTex: {sw.ElapsedMilliseconds} ms, tracks={score.Tracks.Count}, bars={score.MasterBars.Count}");
DumpPercussion(score);

// Colour some noteheads natively (alternative to drawing overlays).
var colours = new[] { new Color(34, 163, 90, 255), new Color(139, 92, 246, 255), new Color(245, 158, 11, 255), new Color(229, 72, 77, 255) };
var k = 0;
foreach (var beat in score.Tracks[0].Staves[0].Bars[0].Voices[0].Beats)
    foreach (var note in beat.Notes)
    {
        note.Style = new NoteStyle();
        note.Style.Colors.Set(NoteSubElement.StandardNotationNoteHead, colours[k++ % colours.Length]);
    }

Render(score, settings, "page", 1300);

settings.Display.LayoutMode = LayoutMode.Horizontal;
Render(score, settings, "horizontal", 1300);

// GP7 export -> re-import round trip: do drum articulations survive?
sw.Restart();
var gp = new AlphaTab.Exporter.Gp7Exporter().Export(score, settings);
var gpBytes = gp.Buffer.Raw.ToArray();
File.WriteAllBytes(Path.Combine(outDir, "groove.gp"), gpBytes);
var reloaded = ScoreLoader.LoadScoreFromBytes(new Uint8Array(gpBytes), new Settings());
Console.WriteLine($"GP7 round trip: {gpBytes.Length} bytes, {sw.ElapsedMilliseconds} ms");
DumpPercussion(reloaded);

// Optional: the owner's own Guitar Pro files (git-ignored).
var privateDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../testdata/private"));
if (Directory.Exists(privateDir))
    foreach (var file in Directory.EnumerateFiles(privateDir).Where(f => !f.EndsWith(".md")))
    {
        try
        {
            sw.Restart();
            var s = ScoreLoader.LoadScoreFromBytes(new Uint8Array(File.ReadAllBytes(file)), new Settings());
            var loadMs = sw.ElapsedMilliseconds;
            var drumTracks = s.Tracks.Where(t => t.Staves.Any(st => st.IsPercussion)).ToList();
            if (drumTracks.Count == 0)
                Console.WriteLine("   no percussion staff; tracks: " + string.Join(" | ", s.Tracks.Select(t =>
                    $"'{t.Name}' ch {t.PlaybackInfo.PrimaryChannel} program {t.PlaybackInfo.Program}")));
            Console.WriteLine($"{Path.GetFileName(file)}: {loadMs} ms, {s.Tracks.Count} tracks, {s.MasterBars.Count} bars, tempo {s.Tempo}, " +
                              $"tempo changes {s.MasterBars.Count(mb => mb.TempoAutomations.Count > 0)}, sections {s.MasterBars.Count(mb => mb.Section is not null)}, " +
                              $"repeats {s.MasterBars.Count(mb => mb.IsRepeatStart)}");
            foreach (var track in drumTracks)
            {
                var staff = track.Staves.First(st => st.IsPercussion);
                var notes = staff.Bars.SelectMany(b => b.Voices).SelectMany(v => v.Beats).SelectMany(b => b.Notes).ToList();
                var voices = staff.Bars.Max(b => b.Voices.Count(v => v.Beats.Any(be => !be.IsEmpty && !be.IsRest)));
                var used = notes.GroupBy(n => n.PercussionArticulation).OrderBy(g => g.Key).ToList();
                var described = used.Select(g =>
                {
                    var idx = (int)g.Key;
                    var a = idx >= 0 && idx < track.PercussionArticulations.Count ? track.PercussionArticulations[idx] : null;
                    return a is null ? $"#{g.Key}?×{g.Count()}" : $"{a.ElementType}/{a.OutputMidiNumber}×{g.Count()}";
                });
                Console.WriteLine($"   drums '{track.Name}': {notes.Count} notes, max voices/bar {voices}, ghost {notes.Count(n => n.IsGhost)}, " +
                                  $"accents {notes.Count(n => n.Accentuated != AccentuationType.None)}, grace {notes.Count(n => n.Beat.GraceType != GraceType.None)}, " +
                                  $"articulations defined {track.PercussionArticulations.Count}, used {used.Count}");
                Console.WriteLine($"     {string.Join(", ", described)}");
            }

            // Render the first 8 bars of the first drum track for visual inspection (local only, never committed).
            if (drumTracks.Count > 0)
            {
                var st = new Settings();
                st.Core.Engine = "skia";
                st.Core.EnableLazyLoading = false;
                st.Display.BarCount = 8;
                st.Display.BarsPerRow = 4;
                var renderer = new ScoreRenderer(st) { Width = 1400 };
                var parts = new List<AlphaSkia.AlphaSkiaImage>();
                renderer.PartialRenderFinished.On(p =>
                {
                    if (p.RenderResult is AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage img) parts.Add(img.Image);
                });
                renderer.RenderScore(s, new List<double> { drumTracks[0].Index }, null!);
                var stack = StackVertically(parts);
                File.WriteAllBytes(Path.Combine(outDir, $"private-{Path.GetFileNameWithoutExtension(file)[..Math.Min(24, Path.GetFileNameWithoutExtension(file).Length)]}.png"), stack.ToPng());
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"{Path.GetFileName(file)}: FAILED {e.GetType().Name}: {e.Message}");
        }
    }

static AlphaSkia.AlphaSkiaImage StackVertically(List<AlphaSkia.AlphaSkiaImage> parts)
{
    var width = parts.Max(p => p.Width);
    var height = parts.Sum(p => p.Height);
    using var canvas = new AlphaSkia.AlphaSkiaCanvas();
    canvas.BeginRender(width, height, 1);
    canvas.Color = AlphaSkia.AlphaSkiaCanvas.RgbaToColor(255, 255, 255, 255);
    canvas.FillRect(0, 0, width, height);
    var y = 0;
    foreach (var p in parts)
    {
        canvas.DrawImage(p, 0, y, p.Width, p.Height);
        y += p.Height;
    }
    return canvas.EndRender();
}

void Render(Score s, Settings st, string name, double width)
{
    var renderer = new ScoreRenderer(st) { Width = width };
    var partials = new List<RenderFinishedEventArgs>();
    renderer.PartialRenderFinished.On(partials.Add);
    renderer.Error.On(e => Console.WriteLine($"render error: {e}"));
    var t = Stopwatch.StartNew();
    renderer.RenderScore(s, new List<double> { 0 }, null!);
    var first = t.ElapsedMilliseconds;
    renderer.Render(null!);
    Console.WriteLine($"[{name}] first render {first} ms, re-render {t.ElapsedMilliseconds - first} ms, partials {partials.Count}");

    var i = 0;
    foreach (var p in partials.Where(p => p.RenderResult is AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage).Take(4))
    {
        var img = ((AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage)p.RenderResult).Image;
        File.WriteAllBytes(Path.Combine(outDir, $"{name}-{i++}.png"), img.ToPng());
        Console.WriteLine($"   partial at ({p.X},{p.Y}) {p.Width}x{p.Height} bars {p.FirstMasterBarIndex}-{p.LastMasterBarIndex} -> {img.Width}x{img.Height}px");
    }

    var lookup = renderer.BoundsLookup;
    var beats = lookup.StaffSystems.SelectMany(sy => sy.Bars).SelectMany(b => b.Bars).SelectMany(b => b.Beats).ToList();
    var notes = beats.SelectMany(b => b.Notes ?? []).ToList();
    Console.WriteLine($"   bounds: systems={lookup.StaffSystems.Count} beats={beats.Count} notes={notes.Count}");
    foreach (var nb in notes.Take(3))
        Console.WriteLine($"   note art={nb.Note.PercussionArticulation} head=({nb.NoteHeadBounds.X:0.0},{nb.NoteHeadBounds.Y:0.0},{nb.NoteHeadBounds.W:0.0}x{nb.NoteHeadBounds.H:0.0}) beatX={nb.BeatBounds.OnNotesX:0.0}");
}

static void DumpPercussion(Score s)
{
    var track = s.Tracks[0];
    var used = track.Staves[0].Bars.SelectMany(b => b.Voices).SelectMany(v => v.Beats).SelectMany(b => b.Notes)
        .Select(n => n.PercussionArticulation).Distinct().OrderBy(x => x).ToList();
    Console.WriteLine($"   percussion={track.Staves[0].IsPercussion} articulations defined={track.PercussionArticulations.Count} used={used.Count}");
    foreach (var idx in used)
    {
        var a = idx < track.PercussionArticulations.Count ? track.PercussionArticulations[(int)idx] : null;
        Console.WriteLine(a is null
            ? $"     #{idx}: (fallback GP7 list)"
            : $"     #{idx}: {a.ElementType} midi={a.OutputMidiNumber} staffLine={a.StaffLine} head={a.NoteHeadDefault} technique={a.TechniqueSymbol}");
    }
}
