namespace FreeHarbor.Core.Engine.Devices;

/// <summary>
/// An NVIDIA GPU reached through WSL's paravirtualised <c>/dev/dxg</c>, offered as
/// <c>nvidia.com/gpu=all</c> (DD364).
/// </summary>
/// <remarks>
/// <para><b>What <c>nvidia-ctk cdi generate --mode=wsl</c> writes, without its hooks.</b> The NVIDIA
/// Container Toolkit is built against glibc and does not run on the Alpine distribution, and its WSL
/// spec calls the toolkit's own binary as a hook in every container. This spec needs none: the
/// device node, read-only mounts of the user-mode libraries WSL provides, and
/// <c>LD_LIBRARY_PATH</c> in place of the hook that would have run <c>ldconfig</c>.</para>
///
/// <para><b>Detected from what WSL mounted, not from Windows.</b> <c>libcuda.so.1</c> under
/// <c>/usr/lib/wsl/lib</c> is put there by WSL only where an NVIDIA driver is installed on Windows,
/// and the driver package folder (<c>nv*.inf_amd64_&lt;hash&gt;</c>) holding
/// <c>libcuda.so.1.1</c> is the one the loader in <c>/usr/lib/wsl/lib</c> reaches into. Measured on
/// 10 December 2026 with an RTX 4060, driver 610.74: <c>nvdd.inf_amd64_e6d362ec2adc41f1</c>. Every
/// folder that matches is mounted, so a machine still carrying an older package is not a guess about
/// which one is live.</para>
/// </remarks>
public sealed class NvidiaDeviceProvider : IDeviceProvider
{
    /// <summary>Where WSL mounts the GPU user-mode libraries.</summary>
    public const string WslLib = "/usr/lib/wsl/lib";

    /// <summary>Where WSL mounts the Windows driver store.</summary>
    public const string WslDrivers = "/usr/lib/wsl/drivers";

    /// <summary>
    /// The library path a container is given: WSL's libraries first, then the two folders CUDA
    /// images already list.
    /// </summary>
    /// <remarks>
    /// CDI replaces a variable the image set rather than appending to it, and <c>nvidia/cuda</c> and
    /// the images built on it (Ollama's among them) set <c>/usr/local/nvidia/lib:/usr/local/nvidia/lib64</c>.
    /// Keeping both means an image that put its own libraries there still finds them.
    /// </remarks>
    public const string LibraryPath = WslLib + ":/usr/local/nvidia/lib:/usr/local/nvidia/lib64";

    /// <summary>
    /// The executable whose presence on dockerd's <c>PATH</c> makes Moby register its
    /// <c>nvidia</c> device driver.
    /// </summary>
    /// <remarks>
    /// <para><b>Why a stand-in exists at all.</b> <c>docker run --gpus all</c> and compose's
    /// <c>driver: nvidia</c> are device requests that go through Moby's <c>nvidia</c> driver, and
    /// Moby 29 registers it only when <c>nvidia-cdi-hook</c> (or the legacy runtime hook) is on its
    /// <c>PATH</c> at startup; the check is presence and nothing else. With neither, the request
    /// falls to the AMD driver and fails with "AMD CDI spec not found", measured on 29.9.3 with this
    /// spec in place, while <c>--device nvidia.com/gpu=all</c> worked.</para>
    ///
    /// <para>Moby never runs it, and the spec this provider writes names no hook. A spec from
    /// elsewhere that did name it would be asking for work this project does not ship, so the
    /// stand-in fails loudly rather than letting a container start without that work done.</para>
    /// </remarks>
    public const string HookStub = "nvidia-cdi-hook";

    /// <inheritdoc/>
    public string Kind => "nvidia.com/gpu";

    /// <inheritdoc/>
    public string SpecFile => SpecFileName;

    /// <summary>The spec's file name, for the health reading that asks whether it was written.</summary>
    public const string SpecFileName = DeviceProviders.SpecPrefix + "nvidia.json";

    /// <inheritdoc/>
    /// <remarks>
    /// The mounts are collected first, as JSON fragments that each begin with a comma, because the
    /// driver folder's name is only known here. <c>printf</c> with the spec as its format and the
    /// fragments as its one argument keeps every double quote in single-quoted shell text, where
    /// nothing in a folder name can change what the shell does with it.
    /// </remarks>
    public string Script =>
        "m=; f=; "
        + $"for d in {WslDrivers}/nv*; do "
        + $"if [ -e \"$d/libcuda.so.1.1\" ]; then f=1; m=\"$m$(printf '{Mount("%s", "%s")}' \"$d\" \"$d\")\"; fi; "
        + "done; "
        + $"if [ -n \"$f\" ] && [ -c /dev/dxg ] && [ -e {WslLib}/libcuda.so.1 ]; then "
        + $"[ -e {WslLib}/nvidia-smi ] && m=\"$m\"'{Mount(WslLib + "/nvidia-smi", "/usr/bin/nvidia-smi")}'; "
        + $"printf '{Spec}\\n' \"$m\" > {DeviceProviders.SpecDirectory}/{SpecFile}; "
        + $"printf '{StubBody}' > {DeviceProviders.BinDirectory}/{HookStub}; "
        + $"chmod 755 {DeviceProviders.BinDirectory}/{HookStub}; "
        + $"echo 'built-in|{Kind}|all|exposed|' >>{DeviceProviders.StatusFile}; "
        + $"echo \"freeharbor: offering {Kind}=all through CDI\"; "
        + "else "
        + $"echo \"freeharbor: no NVIDIA GPU reaches this distribution, so {Kind} is not offered\"; "
        + "fi";

    /// <summary>The spec, with <c>%s</c> where the collected mounts go.</summary>
    internal string Spec =>
        "{\"cdiVersion\":\"0.5.0\",\"kind\":\"" + Kind + "\","
        + "\"devices\":[{\"name\":\"all\",\"containerEdits\":{\"deviceNodes\":[{\"path\":\"/dev/dxg\"}]}}],"
        + "\"containerEdits\":{\"env\":[\"LD_LIBRARY_PATH=" + LibraryPath + "\"],"
        + "\"mounts\":[" + Mount(WslLib, WslLib)[1..] + "%s]}}";

    /// <summary>What the stand-in says and does, as a <c>printf</c> format.</summary>
    internal static string StubBody =>
        "#!/bin/sh\\n"
        + "echo \"nvidia-cdi-hook: FreeHarbor ships no NVIDIA hook; this name only lets Moby offer --gpus (DD364)\" >&2\\n"
        + "exit 1\\n";

    /// <summary>One read-only bind mount, as a JSON fragment beginning with a comma.</summary>
    private static string Mount(string host, string container) =>
        ",{\"hostPath\":\"" + host + "\",\"containerPath\":\"" + container + "\","
        + "\"options\":[\"ro\",\"nosuid\",\"nodev\",\"rbind\"]}";
}
