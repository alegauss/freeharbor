using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FreeHarbor.Core.Agent;
using FreeHarbor.Core.Api;

namespace FreeHarbor.Core.Bundles;

/// <summary>One service in a bundle, and the image it runs.</summary>
/// <param name="Name">The service name.</param>
/// <param name="Image">The tag the bundle carries for it.</param>
/// <param name="Built">Whether the project builds it, so the bundled file names the image instead.</param>
public sealed record BundleService(string Name, string Image, bool Built);

/// <summary>What a bundle's <c>manifest.json</c> says (DD369).</summary>
/// <param name="Format">The layout's version.</param>
/// <param name="Project">The compose project's name.</param>
/// <param name="Services">Each service and its image.</param>
/// <param name="LeftOut">What the bundle does not carry, a sentence each.</param>
/// <param name="Env">Whether the project's <c>.env</c> is in it.</param>
public sealed record BundleManifest(
    int Format, string Project, IReadOnlyList<BundleService> Services, IReadOnlyList<string> LeftOut, bool Env);

/// <summary>What an export is about to write, before anything is written.</summary>
/// <param name="Manifest">The manifest it will carry, <c>.env</c> not yet chosen.</param>
/// <param name="Compose">The bundled compose file's text.</param>
/// <param name="EnvFile">The project's <c>.env</c>, where it has one.</param>
/// <param name="Missing">Images a service needs that the engine does not hold; an export with any is refused.</param>
public sealed record BundlePlan(
    BundleManifest Manifest, string Compose, string? EnvFile, IReadOnlyList<string> Missing);

/// <summary>
/// A compose project as one file another machine opens and starts (DD369).
/// </summary>
/// <remarks>
/// <para><b>The layout.</b> A <c>.zip</c> holding <c>compose.yaml</c>, <c>images.tar</c>,
/// <c>manifest.json</c> and, only when somebody ticks it, the project's <c>.env</c>. The images are
/// one archive written by DD368's save, so they load with their tags and config intact.</para>
///
/// <para><b>Compose reads the files, twice.</b> The interpolated <c>compose config</c> says which
/// image each service runs: its <c>image:</c>, or for a service with <c>build:</c> and no
/// <c>image:</c>, the <c>&lt;project&gt;-&lt;service&gt;</c> tag compose gives what it builds. The
/// <c>--no-interpolate</c> read is the one written into the bundle, so a value that came from
/// <c>.env</c> is not baked into the file when <c>.env</c> stays behind. In it each <c>build:</c>
/// becomes that <c>image:</c>, so the other machine never builds and needs no source.</para>
///
/// <para><b>What is not carried</b> is listed in the manifest and shown before the export: bind
/// mounts to host paths, the data in named volumes, <c>env_file</c>s and an unticked <c>.env</c>.
/// The bundled file is JSON, which is YAML, so compose reads it as <c>compose.yaml</c>.</para>
/// </remarks>
public static class ProjectBundle
{
    /// <summary>The layout's version, written to every manifest.</summary>
    public const int Format = 1;

    /// <summary>The bundled compose file's name.</summary>
    public const string ComposeEntry = "compose.yaml";

    /// <summary>The images archive's name.</summary>
    public const string ImagesEntry = "images.tar";

    /// <summary>The manifest's name.</summary>
    public const string ManifestEntry = "manifest.json";

    /// <summary>The project's env file's name, in the project and in the bundle.</summary>
    public const string EnvEntry = ".env";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    /// <summary>Read a project through compose and say what an export would write.</summary>
    /// <param name="cli">This install's compose.</param>
    /// <param name="folder">The folder compose ran in.</param>
    /// <param name="files">The project's compose files, in compose's order.</param>
    /// <param name="hasImage">Whether the engine holds a tag.</param>
    /// <returns>The plan, or why compose could not read the project.</returns>
    public static (BundlePlan? Plan, string? Failure) Plan(
        IComposeCli cli, string folder, IReadOnlyList<string> files, Func<string, bool> hasImage)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(files);

