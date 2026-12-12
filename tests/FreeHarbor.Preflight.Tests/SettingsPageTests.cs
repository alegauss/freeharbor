using FreeHarbor.Tray.Ui.Pages;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>What the Settings page says while the engine disk moves.</summary>
public sealed class SettingsPageTests
{
    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(65, "1:05")]
    [InlineData(754, "12:34")]
    [InlineData(3725, "62:05")]
    public void A_move_is_timed_in_minutes_and_seconds(int seconds, string said) =>
        Assert.Equal(said, SettingsPage.MoveElapsed(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_sidebar_names_the_details_and_the_engine()
    {
        Assert.Equal(["Details", "Engine"], SettingsPage.Pages);
    }

    [Fact]
    public void A_wsl_update_that_worked_says_so_and_quotes_wsl()
    {
        var said = SettingsPage.WslUpdateOutcome(
            new FreeHarbor.Core.Engine.WslResult(0, "Checking for updates.\nUpdating WSL to 2.6.1.\n", null));

        Assert.StartsWith("WSL updated.", said, StringComparison.Ordinal);
        Assert.Contains("Updating WSL to 2.6.1.", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wsl_update_that_failed_names_its_exit_code()
    {
        var said = SettingsPage.WslUpdateOutcome(new FreeHarbor.Core.Engine.WslResult(1, "", "denied"));

        Assert.Contains("not updated (exit 1)", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wsl_update_that_ran_out_of_time_says_how_long_it_had()
    {
        var said = SettingsPage.WslUpdateOutcome(
            new FreeHarbor.Core.Engine.WslResult(null, "", null, TimedOut: true));

        Assert.Contains("did not finish within 10 minutes", said, StringComparison.Ordinal);
    }
}
