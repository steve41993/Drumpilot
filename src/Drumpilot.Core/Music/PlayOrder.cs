namespace Drumpilot.Core.Music;

/// <summary>One measure as it is actually played.</summary>
/// <param name="PlayedIndex">Position in the play order (0-based).</param>
/// <param name="WrittenIndex">Index of the written measure.</param>
/// <param name="Occurrence">How often this written measure has been played so far, including this time (1-based), e.g. "bar 12, 2nd time".</param>
/// <param name="Pass">Repeat pass (1-based) the measure belongs to; used for voltas.</param>
/// <param name="StartTick">Start on the played timeline.</param>
public sealed record PlayedMeasure(int PlayedIndex, int WrittenIndex, int Occurrence, int Pass, long StartTick);

/// <summary>
/// Resolves repeats, voltas and D.C./D.S./Coda/Fine jumps into the sequence of played measures.
/// Conventions: a repeat end without a preceding repeat start goes back to the beginning; after a D.C./D.S. jump,
/// repeats are not taken again and only the final volta is played. Nested repeats are not supported.
/// </summary>
public static class PlayOrder
{
    /// <summary>Safety limit against malformed input that would never terminate.</summary>
    public const int MaxPlayedMeasures = 100_000;

    public static IReadOnlyList<PlayedMeasure> Build(IReadOnlyList<Measure> measures)
    {
        var isFinalVolta = FinalVoltaFlags(measures);
        var segno = IndexOf(measures, Marker.Segno);
        var coda = IndexOf(measures, Marker.Coda);
        var occurrences = new int[measures.Count];
        var result = new List<PlayedMeasure>();

        long tick = 0;
        int i = 0, repeatStart = 0, pass = 1;
        bool jumped = false, stopAtFine = false, goToCoda = false, cameBackFromRepeat = false, previousHadVolta = false;

        while (i < measures.Count)
        {
            if (result.Count >= MaxPlayedMeasures)
                throw new InvalidOperationException($"Play order exceeds {MaxPlayedMeasures} measures; repeats or jumps are malformed.");

            var m = measures[i];
            if (m.RepeatStart && !cameBackFromRepeat)
            {
                repeatStart = i;
                pass = 1;
            }
            cameBackFromRepeat = false;

            if (m.Volta is { } volta && !(jumped ? isFinalVolta[i] : volta.Contains(pass)))
            {
                i++;
                continue;
            }

            if (m.Volta is null && previousHadVolta && !m.RepeatStart)
            {
                // The volta bracket is over: the repeat group is finished.
                repeatStart = i;
                pass = 1;
            }
            previousHadVolta = m.Volta is not null;

            result.Add(new PlayedMeasure(result.Count, i, ++occurrences[i], pass, tick));
            tick += m.Length;

            if (jumped && stopAtFine && m.Marker == Marker.Fine)
                break;

            if (!jumped && m.RepeatCount >= 2)
            {
                if (pass < m.RepeatCount)
                {
                    pass++;
                    i = repeatStart;
                    cameBackFromRepeat = true;
                    continue;
                }
                if (m.Volta is null)
                {
                    repeatStart = i + 1;
                    pass = 1;
                }
            }

            if (jumped && goToCoda && m.Jump == Jump.ToCoda && coda >= 0)
            {
                goToCoda = false;
                i = coda;
                continue;
            }

            if (!jumped && JumpTarget(m.Jump, segno) is { } target)
            {
                jumped = true;
                stopAtFine = m.Jump is Jump.DaCapoAlFine or Jump.DalSegnoAlFine;
                goToCoda = m.Jump is Jump.DaCapoAlCoda or Jump.DalSegnoAlCoda;
                pass = 1;
                previousHadVolta = false;
                i = target;
                continue;
            }

            i++;
        }

        return result;
    }

    private static int? JumpTarget(Jump jump, int segno) => jump switch
    {
        Jump.DaCapo or Jump.DaCapoAlFine or Jump.DaCapoAlCoda => 0,
        Jump.DalSegno or Jump.DalSegnoAlFine or Jump.DalSegnoAlCoda when segno >= 0 => segno,
        _ => null,
    };

    private static int IndexOf(IReadOnlyList<Measure> measures, Marker marker)
    {
        for (var i = 0; i < measures.Count; i++)
            if (measures[i].Marker == marker)
                return i;
        return -1;
    }

    /// <summary>For each run of consecutive volta measures, marks the measures that belong to the highest pass.</summary>
    private static bool[] FinalVoltaFlags(IReadOnlyList<Measure> measures)
    {
        var flags = new bool[measures.Count];
        var i = 0;
        while (i < measures.Count)
        {
            if (measures[i].Volta is null)
            {
                i++;
                continue;
            }
            var end = i;
            while (end < measures.Count && measures[end].Volta is not null)
                end++;
            var max = Enumerable.Range(i, end - i).SelectMany(k => measures[k].Volta!).Max();
            for (var k = i; k < end; k++)
                flags[k] = measures[k].Volta!.Contains(max);
            i = end;
        }
        return flags;
    }
}
