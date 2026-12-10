using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeHarbor.Core.Engine.Devices;

/// <summary>One CDI spec from the user's folder, as the Windows side read it (DD370).</summary>
/// <param name="File">Its file name.</param>
/// <param name="Text">What it says, which a start writes into the distribution as it is.</param>
/// <param name="Kind">The CDI kind it declares, such as <c>vendor.com/class</c>, where it could be read.</param>
/// <param name="Devices">The device names it declares.</param>
/// <param name="HostPaths">Each device node and mount source it names, which must exist in the distribution.</param>
/// <param name="Refusal">Why it is not used, or null where it goes to the engine.</param>
public sealed record UserSpec(
    string File, string Text, string? Kind, IReadOnlyList<string> Devices,
    IReadOnlyList<string> HostPaths, string? Refusal);

/// <summary>One device the engine resolves, read back from the distribution at a check (DD370).</summary>
/// <param name="Source"><c>built-in</c> for a provider's, or the spec's file name.</param>
/// <param name="Kind">The CDI kind.</param>
/// <param name="Device">The device names, comma-separated, or empty for a spec refused before it named any.</param>
/// <param name="Exposed">Whether a container can ask for it.</param>
/// <param name="Reason">Why not, where it is not.</param>
public sealed record ExposedDevice(string Source, string Kind, string Device, bool Exposed, string Reason)
{
    /// <summary>The line every device source writes to <see cref="UserDeviceSpecs.StatusFile"/>.</summary>
    /// <remarks><c>source|kind|devices|exposed-or-invalid|reason</c>; a field never holds a <c>|</c>.</remarks>
    public static ExposedDevice? Of(string line)
    {
        var parts = (line ?? "").Split('|');
        return parts.Length < 4 || parts[0].Length == 0
            ? null
            : new ExposedDevice(parts[0], parts[1], parts[2], parts[3] == "exposed",
                parts.Length > 4 ? string.Join('|', parts[4..]) : "");
    }

    /// <summary>How <c>read health</c> and the Engine page say it.</summary>
    public string Said
    {
        get
        {
            var what = Device.Length > 0 ? $"{Kind}={Device}" : Kind;
            if (what.Length == 0)
            {
                what = "a spec";
            }

            var first = Device.Length > 0 ? $"{Kind}={Device.Split(',')[0]}" : Kind;
            return Exposed
                ? $"{what} from {Source}: exposed (--device {first})"
                : $"{what} from {Source}: invalid, {Reason}";
        }
    }
}

/// <summary>
/// CDI specs somebody else wrote, put where FreeHarbor hands them to the engine (DD370).
/// </summary>
/// <remarks>
/// <para><b>The folder.</b> <see cref="EnginePaths.DeviceSpecs"/>, on the Windows side, takes
/// <c>.json</c>, <c>.yaml</c> and <c>.yml</c> specs. Each engine start reads them, and the valid
/// ones are copied to <c>/etc/cdi</c> as <c>freeharbor-user-&lt;file&gt;</c>, a name every start
/// clears first, so a spec deleted from the folder stops being offered at the next start.</para>
///
/// <para><b>Checked in two halves.</b> Windows reads the file: it parses, its <c>cdiVersion</c> is
/// one Moby's CDI library reads, its kind is <c>vendor/class</c>, and the kind is not one a built-in
/// provider writes, so two sources cannot disagree about one device. A YAML spec is read by its
/// lines, since nothing here parses YAML; Moby reads the whole of it. The distribution checks what
/// only it can see: that every device node and mount source the spec names is there. A spec that
/// fails either half is skipped and named with its reason, and the engine starts all the same.</para>
///
/// <para><b>Trust.</b> A hook in a spec runs inside the distribution as root. That is the trust of
/// the user placing a binary on the engine, and nothing here downloads a spec.</para>
///
/// <para><b>The device model.</b> Every source, built-in or file, writes one line per spec to
/// <see cref="StatusFile"/>, which the distribution state reads back for <c>read health</c>.</para>
/// </remarks>
public static partial class UserDeviceSpecs
{
    /// <summary>Where user specs go in the distribution.</summary>
    public const string Directory = "/etc/cdi";

    /// <summary>What each copied spec is named with, so a start removes only its own copies.</summary>
    public const string Prefix = "freeharbor-user-";

    /// <summary>The device model: one line per spec, written at every start.</summary>
    public const string StatusFile = DeviceProviders.StatusFile;

    /// <summary>The CDI spec versions read here, as Moby 29's CDI library lists them.</summary>
    public static readonly IReadOnlyList<string> Versions =
        ["0.3.0", "0.4.0", "0.5.0", "0.6.0", "0.7.0", "0.8.0", "1.0.0", "1.1.0"];

