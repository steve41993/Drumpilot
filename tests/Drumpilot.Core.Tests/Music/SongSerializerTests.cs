using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

public class SongSerializerTests
{
    private static Song Sample() => new()
    {
        Metadata = new SongMetadata("Round Trip", "Me") { Tags = ["Funk"] },
        InitialTempoBpm = 96,
        Measures =
        [
            new Measure
            {
                RepeatStart = true,
                Notes =
                [
                    new Note(0, DrumInstrument.Kick),
                    new Note(0, DrumInstrument.HiHat, Articulation: Articulation.Open | Articulation.Choke),
                    new Note(240, DrumInstrument.Snare, Zone.CrossStick, Dynamic.Ghost, Sticking: Sticking.Left),
                    new Note(960, DrumInstrument.Ride, Zone.Bell, Dynamic.Accent, Articulation.Flam, Sticking.Right),
                ],
            },
            new Measure { RepeatCount = 3, Volta = [1, 2], TempoMarks = [new TempoMark(1920, 120)] },
            new Measure { Volta = [3], Marker = Marker.Fine, Jump = Jump.DaCapoAlFine, TimeSignature = new TimeSignature(5, 8) },
        ],
        Sections = [new Section("A", 0, 2)],
    };

    [Fact]
    public void Round_trip_preserves_the_song()
    {
        var json = SongSerializer.ToJson(Sample());
        var back = SongSerializer.FromJson(json);

        SongSerializer.ToJson(back).ShouldBe(json);
        back.Measures[0].Notes[1].Articulation.ShouldBe(Articulation.Open | Articulation.Choke);
        back.Measures[2].TimeSignature.ShouldBe(new TimeSignature(5, 8));
        back.Measures[1].Volta.ShouldBe([1, 2]);
        back.Metadata.Tags.ShouldBe(["Funk"]);
    }

    [Fact]
    public void Json_is_versioned_readable_and_compact()
    {
        var json = SongSerializer.ToJson(Sample());
        json.ShouldStartWith("{\"schemaVersion\":1,");
        json.ShouldContain("\"instrument\":\"crossStick\"".Replace("instrument", "zone"));
        json.ShouldContain("\"articulation\":\"open, choke\"");
        json.ShouldNotContain("\"dynamic\":\"normal\""); // defaults are omitted
        json.ShouldNotContain("ticksPerMeasure"); // computed properties are not stored
        SongSerializer.ToJson(Sample() with { Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Crash1)] }], Sections = [] })
            .ShouldContain("\"instrument\":\"crash1\""); // first enum value is still written
        json.ShouldNotContain("\"length\"");
    }

    [Fact]
    public void Missing_optional_values_get_their_defaults()
    {
        var song = SongSerializer.FromJson("""{"schemaVersion":1,"song":{"metadata":{"title":"Minimal"},"measures":[{"notes":[{"offset":0,"instrument":"kick"}]}]}}""");
        song.InitialTempoBpm.ShouldBe(120);
        song.Measures[0].TimeSignature.ShouldBe(TimeSignature.FourFour);
        song.Measures[0].Notes[0].ShouldBe(new Note(0, DrumInstrument.Kick));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"schemaVersion":2,"song":{"metadata":{"title":"x"}}}""")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"song":{"metadata":{"title":"x"},"measures":[{"notes":[{"offset":5000,"instrument":"kick"}]}]}}""")]
    [InlineData("""{"schemaVersion":1,"song":{"metadata":{"title":"x"},"measures":[{"timeSignature":{"numerator":4,"denominator":3}}]}}""")]
    public void Invalid_input_is_rejected(string json) =>
        Should.Throw<InvalidDataException>(() => SongSerializer.FromJson(json));
}
