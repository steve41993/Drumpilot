using Drumpilot.App.Services;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>#69: an exercise an assistant adds through the product bridge.</summary>
public sealed class ProductBridgeTests
{
    [Fact]
    public void An_exercise_from_grid_text_is_written_at_its_goal_tempo()
    {
        var song = ProductBridgeHost.Exercise("Ghost notes", "Soft notes between the backbeat", ["Funk"], 85,
            "HiHat: x-x-x-x-x-x-x-x- | x-x-x-x-x-x-x-x-\nSnare: --g-X--g--g-X--- | --g-X--g--g-X-g-\nKick: x-----x---x-----");
        song.Metadata.Title.ShouldBe("Ghost notes");
        song.Metadata.Tags.ShouldBe(["Funk"]);
        song.Metadata.Description.ShouldBe("Soft notes between the backbeat");
        song.InitialTempoBpm.ShouldBe(85);
        song.Measures.Count.ShouldBe(2);
        song.Measures[1].Notes.Count(n => n is { Instrument: DrumInstrument.Snare, Dynamic: Dynamic.Ghost }).ShouldBe(4);
    }

    [Fact]
    public void An_exercise_needs_a_title() =>
        Should.Throw<ArgumentException>(() => ProductBridgeHost.Exercise(" ", null, [], 90, "Snare: x---")).Message.ShouldContain("'title'");

    [Fact]
    public void A_grid_with_a_mistake_adds_nothing() =>
        Should.Throw<ArgumentException>(() => ProductBridgeHost.Exercise("X", null, [], 90, "Snare: x--y")).Message.ShouldContain("'y'");
}
