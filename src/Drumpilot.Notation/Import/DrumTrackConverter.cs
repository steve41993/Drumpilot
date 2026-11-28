using AlphaTab.Model;
using Drumpilot.Core.Music;
using AtNote = AlphaTab.Model.Note;
using AtScore = AlphaTab.Model.Score;
using CoreNote = Drumpilot.Core.Music.Note;
using Section = Drumpilot.Core.Music.Section;

namespace Drumpilot.Notation.Import;

/// <summary>A drum sound of the file without a voice in Drumpilot (e.g. congas), listed for the review to assign or ignore.</summary>
/// <param name="Key">The General MIDI key (-1 = unknown articulation).</param>
public sealed record UnmappedSound(int Key, string Name, int Notes);

/// <summary>A sound without a voice that a default replaced or ignored (e.g. Cabasa → open hi-hat), shown in the review to change.</summary>
/// <param name="Sound">The replacement, or null if the notes are ignored.</param>
public sealed record AssignedSound(int Key, string Name, int Notes, DrumSound? Sound);

/// <summary>The drum track as a Core song, what defaults assigned, and what could not be mapped (left out until assigned).</summary>
/// <param name="IgnoredNotes">Notes of sounds that are ignored (by default or by the player).</param>
public sealed record DrumConversion(Song Song, IReadOnlyList<UnmappedSound> Unmapped, int IgnoredNotes, IReadOnlyList<AssignedSound> Assigned);

/// <summary>
/// Converts the drum track of an imported file onto the Core model (#36): voices, zones and articulations from the General MIDI
/// key of every note (GP3–GP5/GPX store it directly; GP7 and MusicXML through their articulation tables, where Drumpilot's own
/// exports are recognised by name), ghost / accent, flam / drag from grace notes, buzz from tremolo, open / half-open hi-hat and
/// choke. The structure stays as written: time signatures, tempo changes, repeats, voltas, segno / coda jumps and sections.
/// </summary>
public static class DrumTrackConverter
{
    /// <param name="choices">The player's assignment for unmapped sounds: a voice, or null to ignore the sound (review, #38).</param>
    public static DrumConversion Convert(ImportedFile file, int trackIndex, IReadOnlyDictionary<int, DrumSound?>? choices = null)
    {
        lock (NotationRenderer.AlphaTabSync)
            return ConvertLocked(file, file.Score ?? throw new InvalidOperationException("Not a notated file."), trackIndex, choices ?? new Dictionary<int, DrumSound?>());
    }

