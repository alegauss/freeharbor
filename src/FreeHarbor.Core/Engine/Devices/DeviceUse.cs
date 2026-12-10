using FreeHarbor.Core.Agent;

namespace FreeHarbor.Core.Engine.Devices;

/// <summary>What a device test printed, and whether it passed (DD372).</summary>
/// <param name="Passed">Whether the throwaway container ran and exited 0.</param>
/// <param name="Output">What it printed, or why it never ran.</param>
public sealed record DeviceTestResult(bool Passed, string Output);

/// <summary>Runs a throwaway container that asks for one device (DD372).</summary>
/// <remarks>
/// A seam because the capture draws the Engine page against a fixture and its Test button must not be
/// one click from starting a container on whatever engine the desk taking the picture runs.
/// </remarks>
public interface IDeviceTest
{
    /// <summary>Ask for the device in a container that removes itself, and report what it printed.</summary>
    /// <param name="device">The device, as the distribution reported it.</param>
    /// <param name="cancellation">Cancellation.</param>
    /// <returns>The outcome.</returns>
    Task<DeviceTestResult> TestAsync(ExposedDevice device, CancellationToken cancellation = default);
}

/// <summary>The fixture's test, which refuses.</summary>
public sealed class NoDeviceTest : IDeviceTest
{
    /// <inheritdoc/>
    public Task<DeviceTestResult> TestAsync(ExposedDevice device, CancellationToken cancellation = default) =>
        Task.FromResult(new DeviceTestResult(
            false, "this window is drawing a fixture, so there is no engine to test against"));
}

/// <summary>The test through the bundled <c>docker</c> CLI, which pulls the image where it is missing.</summary>
/// <param name="cli">The CLI.</param>
public sealed class CliDeviceTest(IComposeCli cli) : IDeviceTest
{
    /// <inheritdoc/>
    public Task<DeviceTestResult> TestAsync(ExposedDevice device, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        return Task.Run(
            () =>
            {
                var ran = cli.Run(Path.GetTempPath(), DeviceUse.TestArguments(device));
                var said = ran.Failure ?? ran.Output;
                return new DeviceTestResult(ran.Succeeded, said.Trim());
            },
            cancellation);
    }
}

/// <summary>
/// How a container asks for a device, spelled for the two places people write it, and the test that
/// proves it does (DD372).
/// </summary>
/// <remarks>
/// <para><b>The NVIDIA card is asked for the way its users already ask.</b> <c>--gpus all</c> and
/// Compose's <c>gpus: all</c> go through Moby's <c>nvidia</c> driver, which the built-in provider makes
/// Moby register (see <see cref="NvidiaDeviceProvider.HookStub"/>), so an Ollama compose file written
/// for Docker Desktop works unchanged. Every other device is asked for by its CDI name, which
/// <c>docker run --device</c> and Compose's <c>devices:</c> both take: measured with Compose 5.7.1,
/// whose <c>up</c> handed <c>example.com/dxg=all</c> under <c>devices:</c> to the engine's CDI.</para>
///
/// <para><b>The test runs what the snippet says.</b> The NVIDIA one runs <c>nvidia-smi</c> through
/// <c>--gpus all</c> in a glibc image, because the tool WSL mounts is built against glibc; every other
/// device lists <c>/dev</c> in Alpine, which is where a node the spec added appears.</para>
/// </remarks>
public static class DeviceUse
{
    /// <summary>The image the NVIDIA test runs <c>nvidia-smi</c> in.</summary>
    public const string GlibcImage = "ubuntu:24.04";

    /// <summary>The image every other test lists <c>/dev</c> in.</summary>
    public const string ShellImage = "alpine:3.22";

    /// <summary>The image a snippet names, for the reader to replace.</summary>
    public const string YourImage = "<image>";

    /// <summary>Whether this is the built-in NVIDIA card, which Moby's <c>--gpus</c> reaches.</summary>
    /// <param name="device">The device.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsNvidia(ExposedDevice device) =>
        device is { Source: "built-in", Kind: "nvidia.com/gpu" };

    /// <summary>The CDI name a container asks for: the kind and the device's first name.</summary>
    /// <param name="device">The device.</param>
    /// <returns>Such as <c>microsoft.com/dxg=all</c>.</returns>
    public static string Request(ExposedDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var name = device.Device.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return name.Length == 0 ? device.Kind : $"{device.Kind}={name[0]}";
    }

    /// <summary>The <c>docker run</c> line.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The line, with <see cref="YourImage"/> where the image goes.</returns>
    public static string DockerRun(ExposedDevice device) => IsNvidia(device)
        ? $"docker run --gpus all {YourImage}"
        : $"docker run --device {Request(device)} {YourImage}";

    /// <summary>The lines to put under a service in a compose file.</summary>
    /// <param name="device">The device.</param>
    /// <returns>YAML indented for a service's body.</returns>
    public static string Compose(ExposedDevice device) => IsNvidia(device)
        ? "    gpus: all\n"
        : $"    devices:\n      - \"{Request(device)}\"\n";

    /// <summary>The arguments to <c>docker</c> that test the device.</summary>
    /// <param name="device">The device.</param>
    /// <returns>The arguments, already split.</returns>
    public static string[] TestArguments(ExposedDevice device) => IsNvidia(device)
        ? ["run", "--rm", "--gpus", "all", GlibcImage, "nvidia-smi"]
        : ["run", "--rm", "--device", Request(device), ShellImage, "ls", "-l", "/dev"];

    /// <summary>The devices a container holds, named as it asked for them (DD372).</summary>
    /// <param name="requests">Its device requests, from inspect.</param>
    /// <returns>Such as <c>nvidia.com/gpu=all</c> or <c>GPU: all</c>; empty where it asked for none.</returns>
    public static IReadOnlyList<string> Held(IEnumerable<Api.DeviceRequest>? requests)
    {
        var held = new List<string>();
        foreach (var request in requests ?? [])
        {
            var ids = request.DeviceIds ?? [];
            if (string.Equals(request.Driver, "cdi", StringComparison.OrdinalIgnoreCase))
            {
                held.AddRange(ids);
            }
            else if ((request.Capabilities ?? []).Any(set => set.Contains("gpu", StringComparer.OrdinalIgnoreCase)))
            {
                var which = request.Count < 0
                    ? "all"
                    : request.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                held.Add($"GPU: {(ids.Count > 0 ? string.Join(',', ids) : which)}");
            }
            else
            {
                held.AddRange(ids);
            }
        }

        return [.. held.Where(name => name.Length > 0).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>What the page says above a test's output.</summary>
    /// <param name="device">The device tested.</param>
    /// <param name="result">What came back.</param>
    /// <returns>One line.</returns>
    public static string Verdict(ExposedDevice device, DeviceTestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Passed
            ? $"{Request(device)} reached a container"
            : $"{Request(device)} did not reach a container";
    }
}
