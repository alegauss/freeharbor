using System.Globalization;
using System.Text.Json;

namespace FreeHarbor.Core.Releases;

/// <summary>Where the installed WSL stands against the newest release (DD378).</summary>
public enum WslCurrency
{
    /// <summary>Either side is unknown: WSL did not say its version, or GitHub was never reached.</summary>
    Unknown,

    /// <summary>The installed WSL is the newest release, or newer (a pre-release, say).</summary>
    Current,

    /// <summary>A newer release is published.</summary>
    Outdated,
}

/// <summary>
/// Whether the installed WSL is older than the newest release, asked of GitHub at most once a day
/// (DD378).
/// </summary>
/// <remarks>
/// <para><b>Why the window says this at all.</b> When WSL itself stops answering (DD375) an old WSL
/// is the first thing worth ruling out, and nothing on the Engine page named the version underneath
/// the engine. The installed version is local (<c>wsl --version</c>); the newest one is not, so this
/// reads <c>microsoft/WSL</c>'s latest release.</para>
///
/// <para><b>Silent on every failure</b>, for <see cref="ReleaseCheck"/>'s reason: offline,
/// rate-limited or blocked by a proxy all answer <see cref="WslCurrency.Unknown"/>, and nothing here
/// can complain about a check the user did not start.</para>
///
/// <para><b>Once a day.</b> A WSL release happens every few weeks. The answer and the time it was
/// asked are kept in <c>wsl-release.json</c>, so opening the window ten times costs one request, and
/// a failed request is remembered too: retrying it on every visit would spend the shared hourly
/// allowance on a network that already said no.</para>
///
/// <para><b>Releases only.</b> <c>/releases/latest</c> never names a pre-release or a draft, and the
/// body is checked for both anyway, so a machine on the stable channel is never told to update to a
/// preview. A machine already on a pre-release reads as <see cref="WslCurrency.Current"/>.</para>
/// </remarks>
public sealed class WslRelease
{
    /// <summary>The one release this asks about.</summary>
    public const string LatestReleaseApi = "https://api.github.com/repos/microsoft/WSL/releases/latest";

    /// <summary>How long an answer, or a failure to get one, stands before GitHub is asked again.</summary>
    public static readonly TimeSpan AskEvery = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Layout = new() { WriteIndented = true };

    private readonly string _cache;
    private readonly Func<IReleaseFeed> _feed;
    private readonly Func<DateTimeOffset> _now;

    /// <summary>Construct a check over a cache file.</summary>
    /// <param name="cache">Where the last answer is kept.</param>
    /// <param name="feed">How to build a feed; WSL's GitHub releases unless a test says otherwise.</param>
    /// <param name="now">The clock; the real one unless a test says otherwise.</param>
    public WslRelease(string cache, Func<IReleaseFeed>? feed = null, Func<DateTimeOffset>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cache);
        _cache = cache;
        _feed = feed ?? (() => new GitHubReleaseFeed(LatestReleaseApi));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The newest release, from the cache when it is fresh and from GitHub when it is not.</summary>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The version, or <see langword="null"/> where it is not known.</returns>
    public async Task<Version?> LatestAsync(CancellationToken cancellation = default)
    {
        var kept = Read();
        if (kept is not null && _now() - kept.AskedAt < AskEvery)
        {
            return Parse(kept.Latest);
        }

        Version? latest = null;
        try
        {
            var feed = _feed();
            try
            {
                latest = In(await feed.LatestAsync(cancellation).ConfigureAwait(false));
            }
            finally
            {
                (feed as IDisposable)?.Dispose();
            }
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // See the class remarks: nobody asked to be told the network is down.
        }

        // A failure keeps the last version known, so a day offline does not forget what was learnt.
        var answer = latest ?? Parse(kept?.Latest);
        Write(new Kept(_now(), answer?.ToString(3)));
        return answer;
    }

    /// <summary>Read the version a release description names.</summary>
    /// <param name="json">What GitHub answered.</param>
    /// <returns>
    /// The version, or <see langword="null"/> where the body is not a release, names no version, or
    /// is a pre-release or a draft.
    /// </returns>
    public static Version? In(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object
                || Flag(root, "prerelease") || Flag(root, "draft"))
            {
                return null;
            }

            return root.TryGetProperty("tag_name", out var tag) && tag.ValueKind is JsonValueKind.String
                ? Parse(tag.GetString())
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Compare what <c>wsl --version</c> said with the newest release.</summary>
    /// <param name="installed">The installed version, such as <c>2.5.10.0</c>, or null where unread.</param>
    /// <param name="latest">The newest release, or null where unknown.</param>
    /// <returns>Where the installed WSL stands.</returns>
    public static WslCurrency Compare(string? installed, Version? latest)
    {
        var mine = Parse(installed);
        if (mine is null || latest is null)
        {
            return WslCurrency.Unknown;
        }

        return mine < latest ? WslCurrency.Outdated : WslCurrency.Current;
    }

    /// <summary>A version as three parts, the way WSL tags its releases.</summary>
    /// <param name="text">Such as <c>2.6.1</c> or <c>2.5.10.0</c>.</param>
    /// <returns>The version, or null where the text names none.</returns>
    /// <remarks>
    /// <c>wsl --version</c> prints four parts and the tags carry three; comparing them unnormalised
    /// would read 2.6.1.0 as newer than 2.6.1.
    /// </remarks>
    public static Version? Parse(string? text) =>
        text is not null && ReleaseCheck.TryParseVersion(text, out var version) ? version : null;

    private static bool Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True;

    private Kept? Read()
    {
        try
        {
            return File.Exists(_cache)
                ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(_cache))
                : null;
        }
        catch (Exception failure) when (failure is IOException or JsonException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void Write(Kept kept)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_cache))!);
            File.WriteAllText(_cache, JsonSerializer.Serialize(kept, Layout));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            // Not kept means asked again next time, which is the cost and the whole of it.
        }
    }

    /// <summary>When GitHub was last asked, and the version it named.</summary>
    /// <param name="AskedAt">When.</param>
    /// <param name="Latest">The version, or null where it was not learnt.</param>
    private sealed record Kept(DateTimeOffset AskedAt, string? Latest);

    /// <summary>The sentence the Engine page shows under the installed version.</summary>
    /// <param name="installed">What <c>wsl --version</c> said, or null.</param>
    /// <param name="latest">The newest release, or null.</param>
    /// <returns>One sentence.</returns>
    public static string Describe(string? installed, Version? latest)
    {
        var mine = Parse(installed);
        return Compare(installed, latest) switch
        {
            WslCurrency.Outdated => string.Create(CultureInfo.InvariantCulture,
                $"WSL {latest!.ToString(3)} is available. Updating stops every WSL distribution, the engine included, and starts the engine again."),
            WslCurrency.Current => string.Create(CultureInfo.InvariantCulture,
                $"Up to date: {latest!.ToString(3)} is the newest release."),
            _ when mine is null => "WSL did not report its version.",
            _ => "The newest release could not be checked. Updating anyway is safe: it does nothing when WSL is current.",
        };
    }
}
