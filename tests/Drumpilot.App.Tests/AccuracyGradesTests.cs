using Drumpilot.App.Services;

namespace Drumpilot.App.Tests;

/// <summary>#149: a last accuracy is shown with its difficulty; its bar takes the colour of its grade band.</summary>
public sealed class AccuracyGradesTests
{
    [Fact]
    public void An_accuracy_is_shown_with_the_difficulty_it_was_played_at()
    {
        AccuracyGrades.Text(0.92, "Normal").ShouldBe("92 % (Normal)");
        AccuracyGrades.Text(0.876, "Custom").ShouldBe("88 % (Custom)");
        AccuracyGrades.Text(0.5, null).ShouldBe("50 %");
    }

    [Theory]
    [InlineData(1.0, "S")]
    [InlineData(0.9, "S")]
    [InlineData(0.89, "A")]
    [InlineData(0.75, "B")]
    [InlineData(0.6, "C")]
    [InlineData(0.55, "D")]
    [InlineData(0.2, "F")]
    public void The_bar_takes_the_grade_band_of_the_accuracy(double accuracy, string grade) => AccuracyGrades.Band(accuracy).ShouldBe(grade);

    [Fact]
    public void Without_an_accuracy_there_is_no_band() => AccuracyGrades.Band(null).ShouldBeEmpty();

    [Fact]
    public void Every_grade_has_its_own_colour_in_both_palettes()
    {
        FeedbackPalette.NormalGrades.Select(g => g.Fill).Distinct().Count().ShouldBe(6);
        FeedbackPalette.OkabeItoGrades.Select(g => g.Fill).Distinct().Count().ShouldBe(6);
    }
}
