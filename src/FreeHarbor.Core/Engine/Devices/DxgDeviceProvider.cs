namespace FreeHarbor.Core.Engine.Devices;

/// <summary>
/// Every GPU WSL paravirtualises, whatever its vendor, offered as <c>microsoft.com/dxg=all</c>
/// for images that drive it through Direct3D 12 (DD371).
/// </summary>
/// <remarks>
/// <para><b>What it is for.</b> <c>/dev/dxg</c> carries every adapter Windows has, Intel and AMD as
/// well as NVIDIA, and the libraries under <c>/usr/lib/wsl/lib</c> (<c>libd3d12</c>,
/// <c>libdxcore</c>) reach whichever vendor's user-mode driver WSL mounted from the driver store. A
/// container with a Mesa built with the d3d12 Gallium driver gets OpenGL, Vulkan through dozen and
/// VA-API video over it, and DirectML and ONNX Runtime use the same device for inference. It does
/// nothing for CUDA, which <see cref="NvidiaDeviceProvider"/> covers, or for ROCm, which does not
/// run on WSL through dxg.</para>
///
/// <para><b>Measured on 10 December 2026</b> on a machine with an Intel UHD Graphics 770 and an RTX
/// 4060: in <c>ubuntu:24.04</c> with <c>mesa-utils</c>, <c>GALLIUM_DRIVER=d3d12 eglinfo -B -p
/// surfaceless</c> named <c>D3D12 (Intel(R) UHD Graphics 770)</c> with
/// <c>MESA_D3D12_DEFAULT_ADAPTER_NAME=Intel</c> and the RTX 4060 with <c>=NVIDIA</c>.</para>
///
/// <para><b>All of <c>/usr/lib/wsl</c>, not only its <c>lib</c> folder.</b> Each vendor's D3D12
/// user-mode driver is a Linux library inside its own driver package (Intel's
/// <c>libigd12umd64.so</c> under <c>iigd_dch.inf_amd64_&lt;hash&gt;</c>), which <c>libdxcore</c>
/// finds by the package path Windows reports, so the whole tree is mounted read-only, as Microsoft's
/// own instructions for containers do.</para>
///
/// <para><b>Offered beside the NVIDIA kind, not instead of it.</b> On a hybrid laptop the NVIDIA
/// provider claims CUDA while this one is the only way to the integrated GPU, so the two are
/// independent and a container asks for the one its image can use. The images that benefit are
/// glibc ones: WSL's libraries are built against glibc, so a musl image (Alpine) cannot load
/// them.</para>
/// </remarks>
public sealed class DxgDeviceProvider : IDeviceProvider
{
    /// <summary>Where WSL mounts its GPU libraries and driver packages.</summary>
    public const string WslRoot = "/usr/lib/wsl";

    /// <summary>The library the spec is written only where WSL has put it.</summary>
    public const string D3d12 = NvidiaDeviceProvider.WslLib + "/libd3d12.so";

    /// <inheritdoc/>
    public string Kind => "microsoft.com/dxg";

    /// <inheritdoc/>
    public string SpecFile => SpecFileName;

    /// <summary>The spec's file name.</summary>
    public const string SpecFileName = DeviceProviders.SpecPrefix + "dxg.json";

    /// <inheritdoc/>
    /// <remarks>
    /// The spec has nothing to discover, so it is written as one single-quoted string.
    /// </remarks>
    public string Script =>
        $"if [ -c /dev/dxg ] && [ -e {D3d12} ]; then "
        + $"echo '{Spec}' > {DeviceProviders.SpecDirectory}/{SpecFile}; "
        + $"echo 'built-in|{Kind}|all|exposed|' >>{DeviceProviders.StatusFile}; "
        + $"echo \"freeharbor: offering {Kind}=all through CDI\"; "
        + "else "
        + $"echo \"freeharbor: WSL offers no Direct3D 12 GPU here, so {Kind} is not offered\"; "
        + "fi";

    /// <summary>The spec: the device node, the WSL tree read-only, and its libraries on the path.</summary>
    /// <remarks>
    /// The library path is the NVIDIA spec's, CUDA folders included: a container may ask for both
    /// kinds, and where two specs set one variable the last device asked for wins (measured on Moby
    /// 29.9.3). With one value in both, the order of the flags cannot change what the image sees.
    /// </remarks>
    internal string Spec =>
        "{\"cdiVersion\":\"0.5.0\",\"kind\":\"" + Kind + "\","
        + "\"devices\":[{\"name\":\"all\",\"containerEdits\":{\"deviceNodes\":[{\"path\":\"/dev/dxg\"}]}}],"
        + "\"containerEdits\":{\"env\":[\"LD_LIBRARY_PATH=" + NvidiaDeviceProvider.LibraryPath + "\"],"
        + "\"mounts\":[{\"hostPath\":\"" + WslRoot + "\",\"containerPath\":\"" + WslRoot + "\","
        + "\"options\":[\"ro\",\"nosuid\",\"nodev\",\"rbind\"]}]}}";
}
