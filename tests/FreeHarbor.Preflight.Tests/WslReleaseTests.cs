using FreeHarbor.Core.Releases;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>The installed WSL against the newest release, asked at most once a day (DD378).</summary>
public sealed class WslReleaseTests : IDisposable
{
    private readonly string _folder =
        Path.Combine(Path.GetTempPath(), "fh-wslrelease-" + Guid.NewGuid().ToString("N"));

    private string Cache => Path.Combine(_folder, "wsl-release.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class Feed(Func<string> answer) : IReleaseFeed
    {
        public int Asked { get; private set; }

        public Task<string> LatestAsync(CancellationToken cancellation)
        {
            Asked++;
            return Task.FromResult(answer());
        }
    }

    private const string Stable = """{"tag_name":"2.6.1","prerelease":false,"draft":false}""";

    [Fact]
    public void A_release_tag_is_read_as_three_parts()
    {
        Assert.Equal(new Version(2, 6, 1), WslRelease.In(Stable));
    }

    [Theory]
    [InlineData("""{"tag_name":"2.7.0","prerelease":true}""")]
    [InlineData("""{"tag_name":"2.7.0","draft":true}""")]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("not json")]
    [InlineData("")]
    public void Anything_but_a_published_release_names_no_version(string body)
    {
        // A preview is never offered to a machine on the stable channel, and a rate-limit answer is
        // not a release at all.
        Assert.Null(WslRelease.In(body));
    }

    [Fact]
    public void The_four_part_version_wsl_prints_compares_equal_to_its_three_part_tag()
    {
        // wsl --version says 2.6.1.0; unnormalised that would read as newer than the 2.6.1 tag.
        Assert.Equal(WslCurrency.Current, WslRelease.Compare("2.6.1.0", new Version(2, 6, 1)));
    }

    [Fact]
    public void An_older_install_is_outdated_and_a_newer_one_is_not()
    {
        Assert.Equal(WslCurrency.Outdated, WslRelease.Compare("2.5.10.0", new Version(2, 6, 1)));
        Assert.Equal(WslCurrency.Current, WslRelease.Compare("2.7.0.0", new Version(2, 6, 1)));
    }

    [Fact]
    public void Either_side_unknown_says_nothing_about_currency()
    {
        Assert.Equal(WslCurrency.Unknown, WslRelease.Compare(null, new Version(2, 6, 1)));
        Assert.Equal(WslCurrency.Unknown, WslRelease.Compare("2.5.10.0", null));
    }

    [Fact]
    public async Task GitHub_is_asked_once_a_day_however_often_the_page_opens()
    {
        var feed = new Feed(() => Stable);
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var release = new WslRelease(Cache, () => feed, () => now);

        Assert.Equal(new Version(2, 6, 1), await release.LatestAsync());
        now = now.AddHours(23);
        Assert.Equal(new Version(2, 6, 1), await release.LatestAsync());
        Assert.Equal(1, feed.Asked);

        now = now.AddHours(2);
        await release.LatestAsync();
        Assert.Equal(2, feed.Asked);
    }

    [Fact]
    public async Task A_failed_request_is_silent_remembered_and_keeps_what_was_learnt()
    {
        var fail = false;
        var feed = new Feed(() => fail ? throw new HttpRequestException("offline") : Stable);
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var release = new WslRelease(Cache, () => feed, () => now);

        await release.LatestAsync();
        fail = true;
        now = now.AddDays(2);

        // Offline answers with the version already known, not with nothing.
        Assert.Equal(new Version(2, 6, 1), await release.LatestAsync());

        // And the failure itself counts as the day's question, so a dead network is not re-asked
        // on every visit.
        now = now.AddHours(1);
        await release.LatestAsync();
        Assert.Equal(2, feed.Asked);
    }

    [Fact]
    public async Task A_network_that_never_answered_reads_as_unknown()
    {
        var feed = new Feed(() => throw new HttpRequestException("offline"));
        var release = new WslRelease(Cache, () => feed);

        Assert.Null(await release.LatestAsync());
        Assert.Equal(WslCurrency.Unknown, WslRelease.Compare("2.5.10.0", null));
    }

    [Fact]
    public void The_sentence_names_the_newer_version_and_what_updating_stops()
    {
        var said = WslRelease.Describe("2.5.10.0", new Version(2, 6, 1));

        Assert.Contains("2.6.1 is available", said, StringComparison.Ordinal);
        Assert.Contains("engine", said, StringComparison.Ordinal);
    }
}
