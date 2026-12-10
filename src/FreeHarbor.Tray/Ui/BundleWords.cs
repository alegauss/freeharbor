using FreeHarbor.Core.Api;
using FreeHarbor.Core.Bundles;

namespace FreeHarbor.Tray.Ui;

/// <summary>What the Containers page says around exporting and importing a project (DD369).</summary>
/// <remarks>Plain functions, so the sentences are tested without a window.</remarks>
public static class BundleWords
{
    /// <summary>How many not-carried lines the question lists before it counts the rest.</summary>
    internal const int LeftOutShown = 8;

    /// <summary>The save dialog's file types.</summary>
    public const string FileTypes = "Project bundle (*.zip)|*.zip|All files (*.*)|*.*";

    /// <summary>What is asked about <c>.env</c> before it goes in.</summary>
    public const string EnvQuestion =
        "Include the project's .env file?\n\nIt often holds passwords and API keys, and anyone with the "
        + "bundle can read them. Without it, the other machine needs those values set before Start.";

    /// <summary>What the export asks before it writes: what goes, and what does not.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The question.</returns>
    public static string ExportQuestion(BundlePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var services = string.Join("\n", plan.Manifest.Services.Select(service => service.Built
            ? $"  {service.Name}, built here, as {service.Image}"
            : $"  {service.Name}, {service.Image}"));
        var left = plan.Manifest.LeftOut;
        var notCarried = left.Count == 0
            ? ""
            : "\n\nNot carried:\n" + string.Join("\n", left.Take(LeftOutShown).Select(line => "  " + line))
              + (left.Count > LeftOutShown ? $"\n  and {left.Count - LeftOutShown} more, listed in the bundle's manifest" : "");
        return $"Export {plan.Manifest.Project} as one file?\n\n{services}{notCarried}\n\n"
            + "The images go in as they are, so the other machine needs no source code and no network to start it.";
    }

    /// <summary>Why an export cannot run: images the engine does not hold.</summary>
    /// <param name="missing">The images.</param>
    /// <returns>One sentence.</returns>
    public static string Missing(IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        return $"The engine holds no {string.Join(", ", missing)}. Build or pull "
            + (missing.Count == 1 ? "it" : "them") + " first, then export.";
    }

    /// <summary>What a finished export says.</summary>
    /// <param name="project">The project.</param>
    /// <param name="file">Where it went.</param>
    /// <param name="bytes">Its size.</param>
    /// <returns>One sentence.</returns>
    public static string Exported(string project, string file, long bytes) =>
        $"Exported {project} to {file}, {Bytes.Human(bytes)}.";

    /// <summary>What an import asks once the images are in: start it?</summary>
    /// <param name="manifest">The bundle's manifest.</param>
    /// <param name="loaded">What the load restored.</param>
    /// <param name="folder">Where the compose file went.</param>
    /// <returns>The question.</returns>
    public static string Imported(BundleManifest manifest, ImagesLoaded loaded, string folder)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(loaded);
        var replaced = loaded.Replaced.Count == 0
            ? ""
            : $"\n\n{string.Join(", ", loaded.Replaced)} named another image here before, which is now untagged.";
        var env = manifest.Env
            ? ""
            : "\n\nThe bundle has no .env: set any value the project needs before it starts.";
        return $"{manifest.Project}'s images are in the engine and its compose.yaml is in {folder}.{replaced}{env}\n\n"
            + "Start it now? This runs docker compose up -d in that folder.";
    }

    /// <summary>What a started import says, from compose's own exit.</summary>
    /// <param name="project">The project.</param>
    /// <param name="succeeded">Whether compose reported success.</param>
    /// <param name="output">What compose wrote.</param>
    /// <returns>One line.</returns>
    public static string Started(string project, bool succeeded, string output)
    {
        if (succeeded)
        {
            return $"Started {project}.";
        }

        var last = (output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault() ?? "compose said nothing";
        return $"{project} did not start: {last}";
    }
}
