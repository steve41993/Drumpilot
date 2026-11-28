using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AlphaTab;
using AlphaTab.Core.EcmaScript;
using AlphaTab.Importer;
using AlphaTab.Rendering;
using AlphaTab.Rendering.Utils;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using AlphaSkiaImageWrapper = AlphaTab.Platform.Skia.AlphaSkiaBridge.AlphaSkiaImage;

namespace PlayViewSpike;

/// <summary>Draws alphaTab partial images plus our own overlays (cursor, judged noteheads, offset markers).</summary>
internal sealed class ScoreView : Control
{
    private const double Bpm = 80;
    private const double TicksPerQuarter = 960;

    private readonly TextBlock _status;
    private readonly List<(Rect Rect, Bitmap Bitmap)> _partials = [];
    private List<BeatInfo> _beats = [];
    private readonly Stopwatch _clock = new();
    private readonly List<double> _frameTimes = [];
    private readonly StringBuilder _log = new();
    private readonly Random _random = new(42);
    private double _lastFrame;
    private int _perfect, _early, _late, _missed;
    private bool _screenshotTaken;

    public ScoreView(TextBlock status)
    {
        _status = status;
        Task.Run(LoadAndRender);
    }

    private sealed record BeatInfo(double StartMs, double X, double Y, double H, List<NoteInfo> Notes);

    private sealed class NoteInfo(Rect head)
    {
        public Rect Head { get; } = head;
        public string? Rating { get; set; }
        public double OffsetMs { get; set; }
    }

