using Drumpilot.Core.Music;

namespace Drumpilot.Midi.Tests;

public class MappingProfileTests
{
    private static readonly MappedPad Snare = new(DrumInstrument.Snare);
    private static readonly MappedPad SnareRim = new(DrumInstrument.Snare, Zone.Rim);

    [Fact]
    public void Older_profiles_with_a_row_per_zone_are_merged_into_the_voices()
    {
        // #118: what the mapping had before (31 rows) becomes the editor's voices plus rimshot, cross-stick and ride bell.
        var old = new MappingProfile("Crimson", [
            new(new(DrumInstrument.HiHat), [8], 10, 120),
            new(new(DrumInstrument.HiHat, Zone.Default, Articulation.Open), [46]),
            new(new(DrumInstrument.HiHat, Zone.Edge), [22], 5, 127),
            new(new(DrumInstrument.Tom1, Zone.Rim), [50]),
            new(new(DrumInstrument.Tom1), [48]),
            new(new(DrumInstrument.Crash1, Zone.Edge), [55]),
            new(new(DrumInstrument.Crash1), [49]),
            new(new(DrumInstrument.Crash2), [57]),
            new(new(DrumInstrument.Ride, Zone.Edge), [59]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
            new(SnareRim, [40]),
        ]);
        var simple = old.Simplified();
        simple.Pads.Select(p => (p.Pad, string.Join(" ", p.Notes))).ShouldBe([
            (SnareRim, "40"),
            (new MappedPad(DrumInstrument.HiHat), "8 46 22"),
            (new MappedPad(DrumInstrument.Tom1), "50 48"),
            (new MappedPad(DrumInstrument.Crash1), "55 49"),
            (new MappedPad(DrumInstrument.Ride), "59"),
            (new MappedPad(DrumInstrument.Ride, Zone.Bell), "53"),
            (new MappedPad(DrumInstrument.Crash2), "57"), // an optional voice (#119)
        ]);
        var hiHat = simple.Pads.Single(p => p.Pad.Instrument == DrumInstrument.HiHat);
        hiHat.OpenNotes.ShouldBe([46]);
        (hiHat.VelocityMin, hiHat.VelocityMax).ShouldBe((1, 127)); // the widest of the merged rows
        simple.Simplified().ShouldBeSameAs(simple);

        // Files and stored profiles of schema 1 are merged when read.
        var v1 = MappingProfileJson.ToJson(old).Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1", StringComparison.Ordinal);
        MappingProfileJson.FromJson(v1).Pads.Count.ShouldBe(simple.Pads.Count);
    }

    [Fact]
    public void Without_pedal_data_the_hi_hat_open_notes_decide()
    {
        var kit = new KitInput(MappingProfile.GeneralMidi);
        kit.Read(MidiMessage.NoteOnMessage(46, 100, 0))!.HiHatOpen.ShouldBeTrue();
        kit.Read(MidiMessage.NoteOnMessage(42, 100, 0))!.HiHatOpen.ShouldBeFalse();
        kit.Read(new MidiMessage(0, 0xB9, 4, 127)); // the pedal closes: now it decides
        kit.Read(MidiMessage.NoteOnMessage(46, 100, 0))!.HiHatOpen.ShouldBeFalse();
    }

    [Fact]
    public void A_note_belongs_to_one_pad_only()
    {
        var profile = MappingProfile.GeneralMidi.WithPad(new PadMapping(SnareRim, [40, 38]));
        profile.Map(38).ShouldBe(SnareRim);
        profile.Pads.Single(p => p.Pad == Snare).Notes.ShouldBeEmpty();
        profile.Pads.Select(p => p.Pad).ShouldBe(MappingProfile.GeneralMidi.Pads.Select(p => p.Pad)); // order kept
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(66, 64)]
    [InlineData(127, 127)]
    [InlineData(2, 1)] // below the range
    public void Velocity_is_stretched_from_the_pads_range(int raw, int normalized) =>
        new PadMapping(Snare, [38], 5, 127).Normalize(raw).ShouldBe(normalized);

    [Fact]
    public void Json_round_trips()
    {
        var profile = MappingProfile.GeneralMidi.WithPad(new PadMapping(Snare, [38, 8], 5, 120)) with { Name = "Crimson II", HiHatOpenBelow = 60 };
        var back = MappingProfileJson.FromJson(MappingProfileJson.ToJson(profile));
        back.Name.ShouldBe("Crimson II");
        back.HiHatOpenBelow.ShouldBe(60);
        back.Find(8).ShouldBe(new PadMapping(Snare, [38, 8], 5, 120), new PadMappingComparer());
        back.Pads.Count.ShouldBe(profile.Pads.Count);
        MappingProfileJson.ToJson(profile).ShouldContain("\"instrument\": \"snare\"");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("""{"schemaVersion":99,"name":"x","pads":[]}""")]
    [InlineData("""{"schemaVersion":1,"name":"x","pads":[{"pad":{"instrument":"kick"},"notes":[200]}]}""")]
    public void Invalid_json_is_rejected(string json) =>
        Should.Throw<FormatException>(() => MappingProfileJson.FromJson(json));

    private sealed class PadMappingComparer : IEqualityComparer<PadMapping>
    {
        public bool Equals(PadMapping? x, PadMapping? y) =>
            x!.Pad == y!.Pad && x.Notes.SequenceEqual(y.Notes) && x.VelocityMin == y.VelocityMin && x.VelocityMax == y.VelocityMax;

        public int GetHashCode(PadMapping obj) => obj.Pad.GetHashCode();
    }
}

public class KitInputTests
{
    private readonly KitInput _kit = new(MappingProfile.GeneralMidi);

