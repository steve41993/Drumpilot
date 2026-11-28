using System.Globalization;
using System.Xml.Linq;
using Drumpilot.Core.Music;
using AlphaTab.Model;
using CoreNote = Drumpilot.Core.Music.Note;
using Duration = AlphaTab.Model.Duration;

namespace Drumpilot.Notation.Export;

/// <summary>
/// A song as partwise MusicXML 4.0 for notation programs (MuseScore, Sibelius, Dorico, Finale; #177). Our own writer: alphaTab
/// reads MusicXML but cannot write it. One percussion part on a five-line staff, written as the notation shows it (the same
/// durations, rests and triplets as <see cref="ScoreConverter"/>):
/// <list type="bullet">
/// <item>every sound of the kit is a <c>score-instrument</c> named as Drumpilot names it ("HiHat Default Open") with its General
/// MIDI key; each note is <c>unpitched</c> at its staff position with its notehead and the instrument;</item>
/// <item>ghosts in parentheses, accents, flams and drags as grace notes, buzz rolls as unmeasured tremolo, open / closed hi-hat
/// as "o" / "+", choked cymbals with a staccato dot, sticking as the beat's fingering;</item>
/// <item>time signatures, tempo (metronome mark and <c>sound tempo</c>), sections as rehearsal marks, repeats, endings, segno,
/// coda, Fine and the D.C. / D.S. / To Coda instructions.</item>
/// </list>
/// </summary>
public static class MusicXmlExport
{
    private const int Divisions = Ticks.PerQuarter; // durations in our own ticks

