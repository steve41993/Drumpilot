using Drumpilot.Core.Music;

namespace Drumpilot.Core.Editing;

/// <summary>
/// Editing session for one song (#13): note and bar operations with undo/redo and a current bar. The song is immutable, so
/// every change produces a new <see cref="Song"/> and the history is a stack of snapshots. Navigation is not an undo step.
/// </summary>
public sealed class SongEditor
{
    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();
    private Song _savedSong;
    private Snapshot? _strokeStart;

    private sealed record Snapshot(Song Song, int MeasureIndex);

    public SongEditor(Song song)
    {
        if (song.Measures.Count == 0)
            song = song with { Measures = [new Measure()] };
        Song = song;
        _savedSong = song;
    }

    public Song Song { get; private set; }

    /// <summary>Index of the bar shown in the grid.</summary>
    public int MeasureIndex { get; private set; }

    public Measure Measure => Song.Measures[MeasureIndex];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>The song differs from the last loaded or saved state.</summary>
    public bool IsDirty => !ReferenceEquals(Song, _savedSong);

    /// <summary>Raised after every change of the song or the current bar.</summary>
    public event EventHandler? Changed;

    /// <summary>Starts a new session with <paramref name="song"/>; clears the history.</summary>
    public void Load(Song song)
    {
        if (song.Measures.Count == 0)
            song = song with { Measures = [new Measure()] };
        Song = song;
        _savedSong = song;
        MeasureIndex = 0;
        _undo.Clear();
        _redo.Clear();
        _strokeStart = null;
        OnChanged();
    }

    public void MarkSaved()
    {
        _savedSong = Song;
        OnChanged();
    }

    public void GoTo(int measureIndex)
    {
        var index = Math.Clamp(measureIndex, 0, Song.Measures.Count - 1);
        if (index == MeasureIndex)
            return;
        MeasureIndex = index;
        OnChanged();
    }

    public void NextMeasure() => GoTo(MeasureIndex + 1);
    public void PreviousMeasure() => GoTo(MeasureIndex - 1);

    public bool HasNote(DrumInstrument instrument, long offset) => Measure.Notes.Any(n => n.Instrument == instrument && n.Offset == offset);

    /// <summary>Sets or clears the notes of <paramref name="instrument"/> at <paramref name="offset"/> in the current bar.</summary>
    /// <param name="template">Note to add (dynamic, articulation, zone); defaults to a plain hit.</param>
    public void SetNote(DrumInstrument instrument, long offset, bool on, Note? template = null)
    {
        if (offset < 0 || offset >= Measure.Length || HasNote(instrument, offset) == on)
            return;
        var notes = Measure.Notes.Where(n => !(n.Instrument == instrument && n.Offset == offset)).ToList();
        if (on)
            notes.Add((template ?? new Note(offset, instrument)) with { Offset = offset, Instrument = instrument });
        ReplaceMeasure(MeasureIndex, Measure with { Notes = notes });
    }

    public void ToggleNote(DrumInstrument instrument, long offset, Note? template = null) =>
        SetNote(instrument, offset, !HasNote(instrument, offset), template);

    /// <summary>Applies a palette type (#14): toggles it on the note there, or adds a note of that type to an empty cell.</summary>
    public void ApplyNoteType(DrumInstrument instrument, long offset, NoteType type)
    {
        if (HasNote(instrument, offset))
            ModifyNotes(instrument, offset, n => type.Toggle(n));
        else
            SetNote(instrument, offset, on: true, type.Create(offset, instrument));
    }

    /// <summary>Switches the type on for the note there (without toggling), e.g. a left click with the brush (#96).</summary>
    public void SetNoteType(DrumInstrument instrument, long offset, NoteType type) =>
        ModifyNotes(instrument, offset, n => type.Apply(n));

    /// <summary>Removes the sticking of every note of the current bar (counterpart of <see cref="AutoSticking"/>).</summary>
    public void ClearSticking()
    {
        var notes = Measure.Notes.Select(n => n with { Sticking = Sticking.None }).ToList();
        if (!notes.SequenceEqual(Measure.Notes))
            ReplaceMeasure(MeasureIndex, Measure with { Notes = notes });
    }