    private static MidiMessage Cc(int controller, int value) => new(0, 0xB9, (byte)controller, (byte)value);

    [Fact]
    public void Notes_become_hits_with_their_pad()
    {
        var hit = _kit.Read(MidiMessage.NoteOnMessage(38, 96, 42))!;
        (hit.Kind, hit.Pad, hit.Velocity, hit.Timestamp).ShouldBe((KitEventKind.Hit, new MappedPad(DrumInstrument.Snare), 96, 42L));
    }

    [Fact]
    public void Unknown_notes_are_hits_without_a_pad() => _kit.Read(MidiMessage.NoteOnMessage(61, 90, 0))!.Pad.ShouldBeNull();

    [Fact]
    public void Without_pedal_data_the_note_decides_open_or_closed()
    {
        _kit.Read(MidiMessage.NoteOnMessage(46, 80, 0))!.HiHatOpen.ShouldBeTrue();
        _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!.HiHatOpen.ShouldBeFalse();
    }

    [Fact]
    public void The_pedal_decides_once_it_sent_a_value()
    {
        _kit.Read(Cc(4, 20))!.Kind.ShouldBe(KitEventKind.Pedal);
        var open = _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!;
        open.HiHatOpen.ShouldBeTrue();
        open.Played.ShouldBe(new MappedPad(DrumInstrument.HiHat, Zone.Default, Articulation.Open));
        _kit.Read(Cc(4, 120));
        _kit.Read(MidiMessage.NoteOnMessage(46, 80, 0))!.HiHatOpen.ShouldBeFalse();
        _kit.Read(MidiMessage.NoteOnMessage(38, 80, 0))!.HiHatOpen.ShouldBeFalse(); // only hi-hat hits
        _kit.Pedal.ShouldBe(120);
    }

    [Fact]
    public void A_pedal_calibrated_for_half_open_tells_three_levels()
    {
        // #77: open below 40, half-open 40–89, closed from 90.
        _kit.Profile = _kit.Profile with { HiHatOpenBelow = 40, HiHatClosedFrom = 90 };
        _kit.Read(Cc(4, 60));
        var half = _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!;
        (half.HiHatOpen, half.HiHatHalfOpen, half.HiHatThreeLevels).ShouldBe((false, true, true));
        half.Played.ShouldBe(new MappedPad(DrumInstrument.HiHat, Zone.Default, Articulation.HalfOpen));
        _kit.Read(Cc(4, 20));
        _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!.Played!.Articulation.ShouldBe(Articulation.Open);
        _kit.Read(Cc(4, 100));
        var closed = _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!;
        (closed.HiHatOpen, closed.HiHatHalfOpen, closed.HiHatThreeLevels).ShouldBe((false, false, true));
        _kit.Read(MidiMessage.NoteOnMessage(38, 80, 0))!.HiHatThreeLevels.ShouldBeFalse(); // only hi-hat hits
    }