    private void LoadAndRender()
    {
        var sw = Stopwatch.StartNew();
        using (var font = typeof(Settings).Assembly.GetManifestResourceStream("AlphaTab.Platform.Skia.Bravura.otf")!)
        {
            var bytes = new byte[font.Length];
            font.ReadExactly(bytes);
            AlphaTab.Environment.EnableAlphaSkia(new ArrayBuffer(bytes), null!);
        }

        var settings = new Settings();
        settings.Core.Engine = "skia";
        settings.Core.IncludeNoteBounds = true;
        settings.Core.UseWorkers = false;
        settings.Core.EnableLazyLoading = false;
        settings.Display.BarsPerRow = 2;
        settings.Display.Scale = 1.5;

        // 25 x 4 bars = 100 bars, to see how a song-length score behaves.
        var tex = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "groove.atex"));
        var header = tex[..(tex.IndexOf(":8", StringComparison.Ordinal))];
        var body = tex[header.Length..].Trim();
        var score = ScoreLoader.LoadAlphaTex(header + string.Join(" |\n", Enumerable.Repeat(body, 25)), settings);
        Log($"load 100 bars: {sw.ElapsedMilliseconds} ms");

        var renderer = new ScoreRenderer(settings) { Width = 1340 };
        var images = new List<(Rect, int, int, byte[])>();
        renderer.PartialRenderFinished.On(p =>
        {
            if (p.RenderResult is AlphaSkiaImageWrapper img)
                images.Add((new Rect(p.X, p.Y, p.Width, p.Height), img.Image.Width, img.Image.Height, img.Image.ReadPixels()));
        });
        sw.Restart();
        renderer.RenderScore(score, new List<double> { 0 }, null!);
        Log($"first render 100 bars: {sw.ElapsedMilliseconds} ms, partials {images.Count}");

        sw.Restart();
        renderer.Render(null!);
        Log($"full re-render 100 bars (what native note colouring per hit would cost): {sw.ElapsedMilliseconds} ms");

        var beats = new List<BeatInfo>();
        foreach (var system in renderer.BoundsLookup.StaffSystems)
            foreach (var masterBar in system.Bars)
                foreach (var bar in masterBar.Bars)
                    foreach (var beat in bar.Beats)
                    {
                        var startMs = beat.Beat.AbsolutePlaybackStart / TicksPerQuarter * 60000 / Bpm;
                        var notes = (beat.Notes ?? []).Select(n => new NoteInfo(ToRect(n.NoteHeadBounds))).ToList();
                        beats.Add(new BeatInfo(startMs, beat.OnNotesX, bar.VisualBounds.Y, bar.VisualBounds.H, notes));
                    }
        beats.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));

        // Bitmaps are created on the UI thread (cheap: one copy per partial).
        Dispatcher.UIThread.Post(() =>
        {
            var t = Stopwatch.StartNew();
            foreach (var (rect, w, h, pixels) in images.Skip(images.Count / 2)) // the re-render emitted the same partials again
                _partials.Add((rect, ToBitmap(w, h, pixels)));
            Log($"bitmap conversion: {t.ElapsedMilliseconds} ms for {_partials.Count} partials");
            _beats = beats;
            Width = 1340;
            Height = _partials.Max(p => p.Rect.Bottom) + 40;
            _clock.Start();
            RequestFrame();
        });
    }

    private void RequestFrame() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);

    private void OnFrame(TimeSpan _)
    {
        var now = _clock.Elapsed.TotalMilliseconds;
        if (_lastFrame > 0) _frameTimes.Add(now - _lastFrame);
        _lastFrame = now;
        Simulate(now);
        InvalidateVisual();

        if (Program.Auto && now > 6000 && !_screenshotTaken) SaveScreenshot();
        if (Program.Auto && now > 12000) { WriteStatsAndExit(); return; }
        RequestFrame();
    }

    /// <summary>Simulated player: offsets ~ N(-6 ms, 20 ms), rated with the Normal preset (±30 / ±60).</summary>
    private void Simulate(double nowMs)
    {
        foreach (var beat in _beats)
        {
            if (beat.StartMs > nowMs - 60) break;
            foreach (var note in beat.Notes.Where(n => n.Rating is null))
            {
                var u1 = 1 - _random.NextDouble();
                var u2 = _random.NextDouble();
                var offset = -6 + 20 * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
                note.OffsetMs = Math.Round(offset);
                note.Rating = Math.Abs(offset) <= 30 ? "perfect" : Math.Abs(offset) > 60 ? "missed" : offset < 0 ? "early" : "late";
                switch (note.Rating)
                {
                    case "perfect": _perfect++; break;
                    case "early": _early++; break;
                    case "late": _late++; break;
                    default: _missed++; break;
                }
            }
        }
        var total = _perfect + _early + _late + _missed;
        _status.Text = $"MISSED {_missed}   EARLY {_early}   PERFECT {_perfect}   LATE {_late}     accuracy {(total == 0 ? 0 : 100.0 * (total - _missed) / total):0} %";
    }

    public override void Render(DrawingContext context)
    {
        foreach (var (rect, bitmap) in _partials)
            context.DrawImage(bitmap, rect);

        foreach (var beat in _beats)
            foreach (var note in beat.Notes)
            {
                if (note.Rating is null) continue;
                var brush = Brush(note.Rating);
                var c = note.Head.Center;
                context.DrawEllipse(null, new Pen(brush, 2.5), c, note.Head.Width * 0.75, note.Head.Height * 0.75);
                if (note.Rating != "missed")
                {
                    // Offset marker below the notehead: ±60 ms mapped to ±14 px.
                    var y = note.Head.Bottom + 5;
                    context.DrawLine(new Pen(Brushes.LightGray, 2), new Point(c.X - 14, y), new Point(c.X + 14, y));
                    context.DrawEllipse(brush, null, new Point(c.X + Math.Clamp(note.OffsetMs / 60, -1, 1) * 14, y), 3, 3);
                }
            }

        DrawCursor(context, _clock.Elapsed.TotalMilliseconds);
    }

    private void DrawCursor(DrawingContext context, double nowMs)
    {
        if (_beats.Count < 2) return;
        var i = _beats.FindLastIndex(b => b.StartMs <= nowMs);
        if (i < 0) i = 0;
        var cur = _beats[i];
        var next = i + 1 < _beats.Count ? _beats[i + 1] : cur;
        var x = cur.X;
        // Interpolate only within the same system (same Y), otherwise jump at the line break.
        if (Math.Abs(next.Y - cur.Y) < 1 && next.StartMs > cur.StartMs)
            x += (next.X - cur.X) * Math.Clamp((nowMs - cur.StartMs) / (next.StartMs - cur.StartMs), 0, 1);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(220, 91, 156, 246)), null, new Rect(x - 4, cur.Y - 8, 8, cur.H + 16), 4, 4);
    }

    private static IBrush Brush(string rating) => rating switch
    {
        "perfect" => new SolidColorBrush(Color.Parse("#22A35A")),
        "early" => new SolidColorBrush(Color.Parse("#8B5CF6")),
        "late" => new SolidColorBrush(Color.Parse("#F59E0B")),
        _ => new SolidColorBrush(Color.Parse("#E5484D")),
    };

    private static Rect ToRect(Bounds b) => new(b.X, b.Y, b.W, b.H);

    private static WriteableBitmap ToBitmap(int width, int height, byte[] pixels)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using var fb = bitmap.Lock();
        for (var row = 0; row < height; row++)
            Marshal.Copy(pixels, row * width * 4, fb.Address + row * fb.RowBytes, width * 4);
        return bitmap;
    }

    private void SaveScreenshot()
    {
        _screenshotTaken = true;
        var top = TopLevel.GetTopLevel(this)!;
        var size = new PixelSize((int)top.Bounds.Width, (int)top.Bounds.Height);
        using var rtb = new RenderTargetBitmap(size);
        rtb.Render(top);
        rtb.Save(Path.Combine(AppContext.BaseDirectory, "playview-spike.png"));
        Log("screenshot saved");
    }

    private void WriteStatsAndExit()
    {
        var ft = _frameTimes.Skip(10).ToList();
        ft.Sort();
        Log($"frames {ft.Count}: mean {ft.Average():0.00} ms, median {ft[ft.Count / 2]:0.00} ms, p99 {ft[(int)(ft.Count * 0.99)]:0.00} ms, max {ft[^1]:0.00} ms");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "spike-log.txt"), _log.ToString());
        (Avalonia.Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)!.Shutdown();
    }

    private void Log(string line)
    {
        lock (_log) _log.AppendLine(line);
    }
}
