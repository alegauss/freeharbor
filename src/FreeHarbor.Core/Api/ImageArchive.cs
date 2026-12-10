using System.IO.Compression;
using System.Text.Json;

namespace FreeHarbor.Core.Api;

/// <summary>What a load restored, from the daemon's own lines (DD368).</summary>
/// <param name="Tags">Each tag the archive put back.</param>
/// <param name="Replaced">Each of those that already named another image, which is now untagged.</param>
/// <param name="Ids">Images restored by id alone, which an archive of an untagged image holds.</param>
public sealed record ImagesLoaded(
    IReadOnlyList<string> Tags, IReadOnlyList<string> Replaced, IReadOnlyList<string> Ids);

/// <summary>
/// An image written to a file and read back from one: <c>docker save</c> and <c>docker load</c> (DD368).
/// </summary>
/// <remarks>
/// <para><b>Save, not export.</b> <c>docker export</c> writes a container's filesystem and drops the
/// image's config (CMD, ENTRYPOINT, ENV, exposed ports, the layers), so what the other side imports
/// is not the image that was built. <c>/images/get</c> writes the image with its tags and config, and
/// <c>/images/load</c> restores it intact. Only that pair is here.</para>
///
/// <para>A file named <c>.tar.gz</c> or <c>.tgz</c> is written gzipped. The daemon detects the
/// compression on load, so a load needs no flag and accepts either.</para>
///
/// <para>A save writes to <c>&lt;file&gt;.partial</c> and renames it only once the engine has sent
/// the last byte. A cancelled or failed save deletes the partial file, so a file with the chosen
/// name is always a whole archive.</para>
/// </remarks>
public static class ImageArchive
{
    private const int Buffer = 1 << 16;

    /// <summary>Whether a save to this file is gzipped.</summary>
    /// <param name="file">The file chosen.</param>
    /// <returns>True for <c>.gz</c> and <c>.tgz</c>.</returns>
    public static bool Compresses(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where a save writes before the archive is whole.</summary>
    /// <param name="file">The file chosen.</param>
    /// <returns>The partial file's path.</returns>
    public static string PartialOf(string file) => file + ".partial";

    /// <summary>Write images to a file.</summary>
    /// <param name="open">Opens the engine's archive stream, as <see cref="IEngineClient.SaveImagesAsync"/> does.</param>
    /// <param name="file">Where the archive goes; gzipped when <see cref="Compresses"/> says so.</param>
    /// <param name="progress">Takes the bytes the engine has sent so far.</param>
    /// <param name="cancellation">Cancels the save and deletes the partial file.</param>
    /// <returns>A task that completes once the file is whole.</returns>
    public static async Task SaveAsync(
        Func<CancellationToken, Task<Stream>> open, string file, IProgress<long>? progress,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        var partial = PartialOf(file);
        try
        {
            var source = await open(cancellation).ConfigureAwait(false);
            await using (source.ConfigureAwait(false))
            {
                var target = new FileStream(
                    partial, FileMode.Create, FileAccess.Write, FileShare.None, Buffer, useAsync: true);
                await using (target.ConfigureAwait(false))
                {
                    if (Compresses(file))
                    {
                        var zipped = new GZipStream(target, CompressionLevel.Fastest, leaveOpen: true);
                        await using (zipped.ConfigureAwait(false))
                        {
                            await CopyAsync(source, zipped, progress, cancellation).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        await CopyAsync(source, target, progress, cancellation).ConfigureAwait(false);
                    }
                }
            }

            File.Move(partial, file, overwrite: true);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Read images back from a file.</summary>
    /// <param name="send">Sends the archive and opens the engine's answer, as <see cref="IEngineClient.LoadImagesAsync"/> does.</param>
    /// <param name="file">The archive, plain or compressed.</param>
    /// <param name="progress">Takes the bytes of the file sent so far.</param>
    /// <param name="cancellation">Cancels the load.</param>
    /// <returns>What came back.</returns>
    /// <exception cref="DockerApiException">The engine refused the archive.</exception>
    public static async Task<ImagesLoaded> LoadAsync(
        Func<Stream, CancellationToken, Task<Stream>> send, string file, IProgress<long>? progress,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, Buffer, useAsync: true);
        await using (source.ConfigureAwait(false))
        {
            var counted = new CountingStream(source, progress);
            var answer = await send(counted, cancellation).ConfigureAwait(false);
            await using (answer.ConfigureAwait(false))
            {
                using var reader = new StreamReader(answer);
                var lines = new List<string>();
                while (await reader.ReadLineAsync(cancellation).ConfigureAwait(false) is { } line)
                {
                    lines.Add(line);
                }

                return Read(lines);
            }
        }
    }

    /// <summary>What a load's answer says, line by line.</summary>
    /// <param name="lines">The JSON lines <c>/images/load</c> wrote.</param>
    /// <returns>The tags and ids restored, and the tags that replaced another image's.</returns>
    /// <exception cref="DockerApiException">A line carries the daemon's error.</exception>
    /// <remarks>
    /// The daemon answers 200 before it has read the archive, so a refusal arrives as a line with
    /// an <c>error</c> in it and not as a status. Each restored image is a <c>stream</c> line:
    /// <c>Loaded image: web:1</c>, <c>Loaded image ID: sha256:...</c>, and, where a tag moved,
    /// <c>The image web:1 already exists, renaming the old one with ID ... to empty string</c>.
    /// </remarks>
    public static ImagesLoaded Read(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        List<string> tags = [], replaced = [], ids = [];
        foreach (var line in lines)
        {
            if (line.Trim().Length == 0)
            {
                continue;
            }

            string? said = null, error = null;
            try
            {
                using var json = JsonDocument.Parse(line);
                if (json.RootElement.ValueKind is JsonValueKind.Object)
                {
                    said = Text(json.RootElement, "stream");
                    error = Text(json.RootElement, "error");
                }
            }
            catch (JsonException)
            {
                said = line;
            }

            if (error is { Length: > 0 })
            {
                throw new DockerApiException($"the engine could not load the archive: {error.Trim()}");
            }

            Sort(said?.Trim(), tags, replaced, ids);
        }

        return new ImagesLoaded(tags, replaced, ids);
    }

    private static void Sort(string? said, List<string> tags, List<string> replaced, List<string> ids)
    {
        const string loadedId = "Loaded image ID: ";
        const string loaded = "Loaded image: ";
        const string exists = "The image ";
        const string existsTail = " already exists";
        if (said is null)
        {
            return;
        }

        if (said.StartsWith(loadedId, StringComparison.Ordinal))
        {
            ids.Add(said[loadedId.Length..].Trim());
        }
        else if (said.StartsWith(loaded, StringComparison.Ordinal))
        {
            tags.Add(said[loaded.Length..].Trim());
        }
        else if (said.StartsWith(exists, StringComparison.Ordinal)
            && said.IndexOf(existsTail, StringComparison.Ordinal) is var end and > 0)
        {
            replaced.Add(said[exists.Length..end]);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    private static async Task CopyAsync(
        Stream source, Stream target, IProgress<long>? progress, CancellationToken cancellation)
    {
        var buffer = new byte[Buffer];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellation).ConfigureAwait(false);
            total += read;
            progress?.Report(total);
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Still open somewhere; the next save to the same name overwrites it.
        }
    }

    /// <summary>A read-only stream that reports how much has been read through it.</summary>
    private sealed class CountingStream(Stream inner, IProgress<long>? progress) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Counted(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Counted(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Counted(int read)
        {
            _read += read;
            progress?.Report(_read);
            return read;
        }
    }
}