    [Fact]
    public void Without_the_half_open_calibration_half_open_counts_as_open_or_closed()
    {
        _kit.Profile.JudgesHalfOpen.ShouldBeFalse();
        _kit.Read(Cc(4, 60));
        var hit = _kit.Read(MidiMessage.NoteOnMessage(42, 80, 0))!;
        (hit.HiHatHalfOpen, hit.HiHatThreeLevels).ShouldBe((false, false));
        (_kit.Profile with { HiHatClosedFrom = 30 }).JudgesHalfOpen.ShouldBeFalse(); // not above the open threshold
    }

    [Fact]
    public void The_half_open_threshold_is_kept_in_the_json()
    {
        var profile = MappingProfile.GeneralMidi with { Name = "Kit", HiHatOpenBelow = 40, HiHatClosedFrom = 90 };
        var back = MappingProfileJson.FromJson(MappingProfileJson.ToJson(profile));
        (back.HiHatOpenBelow, back.HiHatClosedFrom, back.HalfOpenValue).ShouldBe((40, (int?)90, 65));
        MappingProfileJson.FromJson(MappingProfileJson.ToJson(MappingProfile.GeneralMidi)).HiHatClosedFrom.ShouldBeNull();
    }

    [Fact]
    public void Aftertouch_chokes_the_pad_of_its_note() =>
        _kit.Read(new MidiMessage(0, 0xA9, 49, 127))!.ShouldSatisfyAllConditions(
            e => e.Kind.ShouldBe(KitEventKind.Choke),
            e => e.Pad.ShouldBe(new MappedPad(DrumInstrument.Crash1)));

    [Theory]
    [InlineData(0x99, 38, 0)] // note-off as velocity 0
    [InlineData(0xF8, 0, 0)] // clock
    [InlineData(0xB9, 121, 0)] // reset all controllers
    [InlineData(0xB9, 123, 0)] // all notes off
    [InlineData(0xA9, 49, 0)] // aftertouch released
    public void Other_messages_give_nothing(int status, int data1, int data2) =>
        _kit.Read(new MidiMessage(0, (byte)status, (byte)data1, (byte)data2)).ShouldBeNull();

    [Fact]
    public void Velocity_is_normalised_per_pad()
    {
        _kit.Profile = MappingProfile.GeneralMidi.WithPad(new PadMapping(new MappedPad(DrumInstrument.Kick), [36], 8, 127));
        var hit = _kit.Read(MidiMessage.NoteOnMessage(36, 8, 0))!;
        (hit.Raw, hit.Velocity).ShouldBe((8, 1));
    }

    [Fact]
    public void Presets_are_complete_kits_with_each_note_on_one_pad()
    {
        // #76: every preset maps the kit's main voices, notes are MIDI notes, and no note means two pads.
        MappingPresets.All.ShouldNotBeEmpty();
        foreach (var preset in MappingPresets.All)
        {
            var notes = preset.Profile.Pads.SelectMany(p => p.Notes).ToList();
            notes.ShouldAllBe(n => n >= 0 && n <= 127, preset.Name);
            notes.ShouldBeUnique(preset.Name);
            foreach (var instrument in new[] { DrumInstrument.Kick, DrumInstrument.Snare, DrumInstrument.HiHat, DrumInstrument.HiHatPedal,
                         DrumInstrument.Tom1, DrumInstrument.FloorTom, DrumInstrument.Crash1, DrumInstrument.Ride })
                preset.Profile.Pads.ShouldContain(p => p.Pad.Instrument == instrument && p.Notes.Count > 0, $"{preset.Name}: {instrument}");
            preset.Profile.Simplified().ShouldBe(preset.Profile); // already one row per voice (#118)
        }
    }
}