    private static DrumConversion ConvertLocked(ImportedFile file, AtScore score, int trackIndex, IReadOnlyDictionary<int, DrumSound?> choices)
    {
        var track = score.Tracks[trackIndex];
        var staff = track.Staves.FirstOrDefault(s => s.IsPercussion) ?? track.Staves[0];
        var articulations = track.PercussionArticulations;
        var allNotes = staff.Bars.SelectMany(b => b.Voices).SelectMany(v => v.Beats).SelectMany(b => b.Notes).ToList();
        var toms = GeneralMidiDrums.TomVoices(allNotes.Select(n => KeyOf(n, articulations)));
        var resolver = new SoundResolver(choices, trackIndex == file.DrumTrack);

        DrumSound? SoundOf(AtNote note)
        {
            var key = KeyOf(note, articulations);
            if (OwnArticulation(note, articulations) is { } own)
                return own;
            if (articulations.Count == 0 && GeneralMidiDrums.GuitarProSound((int)note.PercussionArticulation) is { } extended)
                return extended;
            if (key == 0 && StaffLineSound(note, articulations) is { } positioned)
                return positioned; // MusicXML without MIDI numbers: the staff line tells the drum
            if (GeneralMidiDrums.Sound(key, toms) is { } sound)
                return WithTechnique(sound, note, articulations);
            return resolver.Resolve(key);
        }

        var measures = new List<Measure>();
        var sections = new List<(string Name, int First)>();
        var initialTempo = score.Tempo > 0 ? score.Tempo : 120;
        for (var i = 0; i < score.MasterBars.Count; i++)
        {
            var masterBar = score.MasterBars[i];
            var signature = new TimeSignature((int)masterBar.TimeSignatureNumerator, (int)masterBar.TimeSignatureDenominator);
            var length = signature.TicksPerMeasure;
            var notes = new List<CoreNote>();
            if (i < staff.Bars.Count)
                foreach (var voice in staff.Bars[i].Voices)
                    notes.AddRange(VoiceNotes(voice, length, SoundOf));
            if (masterBar.Section is { } section)
                sections.Add((FileImport.SectionName(section, sections.Count), i));
            measures.Add(new Measure
            {
                TimeSignature = signature,
                // Two voices hitting the same pad at the same time are one note.
                Notes = notes.DistinctBy(n => (n.Offset, n.Instrument)).ToList(),
                TempoMarks = masterBar.TempoAutomations.Where(a => a.Value > 0 && !(i == 0 && a.RatioPosition == 0))
                    .Select(a => new TempoMark((long)Math.Round(a.RatioPosition * length), a.Value)).ToList(),
                RepeatStart = masterBar.IsRepeatStart,
                RepeatCount = masterBar.IsRepeatEnd ? Math.Max(2, (int)masterBar.RepeatCount) : 0,
                Volta = masterBar.AlternateEndings == 0 ? null
                    : Enumerable.Range(1, 8).Where(pass => ((int)masterBar.AlternateEndings & (1 << (pass - 1))) != 0).ToList(),
                Marker = MarkerOf(masterBar),
                Jump = JumpOf(masterBar),
            });
        }

        // MusicXML says only "D.S." / "D.C." (alphaTab reads its <sound>); a To Coda or a Fine in the song is what makes it
        // "al Coda" / "al Fine" (#177).
        if (file.Format.StartsWith("MusicXML", StringComparison.Ordinal))
        {
            var toCoda = measures.Any(m => m.Jump == Jump.ToCoda);
            var fine = measures.Any(m => m.Marker == Marker.Fine);
            for (var i = 0; i < measures.Count; i++)
                measures[i] = measures[i] with
                {
                    Jump = measures[i].Jump switch
                    {
                        Jump.DalSegno when toCoda => Jump.DalSegnoAlCoda,
                        Jump.DalSegno when fine => Jump.DalSegnoAlFine,
                        Jump.DaCapo when toCoda => Jump.DaCapoAlCoda,
                        Jump.DaCapo when fine => Jump.DaCapoAlFine,
                        var jump => jump,
                    },
                };
        }

        var song = new Song
        {
            Metadata = new SongMetadata(file.Title, file.Artist),
            InitialTempoBpm = initialTempo,
            Measures = measures,
            Sections = sections.Select((s, k) => new Section(s.Name, s.First, k + 1 < sections.Count ? sections[k + 1].First - 1 : measures.Count - 1)).ToList(),
        };
        return new DrumConversion(song, resolver.Unmapped, resolver.Ignored, resolver.Assigned);
    }

    // One voice of a bar: grace beats before a note become its flam (one) or drag (two or more) on the same pad.
    private static IEnumerable<CoreNote> VoiceNotes(Voice voice, long length, Func<AtNote, DrumSound?> soundOf)
    {
        var graces = new List<DrumSound?>(); // null: a grace note without a sound of its own (-1), the ornament of the next hit
        double? onBeat = null; // where on-beat graces start: they take their time from the note (MusicXML drags), which belongs there
        foreach (var beat in voice.Beats)
        {
            if (beat.IsEmpty || beat.IsRest)
                continue;
            if (beat.GraceType != GraceType.None)
            {
                graces.AddRange(beat.Notes.Select(n => n.PercussionArticulation < 0 ? null : soundOf(n)));
                if (beat.GraceType == GraceType.OnBeat)
                    onBeat ??= beat.PlaybackStart;
                continue;
            }
            var offset = (long)Math.Round(onBeat ?? beat.PlaybackStart);
            onBeat = null;
            // Sticking as a beat's text "R" or "L" (Drumpilot's exports, #80, and files that mark it the same way) belongs to the
            // hands' notes of the beat; "RL" cannot say which note is which and is left out.
            var sticking = beat.Text?.Trim() switch { "R" => Sticking.Right, "L" => Sticking.Left, _ => Sticking.None };
            foreach (var note in beat.Notes)
            {
                if (note.IsTieDestination || offset < 0 || offset >= length || soundOf(note) is not { } sound)
                    continue;
                var articulation = sound.Articulation;
                var graceCount = graces.Count(g => g is null || g.Instrument == sound.Instrument);
                if (graceCount == 1)
                    articulation |= Articulation.Flam;
                else if (graceCount > 1)
                    articulation |= Articulation.Drag;
                // Tremolo belongs to the beat in alphaTab; a buzz roll is played with the hands, never the feet.
                if ((beat.TremoloPicking is not null || beat.IsTremolo) && !sound.Instrument.IsPlayedWithFeet())
                    articulation |= Articulation.Buzz;
                var dynamic = note.IsGhost ? Dynamic.Ghost : note.Accentuated != AccentuationType.None ? Dynamic.Accent : Dynamic.Normal;
                yield return new CoreNote(offset, sound.Instrument, sound.Zone, dynamic, articulation,
                    sound.Instrument.IsPlayedWithFeet() ? Sticking.None : sticking);
            }
            graces.Clear();
        }
    }

