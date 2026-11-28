using Drumpilot.App.Services;

namespace Drumpilot.App.Tests;

/// <summary>#222: tests never reach the player's real profile.</summary>
public sealed class TestProfileTests
{
    [Fact]
    public void The_data_folder_of_the_tests_is_a_temporary_one()
    {
        var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Data.DataFolder.Name);
        AppPaths.DataDirectory.ShouldBe(TestProfile.Folder);
        AppPaths.DataDirectory.ShouldNotStartWith(real);
        SettingsStore.DefaultPath.ShouldStartWith(TestProfile.Folder);
    }
}
