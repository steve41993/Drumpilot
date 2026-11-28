using AlphaTab.Model;
using AlphaTab.Platform;
using AlphaTab.Rendering;
using AlphaTab.Rendering.Utils;

namespace FlatBeams;

/// <summary>Replaces alphaTab's standard-notation renderer with one that draws horizontal beams.</summary>
internal static class FlatBeamRendering
{
    public static void Install()
    {
        var renderers = AlphaTab.Environment.DefaultRenderers;
        for (var i = 0; i < renderers.Count; i++)
            if (renderers[i] is ScoreBarRendererFactory score && score is not FlatBeamScoreBarRendererFactory)
                renderers[i] = new FlatBeamScoreBarRendererFactory(score.EffectBands);
    }
}

internal sealed class FlatBeamScoreBarRendererFactory(IList<EffectBandInfo> bands) : ScoreBarRendererFactory(bands)
{
    public override BarRendererBase Create(ScoreRenderer renderer, Bar bar) => new FlatBeamScoreBarRenderer(renderer, bar);
}

/// <summary>
/// alphaTab slopes a beam from the first to the last stem end. Here every beat of a beam group reports the stem end of the
/// group's outermost note, so start and end are equal and the beam is horizontal. Beams, flags, tuplets and the overflow
/// (vertical space) all derive from these two methods. Only the beam side is flattened: for stems up the top is the stem end and
/// the bottom is where the stem leaves the notehead (and the other way round for stems down).
/// </summary>
internal sealed class FlatBeamScoreBarRenderer(ScoreRenderer renderer, Bar bar) : ScoreBarRenderer(renderer, bar)
{
    protected override double GetFlagTopY(Beat beat, BeamDirection direction) =>
        direction == BeamDirection.Up && Group(beat) is { } notes
            ? notes.Min(b => base.GetFlagTopY(b, direction))
            : base.GetFlagTopY(beat, direction);

    protected override double GetFlagBottomY(Beat beat, BeamDirection direction) =>
        direction == BeamDirection.Down && Group(beat) is { } notes
            ? notes.Max(b => base.GetFlagBottomY(b, direction))
            : base.GetFlagBottomY(beat, direction);

    private List<Beat>? Group(Beat beat)
    {
        if (beat.IsRest)
            return null;
        var helper = Helpers.GetBeamingHelperForBeat(beat);
        if (helper is null || helper.Beats.Count < 2)
            return null;
        var notes = helper.Beats.Where(b => !b.IsRest).ToList();
        return notes.Count > 1 ? notes : null;
    }

    /// <summary>A triplet that is exactly one beam group shows only its number (the beam already groups it); others keep the bracket.</summary>
    protected override void PaintTuplets(double cx, double cy, ICanvas canvas, BeatSubElement beatElement, bool bracketsAsArcs)
    {
        foreach (var voice in VoiceContainer.VoiceDrawOrder!)
        {
            if (!VoiceContainer.TupletGroups.Has(voice))
                continue;
            foreach (var group in VoiceContainer.TupletGroups.Get(voice))
            {
                if (BeamedTriplet(group) is { } helper)
                    PaintTupletNumber(cx, cy, canvas, group, helper, beatElement);
                else
                    _paintTupletHelper(cx, cy, canvas, group, beatElement, bracketsAsArcs);
            }
        }
    }

    private BeamingHelper? BeamedTriplet(TupletGroup group)
    {
        var first = group.Beats[0];
        if (first.TupletNumerator != 3 || first.TupletDenominator != 2 || group.Beats.Any(b => b.IsRest))
            return null;
        var helper = Helpers.GetBeamingHelperForBeat(first);
        return helper is not null && helper.Beats.Count == group.Beats.Count && group.Beats.All(helper.Beats.Contains) ? helper : null;
    }

    private void PaintTupletNumber(double cx, double cy, ICanvas canvas, TupletGroup group, BeamingHelper helper, BeatSubElement beatElement)
    {
        using var _ = ElementStyleHelper.Beat(canvas, beatElement, group.Beats[0]);
        canvas.Color = group.Voice.Index == 0 ? Resources.MainGlyphColor : Resources.SecondaryGlyphColor;
        var direction = GetTupletBeamDirection(helper);
        var x = (GetBeatX(group.Beats[0], BeatXPosition.Stem) + GetBeatX(group.Beats[^1], BeatXPosition.Stem)) / 2;
        var shift = TupletOffset + TupletSize * 0.5;
        var y = CalculateBeamYWithDirection(helper, x, direction) + (direction == BeamDirection.Down ? shift : -shift);
        canvas.FillMusicFontSymbols(cx + X + x, cy + Y + y + TupletSize * 0.5, 1, [MusicFontSymbol.Tuplet3], true);
    }
}
