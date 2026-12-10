using FreeHarbor.Tray.Ui.Pages;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>The Engine page keeps a floor under its journal (DD374).</summary>
public sealed class EnginePageFloorTests
{
    [Fact]
    public void The_panels_get_what_the_journals_floor_leaves()
    {
        Assert.Equal(600 - 40 - EnginePage.JournalFloor, EnginePage.PanelsCap(600, 40));
    }

    [Fact]
    public void A_window_too_short_for_both_still_shows_some_panel_to_scroll()
    {
        Assert.Equal(EnginePage.JournalFloor, EnginePage.PanelsCap(200, 40));
    }

    [Fact]
    public void The_floor_holds_several_journal_lines()
    {
        // The journal draws 12-pixel monospace at about sixteen pixels a line.
        Assert.True(EnginePage.JournalFloor >= 8 * 16);
    }
}