    public static byte[] Export(Song song)
    {
        var kit = DrumKitLayout.Weinberg;
        var part = new XElement("part", new XAttribute("id", "P1"));
        var previousSignature = (TimeSignature?)null;
        for (var i = 0; i < song.Measures.Count; i++)
        {
            var measure = song.Measures[i];
            var element = new XElement("measure", new XAttribute("number", i + 1));
            // Endings and the start of a repeat are left barlines.
            var ending = Ending(song, i);
            if (measure.RepeatStart || ending is { Starts: true })
                element.Add(new XElement("barline", new XAttribute("location", "left"),
                    new XElement("bar-style", measure.RepeatStart ? "heavy-light" : "regular"),
                    ending is { Starts: true } ? new XElement("ending", new XAttribute("number", ending.Value.Number), new XAttribute("type", "start"), ending.Value.Text) : null,
                    measure.RepeatStart ? new XElement("repeat", new XAttribute("direction", "forward")) : null));
            if (i == 0 || measure.TimeSignature != previousSignature)
                element.Add(Attributes(measure.TimeSignature, first: i == 0));
            previousSignature = measure.TimeSignature;
            if (song.Sections.FirstOrDefault(s => s.FirstMeasure == i) is { } section)
                element.Add(Direction("above", new XElement("rehearsal", section.Name)));
            if (i == 0)
                element.Add(Tempo(song.InitialTempoBpm));
            switch (measure.Marker)
            {
                case Marker.Segno:
                    element.Add(Direction("above", new XElement("segno"), new XElement("sound", new XAttribute("segno", "segno"))));
                    break;
                case Marker.Coda:
                    element.Add(Direction("above", new XElement("coda"), new XElement("sound", new XAttribute("coda", "coda"))));
                    break;
            }
            Notes(element, measure, kit, first: i == 0);
            switch (measure.Marker)
            {
                case Marker.Fine:
                    element.Add(Direction("above", new XElement("words", "Fine")));
                    element.Add(new XElement("sound", new XAttribute("fine", "yes")));
                    break;
            }
            foreach (var jump in Jump(measure.Jump))
                element.Add(jump);
            if (measure.RepeatCount > 0 || ending is { Stops: true })
                element.Add(new XElement("barline", new XAttribute("location", "right"),
                    new XElement("bar-style", measure.RepeatCount > 0 ? "light-heavy" : "regular"),
                    ending is { Stops: true } ? new XElement("ending", new XAttribute("number", ending.Value.Number),
                        new XAttribute("type", measure.RepeatCount > 0 || !ending.Value.Last ? "stop" : "discontinue")) : null,
                    measure.RepeatCount > 0 ? new XElement("repeat", new XAttribute("direction", "backward"), new XAttribute("times", measure.RepeatCount)) : null));
            part.Add(element);
        }

        var instruments = kit.Glyphs.Select((g, i) => (Glyph: g, Id: $"P1-I{i + 1}")).ToList();
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null),
            new XElement("score-partwise", new XAttribute("version", "4.0"),
                new XElement("work", new XElement("work-title", song.Metadata.Title)),
                new XElement("movement-title", song.Metadata.Title),
                new XElement("identification",
                    string.IsNullOrWhiteSpace(song.Metadata.Artist) ? null : new XElement("creator", new XAttribute("type", "composer"), song.Metadata.Artist),
                    new XElement("encoding", new XElement("software", "Drumpilot"))),
                new XElement("part-list", new XElement("score-part", new XAttribute("id", "P1"),
                    new XElement("part-name", "Drums"),
                    new XElement("part-abbreviation", "Dr."),
                    instruments.Select(x => new XElement("score-instrument", new XAttribute("id", x.Id), new XElement("instrument-name", x.Glyph.Name))),
                    instruments.Select(x => new XElement("midi-instrument", new XAttribute("id", x.Id),
                        new XElement("midi-channel", 10), new XElement("midi-unpitched", x.Glyph.MidiNote + 1))))),
                part));
        using var stream = new MemoryStream();
        using (var writer = System.Xml.XmlWriter.Create(stream, new System.Xml.XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false), Indent = true }))
            document.Save(writer); // UTF-8 without a byte-order mark, as MusicXML files are
        return stream.ToArray();
    }

    private static XElement Attributes(TimeSignature signature, bool first) => new("attributes",
        first ? new XElement("divisions", Divisions) : null,
        new XElement("time", new XElement("beats", signature.Numerator), new XElement("beat-type", signature.Denominator)),
        first ? new XElement("clef", new XElement("sign", "percussion")) : null,
        first ? new XElement("staff-details", new XElement("staff-lines", 5)) : null);

    private static XElement Direction(string placement, params object?[] content)
    {
        var sound = content.OfType<XElement>().Where(e => e.Name == "sound").ToList();
        return new XElement("direction", new XAttribute("placement", placement),
            new XElement("direction-type", content.OfType<XElement>().Where(e => e.Name != "sound")), sound);
    }

    private static XElement Tempo(double bpm) => Direction("above",
        new XElement("metronome", new XElement("beat-unit", "quarter"), new XElement("per-minute", Format(bpm))),
        new XElement("sound", new XAttribute("tempo", Format(bpm))));

    private static string Format(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    // A jump: its words for the eye, and a <sound> of its own for programs that play it (alphaTab reads only a <sound> outside a
    // direction; "al Coda" / "al Fine" is what the To Coda or the Fine of the song make of it).
    private static IEnumerable<XElement> Jump(Jump jump)
    {
        var (text, sound) = jump switch
        {
            Core.Music.Jump.DaCapo => ("D.C.", new XAttribute("dacapo", "yes")),
            Core.Music.Jump.DaCapoAlFine => ("D.C. al Fine", new XAttribute("dacapo", "yes")),
            Core.Music.Jump.DaCapoAlCoda => ("D.C. al Coda", new XAttribute("dacapo", "yes")),
            Core.Music.Jump.DalSegno => ("D.S.", new XAttribute("dalsegno", "segno")),
            Core.Music.Jump.DalSegnoAlFine => ("D.S. al Fine", new XAttribute("dalsegno", "segno")),
            Core.Music.Jump.DalSegnoAlCoda => ("D.S. al Coda", new XAttribute("dalsegno", "segno")),
            Core.Music.Jump.ToCoda => ("To Coda", new XAttribute("tocoda", "coda")),
            _ => ((string?)null, (XAttribute?)null),
        };
        return text is null ? [] : [Direction("above", new XElement("words", text)), new XElement("sound", sound)];
    }

    // An ending's left / right barline: the numbers of the passes ("1" or "1, 2"), and whether it is the last ending of its repeat.
    private static (bool Starts, bool Stops, string Number, string Text, bool Last)? Ending(Song song, int index)
    {
        if (song.Measures[index].Volta is not { Count: > 0 } volta)
            return null;
        bool Same(int i) => i >= 0 && i < song.Measures.Count && song.Measures[i].Volta is { } v && v.SequenceEqual(volta);
        var number = string.Join(", ", volta);
        var later = index + 1 < song.Measures.Count && song.Measures[index + 1].Volta is { Count: > 0 } && !Same(index + 1);
        return (!Same(index - 1), !Same(index + 1), number, number + ".", !later);
    }

    // The notes of a measure: rests and notes as written, chords, graces, tuplets, tempo changes where they fall.
    private static void Notes(XElement measure, Measure source, DrumKitLayout kit, bool first)
    {
        var signature = source.TimeSignature;
        long position = 0, tupletStart = -1;
        var tempos = new Queue<TempoMark>(source.TempoMarks.Where(t => !first || t.Offset > 0)); // bar 1 starts with the song's tempo
        var events = ScoreConverter.Events(source.Notes, signature).ToList();
        for (var e = 0; e < events.Count; e++)
        {
            var (written, isNote, tuplet, chord) = events[e];
            var actual = tuplet ? written.Ticks * 2 / 3 : written.Ticks;
            while (tempos.Count > 0 && tempos.Peek().Offset <= position)
                measure.Add(Tempo(tempos.Dequeue().Bpm));
            // A triplet group is one beat: it starts where the beat starts and stops where the beat is full.
            var beatLength = signature.TicksPerBeat;
            var startsGroup = tuplet && position % beatLength == 0;
            var stopsGroup = tuplet && (position + actual) % beatLength == 0;
            if (startsGroup)
                tupletStart = position;

            if (!isNote)
                measure.Add(new XElement("note", new XElement("rest"), new XElement("duration", actual), new XElement("voice", 1),
                    Type(written), Dots(written), TimeModification(tuplet), Tuplet(startsGroup, stopsGroup) is { } bracket ? new XElement("notations", bracket) : null));
            else
            {
                foreach (var grace in Graces(chord, kit))
                    measure.Add(grace);
                if (ScoreConverter.StickingText(chord) is { Length: > 0 } sticking)
                    measure.Add(Direction("below", new XElement("words", sticking)));
                for (var n = 0; n < chord.Count; n++)
                    measure.Add(Note(chord[n], kit, n > 0, written, actual, tuplet, n == 0 && startsGroup, n == 0 && stopsGroup));
            }
            position += actual;
        }
    }

    private static XElement Note(CoreNote note, DrumKitLayout kit, bool chord, ScoreConverter.Written written, long actual, bool tuplet, bool startsGroup, bool stopsGroup)
    {
        var index = kit.ArticulationIndex(note);
        var glyph = kit.Glyphs[index];
        var notations = new List<XElement>();
        if (Tuplet(startsGroup, stopsGroup) is { } t)
            notations.Add(t);
        var articulations = new List<XElement>();
        if (note.Dynamic == Dynamic.Accent)
            articulations.Add(new XElement("accent"));
        if (DrumKitLayout.TechniqueOf(note) == DrumTechnique.Choke)
            articulations.Add(new XElement("staccato"));
        if (articulations.Count > 0)
            notations.Add(new XElement("articulations", articulations));
        var technique = DrumKitLayout.TechniqueOf(note) switch
        {
            DrumTechnique.Open => new XElement("open"),
            DrumTechnique.HalfOpen => new XElement("half-muted"),
            _ when note.Articulation.HasFlag(Articulation.Closed) => new XElement("stopped"),
            _ => null,
        };
        if (technique is not null)
            notations.Add(new XElement("technical", technique));
        if (note.Articulation.HasFlag(Articulation.Buzz))
            notations.Add(new XElement("ornaments", new XElement("tremolo", new XAttribute("type", "unmeasured"), 0)));
        return new XElement("note",
            chord ? new XElement("chord") : null,
            Unpitched(glyph.StaffLine),
            new XElement("duration", actual),
            new XElement("instrument", new XAttribute("id", $"P1-I{index + 1}")),
            new XElement("voice", 1),
            Type(written), Dots(written), TimeModification(tuplet),
            new XElement("stem", "up"),
            Notehead(glyph.NoteHead, note.Dynamic == Dynamic.Ghost),
            notations.Count > 0 ? new XElement("notations", notations) : null);
    }

    // Flam: one slashed grace eighth; drag: two grace sixteenths; on the instruments that carry the ornament (as on screen).
    private static IEnumerable<XElement> Graces(IReadOnlyList<CoreNote> chord, DrumKitLayout kit)
    {
        IEnumerable<XElement> Grace(List<CoreNote> notes, string type, bool slash) => notes.Select((n, i) =>
        {
            var index = kit.ArticulationIndex(n with { Articulation = Articulation.None, Dynamic = Dynamic.Normal });
            return new XElement("note", new XElement("grace", slash ? new XAttribute("slash", "yes") : null), i > 0 ? new XElement("chord") : null,
                Unpitched(kit.Glyphs[index].StaffLine), new XElement("instrument", new XAttribute("id", $"P1-I{index + 1}")),
                new XElement("voice", 1), new XElement("type", type), new XElement("stem", "up"), Notehead(kit.Glyphs[index].NoteHead, false));
        });
        var flams = chord.Where(n => n.Articulation.HasFlag(Articulation.Flam)).ToList();
        var drags = chord.Where(n => n.Articulation.HasFlag(Articulation.Drag)).ToList();
        if (flams.Count > 0)
            foreach (var g in Grace(flams, "eighth", slash: true))
                yield return g;
        if (drags.Count > 0)
            for (var k = 0; k < 2; k++)
                foreach (var g in Grace(drags, "16th", slash: false))
                    yield return g;
    }

    // The staff position of a staff line of DrumKitLayout: line 0 is the top line (F5), each step a line or space lower.
    private static XElement Unpitched(int staffLine)
    {
        const string steps = "CDEFGAB";
        var diatonic = 5 * 7 + 3 - staffLine; // F5
        return new XElement("unpitched", new XElement("display-step", steps[diatonic % 7].ToString()), new XElement("display-octave", diatonic / 7));
    }

    private static XElement? Notehead(MusicFontSymbol head, bool ghost)
    {
        var name = head switch
        {
            MusicFontSymbol.NoteheadXBlack => "x",
            MusicFontSymbol.NoteheadXOrnate => "circle-x",
            MusicFontSymbol.NoteheadCircleX => "circle-x",
            MusicFontSymbol.NoteheadCircleSlash => "circle dot",
            MusicFontSymbol.NoteheadDiamondBlack => "diamond",
            MusicFontSymbol.NoteheadSlashedBlack1 => "slashed",
            MusicFontSymbol.NoteheadTriangleUpBlack => "triangle",
            MusicFontSymbol.NoteheadPlusBlack => "cross",
            _ => "normal",
        };
        return name == "normal" && !ghost ? null : new XElement("notehead", ghost ? new XAttribute("parentheses", "yes") : null, name);
    }

    private static XElement Type(ScoreConverter.Written written) => new("type", written.Duration switch
    {
        Duration.Whole => "whole",
        Duration.Half => "half",
        Duration.Quarter => "quarter",
        Duration.Eighth => "eighth",
        Duration.Sixteenth => "16th",
        Duration.ThirtySecond => "32nd",
        _ => "64th",
    });

    private static IEnumerable<XElement> Dots(ScoreConverter.Written written) => Enumerable.Range(0, written.Dots).Select(_ => new XElement("dot"));

    private static XElement? TimeModification(bool tuplet) => tuplet
        ? new XElement("time-modification", new XElement("actual-notes", 3), new XElement("normal-notes", 2))
        : null;

    private static XElement? Tuplet(bool starts, bool stops) =>
        starts && stops ? null // a single note filling the beat needs no bracket
        : starts ? new XElement("tuplet", new XAttribute("type", "start"), new XAttribute("bracket", "yes"))
        : stops ? new XElement("tuplet", new XAttribute("type", "stop"))
        : null;
}