    /// <summary>Sets the sticking of the note(s) of <paramref name="instrument"/> at <paramref name="offset"/>.</summary>
    public void SetSticking(DrumInstrument instrument, long offset, Sticking sticking) =>
        ModifyNotes(instrument, offset, n => n with { Sticking = sticking });

    /// <summary>
    /// Alternates R and L over the hand notes of the current bar, starting with R. In a chord the upper instrument takes the
    /// leading hand and the other one the opposite hand; the next stroke switches the leading hand.
    /// </summary>
    public void AutoSticking()
    {
        var lead = Sticking.Right;
        var notes = new List<Note>();
        foreach (var chord in Measure.Notes.GroupBy(n => n.Offset).OrderBy(g => g.Key))
        {
            var hand = lead;
            foreach (var n in chord.OrderBy(n => StepGrid.RowRank(n.Instrument)))
            {
                if (n.Instrument.IsPlayedWithFeet())
                {
                    notes.Add(n);
                    continue;
                }
                notes.Add(n with { Sticking = hand });
                hand = Opposite(hand);
            }
            if (chord.Any(n => !n.Instrument.IsPlayedWithFeet()))
                lead = Opposite(lead);
        }
        if (!notes.SequenceEqual(Measure.Notes))
            ReplaceMeasure(MeasureIndex, Measure with { Notes = notes });
    }

    private static Sticking Opposite(Sticking s) => s == Sticking.Right ? Sticking.Left : Sticking.Right;

    private void ModifyNotes(DrumInstrument instrument, long offset, Func<Note, Note> change)
    {
        var notes = Measure.Notes.Select(n => n.Instrument == instrument && n.Offset == offset ? change(n) : n).ToList();
        if (!notes.SequenceEqual(Measure.Notes))
            ReplaceMeasure(MeasureIndex, Measure with { Notes = notes });
    }

    /// <summary>Groups all changes until the returned handle is disposed into one undo step (e.g. painting cells by dragging).</summary>
    public IDisposable BeginStroke()
    {
        _strokeStart ??= new Snapshot(Song, MeasureIndex);
        return new Stroke(this);
    }

