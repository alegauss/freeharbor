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
}
