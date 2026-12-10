using FreeHarbor.Core.Api;

namespace FreeHarbor.Tray.Ui;

/// <summary>What the Images page says and asks around a save or a load (DD368).</summary>
/// <remarks>The page draws these; they are plain functions so they are tested without a window.</remarks>
public static class ImageTransfer
{
    /// <summary>The save dialog's file types: plain first, since every docker reads it.</summary>
    public const string FileTypes =
        "Image archive (*.tar)|*.tar|Compressed image archive (*.tar.gz)|*.tar.gz|All files (*.*)|*.*";

    /// <summary>The load dialog's file types.</summary>
    public const string LoadTypes =
        "Image archives (*.tar;*.tar.gz;*.tgz)|*.tar;*.tar.gz;*.tgz|All files (*.*)|*.*";

    /// <summary>What a save asks the engine for, a row each.</summary>
    /// <param name="rows">The rows chosen.</param>
    /// <returns>The tag, or the id of an untagged image, which the archive then holds by id.</returns>
    public static IReadOnlyList<string> Names(IEnumerable<ImageRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows.Select(row => row.IsDangling ? row.Id : $"{row.Repository}:{row.Tag}").Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The file name the save dialog opens on.</summary>
    /// <param name="rows">The rows chosen.</param>
    /// <returns><c>nginx-alpine.tar</c> for one tagged image, <c>images.tar</c> otherwise.</returns>
    public static string SuggestedFile(IReadOnlyList<ImageRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows is not [{ IsDangling: false } only])
        {
            return "images.tar";
        }

        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var name = new string([.. $"{only.Repository}-{only.Tag}"
            .Select(c => c is '/' or ':' || invalid.Contains(c) ? '-' : c)]);
        return name + ".tar";
    }

    /// <summary>The line beside the progress bar.</summary>
    /// <param name="verb">Saving or Loading.</param>
    /// <param name="done">Bytes so far.</param>
    /// <param name="expected">Bytes in all, where known.</param>
    /// <returns>One line.</returns>
    public static string Progress(string verb, long done, long expected) =>
        expected > 0
            ? $"{verb} {Bytes.Human(done)} of about {Bytes.Human(Math.Max(done, expected))}…"
            : $"{verb} {Bytes.Human(done)}…";

    /// <summary>What a finished save says.</summary>
    /// <param name="names">What was saved.</param>
    /// <param name="file">Where.</param>
    /// <param name="bytes">The file's size.</param>
    /// <returns>One sentence.</returns>
    public static string Saved(IReadOnlyList<string> names, string file, long bytes)
    {
        ArgumentNullException.ThrowIfNull(names);
        var what = names.Count == 1 ? names[0] : $"{names.Count} images";
        return $"Saved {what} to {file}, {Bytes.Human(bytes)}.";
    }

    /// <summary>What a finished load says: each tag restored, and each that replaced another image's.</summary>
    /// <param name="loaded">The daemon's answer.</param>
    /// <returns>One or two sentences.</returns>
    public static string Loaded(ImagesLoaded loaded)
    {
        ArgumentNullException.ThrowIfNull(loaded);
        var restored = loaded.Tags.Concat(loaded.Ids.Select(id => id[..Math.Min(id.Length, 19)])).ToList();
        if (restored.Count == 0)
        {
            return "The engine read the archive and named no image in it.";
        }

        var said = $"Loaded {Join(restored)}.";
        if (loaded.Replaced.Count > 0)
        {
            said += $" {Join(loaded.Replaced)} named another image before, which is now untagged.";
        }

        return said;
    }

    /// <summary>What a cancelled save says.</summary>
    public const string SaveCancelled = "Save cancelled; the partial file was deleted.";

    /// <summary>What a cancelled load says.</summary>
    public const string LoadCancelled = "Load cancelled.";

    private static string Join(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => string.Join(", ", items.Take(items.Count - 1)) + $" and {items[^1]}",
    };
}