    private static readonly string[] Extensions = [".json", ".yaml", ".yml"];

    /// <summary>Read every spec in the folder.</summary>
    /// <param name="folder">The user's folder; none there is no specs.</param>
    /// <param name="builtInKinds">The kinds a built-in provider writes.</param>
    /// <returns>Each spec, valid or with its refusal, by file name.</returns>
    public static IReadOnlyList<UserSpec> Read(string folder, IReadOnlyCollection<string> builtInKinds)
    {
        ArgumentNullException.ThrowIfNull(builtInKinds);
        if (!System.IO.Directory.Exists(folder))
        {
            return [];
        }

        string[] files;
        try
        {
            files = System.IO.Directory.GetFiles(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be listed is no specs; the engine starts all the same.
            return [];
        }

        return
        [
            .. files
                .Where(file => Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(file =>
                {
                    try
                    {
                        return Check(Path.GetFileName(file), File.ReadAllText(file), builtInKinds);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        return new UserSpec(Path.GetFileName(file), "", null, [], [], $"it could not be read: {exception.Message}");
                    }
                }),
        ];
    }

    /// <summary>Check one spec's text.</summary>
    /// <param name="name">Its file name.</param>
    /// <param name="text">What it says.</param>
    /// <param name="builtInKinds">The kinds a built-in provider writes.</param>
    /// <returns>The spec, with a refusal where it is not used.</returns>
    public static UserSpec Check(string name, string text, IReadOnlyCollection<string> builtInKinds)
    {
        ArgumentNullException.ThrowIfNull(builtInKinds);
        var json = Path.GetExtension(name).Equals(".json", StringComparison.OrdinalIgnoreCase);
        text ??= "";
        var (version, kind, devices, paths, broken) = json ? FromJson(text) : FromYaml(text);

        var refusal = (text ?? "").Length > MaxBytes
            ? $"it is larger than {MaxBytes / 1024} KiB, more than a start passes to the distribution"
            : broken ?? Refusal(version, kind, devices, paths, builtInKinds);
        return new UserSpec(name, text ?? "", kind, devices, paths, refusal);
    }

    private static string? Refusal(
        string? version, string? kind, List<string> devices, List<string> paths, IReadOnlyCollection<string> builtInKinds)
    {
        if (version is null)
        {
            return "it names no cdiVersion";
        }

        if (!Versions.Contains(version, StringComparer.Ordinal))
        {
            return $"cdiVersion {version} is not one the engine reads ({Versions[0]} to {Versions[^1]})";
        }

        if (kind is null || !KindShape().IsMatch(kind))
        {
            return $"its kind {kind ?? "(none)"} is not vendor.com/class";
        }

        if (builtInKinds.Contains(kind, StringComparer.Ordinal))
        {
            return $"{kind} is written by FreeHarbor's own provider, and two sources cannot describe one device";
        }

        if (devices.Count == 0)
        {
            return "it declares no device";
        }

        return paths.FirstOrDefault(path => path.Contains('|', StringComparison.Ordinal)) is { } odd
            ? $"the path {odd} holds a |, which the device list cannot carry"
            : null;
    }

    /// <summary>The shell a start runs for these specs, after the built-in providers.</summary>
    /// <param name="specs">What <see cref="Read"/> said.</param>
    /// <returns>A fragment for <see cref="DeviceProviders.ShellPrefix"/>.</returns>
    /// <remarks>
    /// The spec travels inside the script, base64 for BusyBox's <c>base64 -d</c>, and not as a
    /// <c>/mnt/c</c> path: the Store copy's <c>%LOCALAPPDATA%</c> is virtualised, so the folder it
    /// reads is not the folder WSL would find at that path.
    /// </remarks>
    public static string Script(IReadOnlyList<UserSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(specs);

        var script = new StringBuilder(
            $"mkdir -p {Directory} {StatusFile[..StatusFile.LastIndexOf('/')]}; rm -f {Directory}/{Prefix}*; ");
        var passed = 0;
        foreach (var spec in specs)
        {
            var line = $"{Field(spec.File)}|{Field(spec.Kind ?? "")}|{Field(string.Join(',', spec.Devices))}|";
            if (spec.Refusal is not null)
            {
                script.Append($"echo {Quote(line + "invalid|" + Field(spec.Refusal))} >>{StatusFile}; ");
                continue;
            }

            // The first path that is not there, if any; its value is printed and never run.
            script.Append("m=; ");
            foreach (var path in spec.HostPaths)
            {
                script.Append($"[ -z \"$m\" ] && [ ! -e {Quote(path)} ] && m={Quote(path)}; ");
            }

            var content = Convert.ToBase64String(Encoding.UTF8.GetBytes(spec.Text));
            passed += content.Length;
            if (passed > MaxPassed)
            {
                script.Append($"echo {Quote(line + "invalid|the specs before it fill what one start passes; merge or remove some")} >>{StatusFile}; ");
                continue;
            }

            script.Append($"if [ -z \"$m\" ]; then echo {content} | base64 -d >{Quote($"{Directory}/{Prefix}{Field(spec.File)}")} ")
                .Append($"&& echo {Quote(line + "exposed|")} >>{StatusFile} ")
                .Append($"|| echo {Quote(line + "invalid|it could not be written into the distribution")} >>{StatusFile}; ")
                .Append($"else echo {Quote(line + "invalid|")}\"$m is not in the distribution\" >>{StatusFile}; fi; ");
        }

        return script.ToString();
    }

    /// <summary>A value as one single-quoted shell word, whatever it holds.</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    /// <summary>The largest spec a start passes, so the launch command stays far under Windows' limit.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>The most base64 all specs together may add to the launch command, against Windows' 32,767.</summary>
    public const int MaxPassed = 22_000;

    private static string Field(string text) =>
        text.Replace('|', '/').Replace('\n', ' ').Replace('\r', ' ');

    private static (string? Version, string? Kind, List<string> Devices, List<string> Paths, string? Broken) FromJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                return (null, null, [], [], "it is not a JSON object");
            }

            var devices = new List<string>();
            var paths = new List<string>();
            if (root.TryGetProperty("devices", out var list) && list.ValueKind is JsonValueKind.Array)
            {
                foreach (var device in list.EnumerateArray())
                {
                    if (String(device, "name") is { } name)
                    {
                        devices.Add(name);
                    }

                    if (device.TryGetProperty("containerEdits", out var edits))
                    {
                        Paths(edits, paths);
                    }
                }
            }

            if (root.TryGetProperty("containerEdits", out var shared))
            {
                Paths(shared, paths);
            }

            return (String(root, "cdiVersion"), String(root, "kind"), devices, [.. paths.Distinct(StringComparer.Ordinal)], null);
        }
        catch (JsonException exception)
        {
            return (null, null, [], [], $"it is not valid JSON: {exception.Message}");
        }
    }

    private static void Paths(JsonElement edits, List<string> paths)
    {
        if (edits.ValueKind is not JsonValueKind.Object)
        {
            return;
        }

        if (edits.TryGetProperty("deviceNodes", out var nodes) && nodes.ValueKind is JsonValueKind.Array)
        {
            paths.AddRange(nodes.EnumerateArray()
                .Select(node => String(node, "hostPath") ?? String(node, "path"))
                .OfType<string>());
        }

        if (edits.TryGetProperty("mounts", out var mounts) && mounts.ValueKind is JsonValueKind.Array)
        {
            paths.AddRange(mounts.EnumerateArray().Select(mount => String(mount, "hostPath")).OfType<string>());
        }
    }

    private static string? String(JsonElement element, string name) =>
        element.ValueKind is JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A YAML spec, read by its lines: the top-level keys, each device's name, each path.</summary>
    private static (string? Version, string? Kind, List<string> Devices, List<string> Paths, string? Broken) FromYaml(string text)
    {
        string? version = null, kind = null;
        var devices = new List<string>();
        var paths = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (TopLevel().Match(line) is { Success: true } top)
            {
                var value = Unquoted(top.Groups[2].Value);
                if (top.Groups[1].Value == "cdiVersion")
                {
                    version = value;
                }
                else if (top.Groups[1].Value == "kind")
                {
                    kind = value;
                }
            }
            else if (DeviceName().Match(line) is { Success: true } device)
            {
                devices.Add(Unquoted(device.Groups[1].Value));
            }
            else if (PathLine().Match(line) is { Success: true } path)
            {
                paths.Add(Unquoted(path.Groups[2].Value));
            }
        }

        return (version, kind, devices, [.. paths.Distinct(StringComparer.Ordinal)], null);
    }

    private static string Unquoted(string value) => value.Trim().Trim('"', '\'');

    [GeneratedRegex(@"^(cdiVersion|kind):\s*(\S.*?)\s*$")]
    private static partial Regex TopLevel();

    [GeneratedRegex(@"^\s*-\s+name:\s*(\S.*?)\s*$")]
    private static partial Regex DeviceName();

    [GeneratedRegex(@"^\s*-?\s*(hostPath|path):\s*(/\S*)\s*$")]
    private static partial Regex PathLine();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.\-]*\.[A-Za-z]+/[A-Za-z0-9][A-Za-z0-9_.\-]*$")]
    private static partial Regex KindShape();
}