    /// <summary>The General MIDI key of a note: its articulation's output note (GP7, MusicXML) or the stored number (GP3–GP5, GPX;
    /// Guitar Pro's ids beyond General MIDI become the note they sound, e.g. 104 → 60 Hi Bongo).</summary>
    private static int KeyOf(AtNote note, IList<InstrumentArticulation> articulations)
    {
        var value = (int)note.PercussionArticulation;
        if (articulations.Count == 0)
            return value > 87 && PercussionMapper.GetArticulationById(value) is { } known ? (int)known.OutputMidiNumber : value;
        return value >= 0 && value < articulations.Count ? (int)articulations[value].OutputMidiNumber : -1;
    }

    private static DrumSound? StaffLineSound(AtNote note, IList<InstrumentArticulation> articulations)
    {
        var value = (int)note.PercussionArticulation;
        return value >= 0 && value < articulations.Count ? GeneralMidiDrums.FromStaffLine((int)articulations[value].StaffLine) : null;
    }

    // GP7 marks a choked cymbal with a staccato dot on its articulation (Ride (choke), Crash high (choke) …).
    private static DrumSound WithTechnique(DrumSound sound, AtNote note, IList<InstrumentArticulation> articulations)
    {
        var value = (int)note.PercussionArticulation;
        return value >= 0 && value < articulations.Count && articulations[value].TechniqueSymbol == AlphaTab.Model.MusicFontSymbol.ArticStaccatoAbove
               && sound.Instrument.Group() is InstrumentGroup.Crashes or InstrumentGroup.Ride
            ? sound with { Articulation = sound.Articulation | Articulation.Choke }
            : sound;
    }

    // Drumpilot's own exports name their articulations "HiHat Default Open" (DrumKitLayout): read back exactly.
    private static DrumSound? OwnArticulation(AtNote note, IList<InstrumentArticulation> articulations)
    {
        var value = (int)note.PercussionArticulation;
        if (value < 0 || value >= articulations.Count)
            return null;
        var parts = articulations[value].ElementType.Split(' ');
        if (parts.Length is < 2 or > 3 || !Enum.TryParse<DrumInstrument>(parts[0], out var instrument) || !Enum.TryParse<Zone>(parts[1], out var zone))
            return null;
        var technique = parts.Length == 3 && Enum.TryParse<DrumTechnique>(parts[2], out var t) ? t : DrumTechnique.None;
        return new DrumSound(instrument, zone, technique switch
        {
            DrumTechnique.Open => Articulation.Open,
            DrumTechnique.HalfOpen => Articulation.HalfOpen,
            DrumTechnique.Choke => Articulation.Choke,
            _ => Articulation.None,
        });
    }

    private static Marker MarkerOf(MasterBar bar) =>
        bar.Directions is not { } d ? Marker.None
        : d.Contains(Direction.TargetSegno) ? Marker.Segno
        : d.Contains(Direction.TargetCoda) ? Marker.Coda
        : d.Contains(Direction.TargetFine) ? Marker.Fine
        : Marker.None;

    private static Jump JumpOf(MasterBar bar) =>
        bar.Directions is not { } d ? Jump.None
        : d.Contains(Direction.JumpDaCapoAlFine) ? Jump.DaCapoAlFine
        : d.Contains(Direction.JumpDaCapoAlCoda) ? Jump.DaCapoAlCoda
        : d.Contains(Direction.JumpDaCapo) ? Jump.DaCapo
        : d.Contains(Direction.JumpDalSegnoAlFine) ? Jump.DalSegnoAlFine
        : d.Contains(Direction.JumpDalSegnoAlCoda) ? Jump.DalSegnoAlCoda
        : d.Contains(Direction.JumpDalSegno) ? Jump.DalSegno
        : d.Contains(Direction.JumpDaCoda) ? Jump.ToCoda
        : Jump.None;
}
