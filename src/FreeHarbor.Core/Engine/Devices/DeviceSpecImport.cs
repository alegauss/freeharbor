namespace FreeHarbor.Core.Engine.Devices;

/// <summary>What importing one spec file would do, decided before anything is copied (DD372).</summary>
/// <param name="Spec">The spec as DD370's Windows-side check read it.</param>
/// <param name="Target">Where it would be copied, in the user's specs folder.</param>
/// <param name="Replaces">Whether a spec of that name is already there.</param>
/// <param name="Refusal">Why it is not copied, or null where it is.</param>
public sealed record DeviceSpecImport(UserSpec Spec, string Target, bool Replaces, string? Refusal)
{
    /// <summary>
    /// Decide whether a spec file can go into the specs folder, by the same check every engine start
    /// runs on it.
    /// </summary>
    /// <param name="file">The file picked.</param>
    /// <param name="folder">The user's specs folder (<see cref="EnginePaths.DeviceSpecs"/>).</param>
    /// <param name="builtInKinds">The kinds a built-in provider writes.</param>
    /// <returns>The plan.</returns>
    /// <remarks>
    /// <para><b>Only Windows' half of the check can run here.</b> Whether every device node and mount
    /// source the spec names exists is only known inside the distribution at a start, so a spec that
    /// passes here can still be skipped there; the Devices card then says why, as DD370 writes it.</para>
    ///
    /// <para>A file is refused before it is read when its extension is one the start ignores or it is
    /// larger than <see cref="UserDeviceSpecs.MaxBytes"/>, because a spec copied where the start never
    /// looks, or one it will refuse for size, is a spec the person believes is offered and is not.</para>
    /// </remarks>
    public static DeviceSpecImport Plan(string file, string folder, IReadOnlyCollection<string> builtInKinds)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentNullException.ThrowIfNull(builtInKinds);

        var name = Path.GetFileName(file);
        var target = string.IsNullOrEmpty(folder) ? "" : Path.Combine(folder, name);
        var replaces = target.Length > 0 && File.Exists(target);
        UserSpec Bare(string why) => new(name, "", null, [], [], why);

        if (target.Length == 0)
        {
            return new(Bare("no specs folder"), "", false, "this window is drawing a fixture, so there is no specs folder to copy into");
        }

        var extension = Path.GetExtension(name);
        if (!(extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
              || extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
              || extension.Equals(".yml", StringComparison.OrdinalIgnoreCase)))
        {
            return new(Bare("not a spec"), target, replaces, "a CDI spec is a .json, .yaml or .yml file");
        }

        string text;
        try
        {
            if (new FileInfo(file).Length > UserDeviceSpecs.MaxBytes)
            {
                return new(Bare("too large"), target, replaces,
                    $"it is larger than {UserDeviceSpecs.MaxBytes / 1024} KB, which no CDI spec needs");
            }

            text = File.ReadAllText(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new(Bare("unreadable"), target, replaces, $"it could not be read: {exception.Message}");
        }

        var spec = UserDeviceSpecs.Check(name, text, builtInKinds);
        return new(spec, target, replaces, spec.Refusal);
    }

    /// <summary>Copy the spec into the folder, creating the folder where it is missing.</summary>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The work.</returns>
    /// <exception cref="InvalidOperationException">The plan refused the file.</exception>
    public async Task CopyAsync(CancellationToken cancellation = default)
    {
        if (Refusal is not null)
        {
            throw new InvalidOperationException(Refusal);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        await File.WriteAllTextAsync(Target, Spec.Text, cancellation).ConfigureAwait(false);
    }

    /// <summary>What the page says once the spec is copied.</summary>
    public string Copied
    {
        get
        {
            var what = Spec.Kind is { Length: > 0 } kind ? kind : Spec.File;
            return $"{what} is in your specs folder and is offered from the next engine start, "
                + "once the engine finds every device node it names.";
        }
    }
}
