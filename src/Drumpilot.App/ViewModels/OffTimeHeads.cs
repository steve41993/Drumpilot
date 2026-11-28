using Drumpilot.Core.Judging;
using Drumpilot.Notation;

namespace Drumpilot.App.ViewModels;

/// <summary>
/// #213: the missed notes whose hit came too far off (between the hit window and "missed beyond", <see cref="JudgementReason.TooFar"/>),
/// with the way it was off: true = too early. A note that was not played has no hit and is not one of them.
/// </summary>
public static class OffTimeHeads
{
    public static Dictionary<NoteRef, bool> Of(IEnumerable<KeyValuePair<NoteRef, Judgement>> heads)
    {
        var off = new Dictionary<NoteRef, bool>();
        foreach (var (note, judgement) in heads)
            if (IsOffTime(judgement) is { } early)
                off[note] = early;
        return off;
    }

    /// <summary>True when the note was missed by a hit too early, false too late, null otherwise.</summary>
    public static bool? IsOffTime(Judgement judgement) =>
        judgement is { Rating: Rating.Missed, Reason: JudgementReason.TooFar, OffsetMs: { } offset } ? offset < 0 : null;
}