    private sealed class Stroke(SongEditor editor) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done)
                return;
            _done = true;
            editor.EndStroke();
        }
    }

    private void EndStroke()
    {
        if (_strokeStart is { } start && !ReferenceEquals(start.Song, Song))
        {
            _undo.Push(start);
            _redo.Clear();
        }
        _strokeStart = null;
    }

    /// <summary>The whole song changed at once, as one undo step (a take recorded from the kit, #72), showing bar <paramref name="measureIndex"/>.</summary>
    public void Replace(Song song, int measureIndex)
    {
        if (!ReferenceEquals(song, Song))
            Apply(song, Math.Clamp(measureIndex, 0, song.Measures.Count - 1));
    }

    /// <summary>Inserts an empty bar with the same time signature after the current one and goes to it.</summary>
    public void AddMeasure() =>
        InsertAfterCurrent(new Measure { TimeSignature = Measure.TimeSignature });

    /// <summary>Inserts a copy of the current bar's content after it and goes to it.</summary>
    public void DuplicateMeasure() => InsertAfterCurrent(Content(Measure));

    /// <summary>Replaces the current bar's content (time signature and notes) with <paramref name="source"/>'s.</summary>
    public void PasteMeasure(Measure source) =>
        ReplaceMeasure(MeasureIndex, Measure with { TimeSignature = source.TimeSignature, Notes = source.Notes });

    /// <summary>Removes the current bar; the last remaining bar is cleared instead.</summary>
    public void DeleteMeasure()
    {
        if (Song.Measures.Count == 1)
        {
            ReplaceMeasure(0, new Measure { TimeSignature = Measure.TimeSignature });
            return;
        }
        var index = MeasureIndex;
        var measures = Song.Measures.ToList();
        measures.RemoveAt(index);
        var sections = Song.Sections
            .Where(s => !(s.FirstMeasure == index && s.LastMeasure == index))
            .Select(s => s with
            {
                FirstMeasure = s.FirstMeasure > index ? s.FirstMeasure - 1 : s.FirstMeasure,
                LastMeasure = s.LastMeasure >= index ? s.LastMeasure - 1 : s.LastMeasure,
            })
            .ToList();
        Apply(Song with { Measures = measures, Sections = sections }, Math.Min(index, measures.Count - 1));
    }

    /// <summary>
    /// Changes the time signature of the current bar and of the following bars up to the next change (#15). Notes and tempo
    /// marks beyond the new bar length are removed.
    /// </summary>
    public void SetTimeSignature(TimeSignature signature)
    {
        var old = Measure.TimeSignature;
        if (signature == old)
            return;
        var measures = Song.Measures.ToList();
        for (var i = MeasureIndex; i < measures.Count && measures[i].TimeSignature == old; i++)
        {
            var length = signature.TicksPerMeasure;
            measures[i] = measures[i] with
            {
                TimeSignature = signature,
                Notes = measures[i].Notes.Where(n => n.Offset < length).ToList(),
                TempoMarks = measures[i].TempoMarks.Where(t => t.Offset < length).ToList(),
            };
        }
        Apply(Song with { Measures = measures }, MeasureIndex);
    }

    /// <summary>Tempo at the start of a written bar: the last tempo mark up to there, else the initial tempo.</summary>
    public double TempoAtStart(int measureIndex)
    {
        var tempo = Song.InitialTempoBpm;
        for (var i = 0; i <= measureIndex && i < Song.Measures.Count; i++)
            foreach (var mark in Song.Measures[i].TempoMarks.Where(t => i < measureIndex || t.Offset == 0))
                tempo = mark.Bpm;
        return tempo;
    }

    /// <summary>
    /// Sets the tempo at the start of the current bar: the initial tempo for the first bar, otherwise a tempo change at offset 0
    /// (removed again when it equals the running tempo).
    /// </summary>
    public void SetTempo(double bpm)
    {
        if (bpm is <= 0 or > 1000 || Math.Abs(bpm - TempoAtStart(MeasureIndex)) < 0.001)
            return;
        var marks = Measure.TempoMarks.Where(t => t.Offset != 0).ToList();
        if (MeasureIndex == 0)
        {
            var measures = Song.Measures.ToList();
            measures[0] = measures[0] with { TempoMarks = marks };
            Apply(Song with { InitialTempoBpm = bpm, Measures = measures }, 0);
            return;
        }
        if (Math.Abs(bpm - RunningTempoBefore(MeasureIndex)) >= 0.001)
            marks.Add(new TempoMark(0, bpm));
        ReplaceMeasure(MeasureIndex, Measure with { TempoMarks = marks });
    }

    // Tempo in effect just before a bar starts (all marks of the earlier bars).
    private double RunningTempoBefore(int measureIndex)
    {
        var tempo = Song.InitialTempoBpm;
        for (var i = 0; i < measureIndex; i++)
            foreach (var mark in Song.Measures[i].TempoMarks)
                tempo = mark.Bpm;
        return tempo;
    }

    /// <summary>Name of the section the bar belongs to, or null.</summary>
    public string? SectionAt(int measureIndex) =>
        Song.Sections.FirstOrDefault(s => s.FirstMeasure <= measureIndex && measureIndex <= s.LastMeasure)?.Name;

    /// <summary>
    /// Lets a section start at the current bar, running until the next section start (#15); null or blank means "no section"
    /// from here until the next start.
    /// </summary>
    public void SetSection(string? name)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (name == SectionAt(MeasureIndex) && (name is null || Song.Sections.Any(s => s.FirstMeasure == MeasureIndex)))
            return;
        // Starts of sections and of gaps (null) as they are now.
        var starts = new SortedDictionary<int, string?>();
        foreach (var s in Song.Sections.OrderBy(s => s.FirstMeasure))
        {
            starts[s.FirstMeasure] = s.Name;
            if (s.LastMeasure + 1 < Song.Measures.Count)
                starts.TryAdd(s.LastMeasure + 1, null);
        }
        starts[MeasureIndex] = name;
        var list = starts.ToList();
        var sections = new List<Section>();
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Value is not { } sectionName)
                continue;
            var last = i + 1 < list.Count ? list[i + 1].Key - 1 : Song.Measures.Count - 1;
            if (sections.Count > 0 && sections[^1].Name == sectionName && sections[^1].LastMeasure + 1 == list[i].Key)
                sections[^1] = sections[^1] with { LastMeasure = last }; // same name continues: one section
            else
                sections.Add(new Section(sectionName, list[i].Key, last));
        }
        Apply(Song with { Sections = sections }, MeasureIndex);
    }

    /// <summary>The current bar starts a repeat (#160).</summary>
    public void SetRepeatStart(bool on)
    {
        if (Measure.RepeatStart != on)
            ReplaceMeasure(MeasureIndex, Measure with { RepeatStart = on });
    }

    /// <summary>
    /// The current bar ends a repeat that plays <paramref name="passes"/> times in all (#160); below 2 removes the repeat end, more
    /// than 8 is 8.
    /// </summary>
    public void SetRepeatEnd(int passes)
    {
        passes = passes < 2 ? 0 : Math.Min(passes, 8);
        if (Measure.RepeatCount != passes)
            ReplaceMeasure(MeasureIndex, Measure with { RepeatCount = passes });
    }

    /// <summary>
    /// The current bar is an alternative ending played on these passes of a repeat (#160), e.g. [1] for the 1st ending or [2, 3];
    /// empty or null: played on every pass.
    /// </summary>
    public void SetVolta(IEnumerable<int>? passes)
    {
        var volta = passes?.Where(p => p >= 1).Distinct().Order().ToList() is { Count: > 0 } list ? list : null;
        if ((Measure.Volta ?? []).SequenceEqual(volta ?? []))
            return;
        ReplaceMeasure(MeasureIndex, Measure with { Volta = volta });
    }

    public void SetTitle(string title)
    {
        if (title == Song.Metadata.Title)
            return;
        Apply(Song with { Metadata = Song.Metadata with { Title = title } }, MeasureIndex);
    }

    public void Undo() => Restore(_undo, _redo);
    public void Redo() => Restore(_redo, _undo);

    /// <summary>The content of a bar without its position-dependent marks (repeats, voltas, jumps).</summary>
    public static Measure Content(Measure measure) => new() { TimeSignature = measure.TimeSignature, Notes = measure.Notes };

    private void InsertAfterCurrent(Measure measure)
    {
        var index = MeasureIndex + 1;
        var measures = Song.Measures.ToList();
        measures.Insert(index, measure);
        // A bar inserted inside a section belongs to it; sections after it move back by one.
        var sections = Song.Sections.Select(s => s with
        {
            FirstMeasure = s.FirstMeasure >= index ? s.FirstMeasure + 1 : s.FirstMeasure,
            LastMeasure = s.LastMeasure >= index - 1 ? s.LastMeasure + 1 : s.LastMeasure,
        }).ToList();
        Apply(Song with { Measures = measures, Sections = sections }, index);
    }

    private void ReplaceMeasure(int index, Measure measure)
    {
        var measures = Song.Measures.ToList();
        measures[index] = measure;
        Apply(Song with { Measures = measures }, MeasureIndex);
    }

    private void Apply(Song song, int measureIndex)
    {
        if (_strokeStart is null)
        {
            _undo.Push(new Snapshot(Song, MeasureIndex));
            _redo.Clear();
        }
        Song = song;
        MeasureIndex = measureIndex;
        OnChanged();
    }

    private void Restore(Stack<Snapshot> from, Stack<Snapshot> to)
    {
        if (from.Count == 0)
            return;
        to.Push(new Snapshot(Song, MeasureIndex));
        var snapshot = from.Pop();
        Song = snapshot.Song;
        MeasureIndex = Math.Min(snapshot.MeasureIndex, Song.Measures.Count - 1);
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