        var resolved = cli.Run(folder, ComposeUp.ConfigArguments(files));
        if (!resolved.Succeeded)
        {
            return (null, $"compose could not read the project: {resolved.Failure ?? resolved.Output.Trim()}");
        }

        var raw = cli.Run(folder, [.. ComposeUp.ConfigArguments(files), "--no-interpolate"]);
        if (!raw.Succeeded)
        {
            return (null, $"compose could not read the project: {raw.Failure ?? raw.Output.Trim()}");
        }

        var env = Path.Combine(folder, EnvEntry);
        try
        {
            return (PlanFrom(resolved.Output, raw.Output, hasImage, File.Exists(env) ? env : null), null);
        }
        catch (FormatException exception)
        {
            return (null, exception.Message);
        }
    }

    /// <summary>The plan, from compose's two answers.</summary>
    /// <param name="resolvedOutput">What <c>config --format json</c> wrote.</param>
    /// <param name="rawOutput">What the same with <c>--no-interpolate</c> wrote.</param>
    /// <param name="hasImage">Whether the engine holds a tag.</param>
    /// <param name="envFile">The project's <c>.env</c>, or null.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="FormatException">An answer is not compose's JSON document.</exception>
    public static BundlePlan PlanFrom(
        string resolvedOutput, string rawOutput, Func<string, bool> hasImage, string? envFile)
    {
        ArgumentNullException.ThrowIfNull(hasImage);
        var resolved = Document(resolvedOutput);
        var raw = Document(rawOutput);
        var project = Str(resolved["name"])
            ?? throw new FormatException("compose config named no project");

        var services = new List<BundleService>();
        var leftOut = new List<string>();
        if (resolved["services"] is JsonObject resolvedServices)
        {
            foreach (var (name, node) in resolvedServices)
            {
                if (node is not JsonObject service)
                {
                    continue;
                }

                var built = service["build"] is not null;
                var image = Str(service["image"]) is { Length: > 0 } named
                    ? named
                    : $"{project}-{name}";
                services.Add(new BundleService(name, image, built));
                leftOut.AddRange(LeftOut(name, service));

                if (raw["services"]?[name] is not JsonObject written)
                {
                    continue;
                }

                // The mounts as compose resolved them: uninterpolated, a bind source spelled
                // ${DIR}/src no longer reads as a path and compose takes it for an undefined named
                // volume (measured). Those sources are host paths, already listed as left out.
                if (service["volumes"] is JsonArray mounts)
                {
                    written["volumes"] = mounts.DeepClone();
                }

                if (built)
                {
                    written.Remove("build");
                    written["image"] = image;
                    if (Str(written["pull_policy"]) is "build")
                    {
                        written.Remove("pull_policy");
                    }
                }
            }
        }

        if (resolved["volumes"] is JsonObject volumes)
        {
            leftOut.AddRange(volumes
                .Where(volume => !True(volume.Value?["external"]))
                .Select(volume => $"the data in volume {volume.Key}; it starts empty"));
        }

        var missing = services.Select(service => service.Image).Distinct(StringComparer.Ordinal)
            .Where(image => !hasImage(image)).ToList();
        var manifest = new BundleManifest(Format, project, services, leftOut, Env: false);
        return new BundlePlan(manifest, raw.ToJsonString(Json), envFile, missing);
    }

    /// <summary>Write the bundle.</summary>
    /// <param name="plan">What <see cref="Plan"/> said; refused while any image is missing.</param>
    /// <param name="withEnv">Whether the project's <c>.env</c> goes in, which may hold secrets.</param>
    /// <param name="file">Where the <c>.zip</c> goes.</param>
    /// <param name="saveImages">Writes the images to a file, as <see cref="ImageArchive.SaveAsync"/> does.</param>
    /// <param name="cancellation">Cancels the export and deletes what it wrote.</param>
    /// <returns>A task that completes once the file is whole.</returns>
    public static async Task WriteAsync(
        BundlePlan plan, bool withEnv, string file,
        Func<IReadOnlyList<string>, string, CancellationToken, Task> saveImages,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(saveImages);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (plan.Missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"the engine holds no {string.Join(", ", plan.Missing)}; build or pull it first");
        }

        var env = withEnv && plan.EnvFile is not null;
        var leftOut = env || plan.EnvFile is null
            ? plan.Manifest.LeftOut
            : [.. plan.Manifest.LeftOut, "the project's .env, which was not ticked"];
        var manifest = plan.Manifest with { Env = env, LeftOut = leftOut };

        var images = Path.Combine(Path.GetTempPath(), $"freeharbor-bundle-{Guid.NewGuid():N}.tar");
        var partial = file + ".partial";
        try
        {
            await saveImages(
                [.. manifest.Services.Select(service => service.Image).Distinct(StringComparer.Ordinal)],
                images, cancellation).ConfigureAwait(false);

            var zip = await ZipFile.OpenAsync(partial, ZipArchiveMode.Create, cancellation).ConfigureAwait(false);
            await using (zip.ConfigureAwait(false))
            {
                Text(zip, ManifestEntry, JsonSerializer.Serialize(manifest, Json));
                Text(zip, ComposeEntry, plan.Compose);
                if (env)
                {
                    await zip.CreateEntryFromFileAsync(plan.EnvFile!, EnvEntry, CompressionLevel.Optimal, cancellation)
                        .ConfigureAwait(false);
                }

                // Stored, not deflated: the layers in it are compressed already.
                await zip.CreateEntryFromFileAsync(images, ImagesEntry, CompressionLevel.NoCompression, cancellation)
                    .ConfigureAwait(false);
            }

            File.Move(partial, file, overwrite: true);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
        finally
        {
            TryDelete(images);
        }
    }

    /// <summary>Read a bundle's manifest without unpacking it.</summary>
    /// <param name="file">The <c>.zip</c>.</param>
    /// <returns>The manifest.</returns>
    /// <exception cref="InvalidDataException">The file is not a bundle this reads.</exception>
    public static BundleManifest ReadManifest(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        return ReadManifest(zip);
    }

    /// <summary>Unpack a bundle into a folder and load its images.</summary>
    /// <param name="file">The <c>.zip</c>.</param>
    /// <param name="folder">Where the compose file goes; created if it is not there.</param>
    /// <param name="loadImages">Loads an archive file, as <see cref="ImageArchive.LoadAsync"/> does.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The manifest and what the load restored.</returns>
    public static async Task<(BundleManifest Manifest, ImagesLoaded Loaded)> ImportAsync(
        string file, string folder, Func<string, CancellationToken, Task<ImagesLoaded>> loadImages,
        CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(loadImages);

        Directory.CreateDirectory(folder);
        var images = Path.Combine(Path.GetTempPath(), $"freeharbor-bundle-{Guid.NewGuid():N}.tar");
        BundleManifest manifest;
        try
        {
            var zip = await ZipFile.OpenAsync(file, ZipArchiveMode.Read, cancellation).ConfigureAwait(false);
            await using (zip.ConfigureAwait(false))
            {
                manifest = ReadManifest(zip);
                await Entry(zip, ComposeEntry)
                    .ExtractToFileAsync(Path.Combine(folder, ComposeEntry), overwrite: true, cancellation)
                    .ConfigureAwait(false);
                await Entry(zip, ManifestEntry)
                    .ExtractToFileAsync(Path.Combine(folder, ManifestEntry), overwrite: true, cancellation)
                    .ConfigureAwait(false);
                if (manifest.Env && zip.GetEntry(EnvEntry) is { } env)
                {
                    await env.ExtractToFileAsync(Path.Combine(folder, EnvEntry), overwrite: true, cancellation)
                        .ConfigureAwait(false);
                }

                // Gigabytes on a real project, so the one place Cancel has to reach during an import.
                await Entry(zip, ImagesEntry).ExtractToFileAsync(images, overwrite: true, cancellation)
                    .ConfigureAwait(false);
            }

            var loaded = await loadImages(images, cancellation).ConfigureAwait(false);
            return (manifest, loaded);
        }
        finally
        {
            TryDelete(images);
        }
    }

    /// <summary>Whether the engine holds an image a compose file names, as the engine would resolve it.</summary>
    /// <param name="images">The engine's images.</param>
    /// <returns>
    /// A test that reads <c>nginx</c> as <c>nginx:latest</c>, drops a <c>docker.io/</c> or
    /// <c>docker.io/library/</c> prefix the engine's own list does not show, and matches a
    /// <c>repo@sha256:…</c> pin against the images' digests.
    /// </returns>
    public static Func<string, bool> Holder(IEnumerable<ImageSummary> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        var known = images.SelectMany(image => (image.RepoTags ?? []).Concat(image.RepoDigests ?? []))
            .Select(Canonical).ToHashSet(StringComparer.Ordinal);
        return reference => known.Contains(Canonical(reference));
    }

    private static string Canonical(string reference)
    {
        var name = reference;
        foreach (var prefix in (string[])["docker.io/library/", "docker.io/"])
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        var lastSlash = name.LastIndexOf('/');
        return name.Contains('@', StringComparison.Ordinal) || name.IndexOf(':', lastSlash + 1) > 0
            ? name
            : name + ":latest";
    }

    /// <summary>What starts an unpacked bundle: <c>compose -f compose.yaml up -d</c> in its folder.</summary>
    /// <param name="folder">Where it was unpacked.</param>
    /// <returns>The arguments for this install's compose.</returns>
    public static string[] StartArguments(string folder) =>
        ["compose", "-f", Path.Combine(folder, ComposeEntry), "up", "-d"];

    private static IEnumerable<string> LeftOut(string name, JsonObject service)
    {
        if (service["volumes"] is JsonArray volumes)
        {
            foreach (var volume in volumes.OfType<JsonObject>())
            {
                if (Str(volume["type"]) is "bind" && Str(volume["source"]) is { } source)
                {
                    yield return $"{name}'s folder {source}, mounted at {Str(volume["target"])}";
                }
            }
        }

        if (service["env_file"] is JsonArray envFiles)
        {
            foreach (var entry in envFiles)
            {
                var path = entry is JsonObject named ? Str(named["path"]) : Str(entry);
                if (path is not null)
                {
                    yield return $"{name}'s env_file {path}";
                }
            }
        }
    }

    private static string? Str(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool True(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    /// <summary>Compose's JSON document out of its output, where stderr may have followed it.</summary>
    private static JsonObject Document(string output)
    {
        var start = output?.IndexOf('{', StringComparison.Ordinal) ?? -1;
        if (start < 0)
        {
            throw new FormatException("compose config did not answer with a JSON document");
        }

        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(output![start..]));
            return JsonNode.Parse(ref reader) as JsonObject
                ?? throw new FormatException("compose config did not answer with a JSON object");
        }
        catch (JsonException exception)
        {
            throw new FormatException($"compose config did not answer with JSON: {exception.Message}", exception);
        }
    }

    private static BundleManifest ReadManifest(ZipArchive zip)
    {
        using var stream = Entry(zip, ManifestEntry).Open();
        BundleManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<BundleManifest>(stream, Json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"its {ManifestEntry} is not one FreeHarbor wrote: {exception.Message}", exception);
        }

        if (manifest is null || manifest.Format != Format)
        {
            throw new InvalidDataException(
                $"its {ManifestEntry} is format {manifest?.Format.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, and this copy reads format {Format}");
        }

        return manifest;
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string name) =>
        zip.GetEntry(name) ?? throw new InvalidDataException($"it holds no {name}, so it is not a project bundle");

    private static void Text(ZipArchive zip, string name, string text)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Still held; the temp folder's own cleanup takes it.
        }
    }
}
