using AlphaTab.Model;
using AlphaTab.Platform;
using AlphaTab.Rendering;
using AlphaTab.Rendering.Utils;

namespace Drumpilot.Notation;

/// <summary>
/// Drum-book engraving on top of alphaTab's standard-notation renderer (#93): horizontal beams and number-only triplets.
/// alphaTab's renderer classes are internal; Krafs.Publicizer makes them usable at build time (ADR-0007). This depends on
/// alphaTab internals, so an alphaTab upgrade must re-run the notation tests.
/// </summary>
internal static class DrumEngraving
{
    /// <summary>Replaces alphaTab's standard-notation renderer factory (global, once; called under the alphaTab lock).</summary>
    public static void Install()
    {
        var renderers = AlphaTab.Environment.DefaultRenderers;
        for (var i = 0; i < renderers.Count; i++)
            if (renderers[i] is ScoreBarRendererFactory score and not DrumScoreBarRendererFactory)
                renderers[i] = new DrumScoreBarRendererFactory(score.EffectBands);
    }
}

internal sealed class DrumScoreBarRendererFactory(IList<EffectBandInfo> bands) : ScoreBarRendererFactory(bands)
{
    public override BarRendererBase Create(ScoreRenderer renderer, Bar bar) => new DrumScoreBarRenderer(renderer, bar);
}

internal sealed class DrumScoreBarRenderer(ScoreRenderer renderer, Bar bar) : ScoreBarRenderer(renderer, bar)
{
    // alphaTab slopes a beam from the first to the last stem end. Every beat of a beam group reports the stem end of the group's
    // outermost note instead, so the beam is horizontal. Beams, flags, tuplets and the reserved height all derive from these two
    // methods. Only the beam side is flattened: for stems up the top is the stem end and the bottom is where the stem leaves
    // the notehead (the other way round for stems down); flattening both would give every stem the same length.
    protected override double GetFlagTopY(Beat beat, BeamDirection direction) =>
        direction == BeamDirection.Up && BeamedNotes(beat) is { } notes
            ? notes.Min(b => base.GetFlagTopY(b, direction))
            : base.GetFlagTopY(beat, direction);

    protected override double GetFlagBottomY(Beat beat, BeamDirection direction) =>
        direction == BeamDirection.Down && BeamedNotes(beat) is { } notes
            ? notes.Max(b => base.GetFlagBottomY(b, direction))
            : base.GetFlagBottomY(beat, direction);

    private List<Beat>? BeamedNotes(Beat beat)
    {
        if (beat.IsRest || Helpers.GetBeamingHelperForBeat(beat) is not { } helper || helper.Beats.Count < 2)
            return null;
        var notes = helper.Beats.Where(b => !b.IsRest).ToList();
        return notes.Count > 1 ? notes : null;
    }

    /// <summary>A triplet that is exactly one beam group shows only its "3" (the beam already groups it); others keep the bracket.</summary>
    protected override void PaintTuplets(double cx, double cy, ICanvas canvas, BeatSubElement beatElement, bool bracketsAsArcs)
    {
        foreach (var voice in VoiceContainer.VoiceDrawOrder ?? [])
        {
            if (!VoiceContainer.TupletGroups.Has(voice) || VoiceContainer.TupletGroups.Get(voice) is not { } groups)
                continue;
            foreach (var group in groups)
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

    /// <summary>
    /// Outer end of what alphaTab draws on the stem side of a beat (stem or beam end, plus a tuplet number or bracket over this
    /// beat's column), relative to this renderer; null for beats without a stem. Drumpilot places its accents and symbols beyond it.
    /// </summary>
    public double? StemSideEnd(Beat beat)
    {
        if (beat.IsRest || !HasStem(beat) || Helpers.GetBeamingHelperForBeat(beat) is not { } helper)
            return null;
        var direction = GetBeamDirection(helper);
        var y = CalculateBeamYWithDirection(helper, GetBeatX(beat, BeatXPosition.Stem), direction);
        var sign = direction == BeamDirection.Up ? -1 : 1;
        if (beat.TupletGroup is { } group && GetTupletBeamDirection(helper) == direction && TupletCoversColumn(group, beat))
            y += sign * (TupletSize + TupletOffset);
        // Technique symbols placed above (the choke dot) sit right beyond the stem end.
        if (direction == BeamDirection.Up && TechniqueAbove(beat) is { } symbol and not MusicFontSymbol.None)
            y -= (SmuflMetrics.GlyphHeights.Get(symbol) ?? 0) + SmuflMetrics.OneStaffSpace * 0.5;
        return y;
    }

    private MusicFontSymbol? TechniqueAbove(Beat beat)
    {
        var articulations = Bar.Staff.Track.PercussionArticulations;
        return beat.Notes.Select(n => (int)n.PercussionArticulation)
            .Where(i => i >= 0 && i < articulations.Count && articulations[i].TechniqueSymbolPlacement == TechniqueSymbolPlacement.Above)
            .Select(i => articulations[i].TechniqueSymbol)
            .FirstOrDefault(s => s != MusicFontSymbol.None);
    }

    // A bracket spans the whole group; a number-only triplet sits over its middle beat.
    private bool TupletCoversColumn(TupletGroup group, Beat beat) =>
        BeamedTriplet(group) is null || group.Beats[group.Beats.Count / 2] == beat;
}
