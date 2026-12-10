using System.IO.Compression;
using System.Text;
using FreeHarbor.Core.Api;
using FreeHarbor.Tray.Ui;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>Saving images to a file and loading them back (DD368).</summary>
public sealed class ImageArchiveTests : IDisposable
{
    private readonly string _folder = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), $"freeharbor-archive-{Guid.NewGuid():N}");

    public ImageArchiveTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Path(string endpoint) => $"/{DockerApi.ApiVersion}/{endpoint}";

    private static readonly byte[] Tar = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251))];

    private static string TarResponse() =>
        "HTTP/1.1 200 OK\r\nContent-Type: application/x-tar\r\n"
        + $"Content-Length: {Tar.Length}\r\nApi-Version: 1.55\r\n\r\n";

    private static byte[] With(string head, byte[] body) => [.. Encoding.ASCII.GetBytes(head), .. body];

    [Fact]
    public async Task A_save_asks_for_every_name_and_writes_the_engine_s_bytes()
    {
        await using var daemon = new FakeDockerDaemon()
            .Raw(Path("images/get?names=web%3A1&names=sha256%3Aabc"), With(TarResponse(), Tar));
        using var api = new DockerApi(daemon.PipeName);
        var file = System.IO.Path.Combine(_folder, "images.tar");
        long reported = 0;

        await ImageArchive.SaveAsync(
            t => api.SaveImagesAsync(["web:1", "sha256:abc"], t), file,
            new Sync(done => reported = done), CancellationToken.None);

        Assert.Equal(Tar, await File.ReadAllBytesAsync(file));
        Assert.Equal(Tar.Length, reported);
        Assert.False(File.Exists(ImageArchive.PartialOf(file)));
    }

    [Fact]
    public async Task A_save_to_a_tar_gz_is_gzipped()
    {
        var file = System.IO.Path.Combine(_folder, "web.tar.gz");

        await ImageArchive.SaveAsync(
            _ => Task.FromResult<Stream>(new MemoryStream(Tar)), file, null, CancellationToken.None);

        await using var zipped = new GZipStream(File.OpenRead(file), CompressionMode.Decompress);
        using var back = new MemoryStream();
        await zipped.CopyToAsync(back);
        Assert.Equal(Tar, back.ToArray());
    }

    [Fact]
    public async Task A_cancelled_save_leaves_no_file_behind()
    {
        var file = System.IO.Path.Combine(_folder, "web.tar");
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageArchive.SaveAsync(
            _ => Task.FromResult<Stream>(new Breaking(cancel)), file, null, cancel.Token));

        Assert.False(File.Exists(file));
        Assert.False(File.Exists(ImageArchive.PartialOf(file)));
    }

    [Fact]
    public async Task A_load_sends_the_file_and_reads_what_came_back()
    {
        const string answer =
            "{\"stream\":\"The image web:1 already exists, renaming the old one with ID sha256:old to empty string\\n\"}\n"
            + "{\"stream\":\"Loaded image: web:1\\n\"}\n"
            + "{\"stream\":\"Loaded image ID: sha256:abc\\n\"}\n";
        await using var daemon = new FakeDockerDaemon().Json(Path("images/load?quiet=1"), answer);
        using var api = new DockerApi(daemon.PipeName);
        var file = System.IO.Path.Combine(_folder, "in.tar");
        await File.WriteAllBytesAsync(file, Tar);
        long reported = 0;

        var loaded = await ImageArchive.LoadAsync(
            api.LoadImagesAsync, file, new Sync(done => reported = done), CancellationToken.None);

        Assert.Equal(["web:1"], loaded.Tags);
        Assert.Equal(["web:1"], loaded.Replaced);
        Assert.Equal(["sha256:abc"], loaded.Ids);
        Assert.Equal(Tar.Length, reported);
        Assert.Contains(daemon.Requested, line => line.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public void An_error_line_in_a_load_s_answer_is_a_refusal()
    {
        var refused = Assert.Throws<DockerApiException>(() => ImageArchive.Read(
            ["{\"errorDetail\":{\"message\":\"unexpected EOF\"},\"error\":\"unexpected EOF\"}"]));

        Assert.Contains("unexpected EOF", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("web.tar", false)]
    [InlineData("web.tar.gz", true)]
    [InlineData("web.TGZ", true)]
    public void Only_a_gz_name_is_compressed(string file, bool compressed) =>
        Assert.Equal(compressed, ImageArchive.Compresses(file));

    // ---- what the page says ---------------------------------------------------------------------

    private static ImageRow Row(string repository, string tag, long size = 100, string id = "sha256:1111111111111111111111") =>
        new(repository, tag, size, [], repository == "<none>", id);

    [Fact]
    public void A_save_names_a_tag_and_an_untagged_image_by_id() =>
        Assert.Equal(
            ["ghcr.io/acme/web:1.2", "sha256:2222222222222222222222"],
            ImageTransfer.Names([Row("ghcr.io/acme/web", "1.2"), Row("<none>", "<none>", id: "sha256:2222222222222222222222")]));

    [Fact]
    public void One_tagged_image_suggests_its_own_file_name()
    {
        Assert.Equal("ghcr.io-acme-web-1.2.tar", ImageTransfer.SuggestedFile([Row("ghcr.io/acme/web", "1.2")]));
        Assert.Equal("images.tar", ImageTransfer.SuggestedFile([Row("a", "1"), Row("b", "2")]));
    }

    [Fact]
    public void A_load_names_each_tag_and_what_it_replaced() =>
        Assert.Equal(
            "Loaded web:1 and db:16. web:1 named another image before, which is now untagged.",
            ImageTransfer.Loaded(new ImagesLoaded(["web:1", "db:16"], ["web:1"], [])));

    [Fact]
    public void Progress_never_reads_past_its_own_estimate() =>
        Assert.Equal(
            "Saving 2.0 KB of about 2.0 KB…",
            ImageTransfer.Progress("Saving", 2_000, 1_000));

    /// <summary>A progress that reports at once, on the calling thread.</summary>
    private sealed class Sync(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    /// <summary>A stream that hands over some bytes, then cancels the save mid-way.</summary>
    private sealed class Breaking(CancellationTokenSource cancel) : MemoryStream(new byte[100_000])
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position > 0)
            {
                await cancel.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }
    }
}
