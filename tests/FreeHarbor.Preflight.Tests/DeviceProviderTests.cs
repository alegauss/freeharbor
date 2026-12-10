using System.Text.Json;
using FreeHarbor.Core.Engine;
using FreeHarbor.Core.Engine.Devices;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>
/// The CDI device providers the engine runs before dockerd, and the GPU reading (DD364).
/// </summary>
/// <remarks>
/// What these cannot prove is that a container reaches the card: that needs WSL and an NVIDIA
/// driver. The script was run against the live distribution on 10 December 2026 (RTX 4060, Moby
/// 29.9.3) and <c>nvidia-smi -L</c> named the card from inside a container; what is asserted here is
/// the shape that run depended on.
/// </remarks>
public sealed class DeviceProviderTests
{
    private static readonly NvidiaDeviceProvider Nvidia = new();

    [Fact]
    public void The_spec_is_cdi_json_once_its_mounts_are_filled_in()
    {
        // printf fills the one %s with fragments that each begin with a comma, so an empty list and a
        // full one must both leave valid JSON behind.
        foreach (var mounts in new[]
                 {
                     "",
                     ",{\"hostPath\":\"/usr/lib/wsl/drivers/nvdd.inf_amd64_e6d362ec2adc41f1\","
                     + "\"containerPath\":\"/usr/lib/wsl/drivers/nvdd.inf_amd64_e6d362ec2adc41f1\","
                     + "\"options\":[\"ro\"]}",
                 })
        {
            using var spec = JsonDocument.Parse(Nvidia.Spec.Replace("%s", mounts, StringComparison.Ordinal));
            var root = spec.RootElement;

            Assert.Equal("nvidia.com/gpu", root.GetProperty("kind").GetString());
            var device = Assert.Single(root.GetProperty("devices").EnumerateArray());
            Assert.Equal("all", device.GetProperty("name").GetString());
            Assert.Equal(
                "/dev/dxg",
                device.GetProperty("containerEdits").GetProperty("deviceNodes")[0]
                    .GetProperty("path").GetString());
        }
    }

    [Fact]
    public void The_spec_names_no_hook_because_the_toolkit_does_not_run_on_alpine()
    {
        Assert.DoesNotContain("hooks", Nvidia.Spec, StringComparison.Ordinal);
    }

    [Fact]
    public void The_library_path_keeps_the_folders_cuda_images_already_list()
    {
        // CDI replaces the image's LD_LIBRARY_PATH rather than appending to it.
        Assert.StartsWith(NvidiaDeviceProvider.WslLib + ":", NvidiaDeviceProvider.LibraryPath,
            StringComparison.Ordinal);
        Assert.Contains("/usr/local/nvidia/lib64", NvidiaDeviceProvider.LibraryPath, StringComparison.Ordinal);
        Assert.Contains("LD_LIBRARY_PATH=" + NvidiaDeviceProvider.LibraryPath, Nvidia.Spec,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Every_spec_a_provider_writes_is_one_the_next_start_clears()
    {
        foreach (var provider in DeviceProviders.BuiltIn)
        {
            Assert.StartsWith(DeviceProviders.SpecPrefix, provider.SpecFile, StringComparison.Ordinal);
            Assert.Contains($"{DeviceProviders.SpecDirectory}/{provider.SpecFile}", provider.Script,
                StringComparison.Ordinal);
        }

        Assert.Contains(
            $"rm -f {DeviceProviders.SpecDirectory}/{DeviceProviders.SpecPrefix}*",
            DeviceProviders.ShellPrefix(DeviceProviders.BuiltIn),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_provider_cannot_stop_the_engine_or_speak_to_wsl()
    {
        // Each runs in a subshell, the group's output goes to the daemon's log, and the prefix ends
        // by putting the stand-in directory on PATH, which is what dockerd inherits.
        var prefix = DeviceProviders.ShellPrefix(DeviceProviders.BuiltIn);

        Assert.Contains($"({Nvidia.Script}); ", prefix, StringComparison.Ordinal);
        Assert.Contains($"}} >>{EngineLifecycle.LogPath} 2>&1; ", prefix, StringComparison.Ordinal);
        Assert.EndsWith($"export PATH={DeviceProviders.BinDirectory}:$PATH; ", prefix,
            StringComparison.Ordinal);
        Assert.DoesNotContain("set -e", prefix, StringComparison.Ordinal);
    }

    [Fact]
    public void The_hook_stand_in_is_written_only_where_the_spec_is()
    {
        // Moby registers its nvidia driver on the stand-in's presence alone, so a stand-in with no spec
        // would turn --gpus all from "no GPU" into a request for a device that is not there.
        var script = Nvidia.Script;
        var branch = script[..script.IndexOf("else", StringComparison.Ordinal)];

        Assert.Contains(NvidiaDeviceProvider.HookStub, branch, StringComparison.Ordinal);
        Assert.Contains(NvidiaDeviceProvider.SpecFileName, branch, StringComparison.Ordinal);
        Assert.Contains("exit 1", NvidiaDeviceProvider.StubBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_single_quotes_hold_the_json_so_a_folder_name_cannot_change_the_shell()
    {
        // Every printf format is single-quoted, and nothing inside them may close the quote.
        Assert.DoesNotContain('\'', Nvidia.Spec);
        Assert.DoesNotContain('\'', NvidiaDeviceProvider.StubBody);
    }

    [Fact]
    public void The_dxg_spec_hands_over_the_device_and_the_whole_wsl_tree()
    {
        // Each vendor's D3D12 driver is a library inside its own driver package, so lib alone is not
        // enough (DD371, measured with an Intel UHD 770).
        var dxg = new DxgDeviceProvider();
        using var spec = JsonDocument.Parse(dxg.Spec);
        var root = spec.RootElement;

        Assert.Equal("microsoft.com/dxg", root.GetProperty("kind").GetString());
        var device = Assert.Single(root.GetProperty("devices").EnumerateArray());
        Assert.Equal("all", device.GetProperty("name").GetString());
        Assert.Equal("/dev/dxg",
            device.GetProperty("containerEdits").GetProperty("deviceNodes")[0].GetProperty("path").GetString());

        var edits = root.GetProperty("containerEdits");
        var mount = Assert.Single(edits.GetProperty("mounts").EnumerateArray());
        Assert.Equal(DxgDeviceProvider.WslRoot, mount.GetProperty("hostPath").GetString());
        Assert.Equal(DxgDeviceProvider.WslRoot, mount.GetProperty("containerPath").GetString());
        Assert.Contains("ro", mount.GetProperty("options").EnumerateArray().Select(option => option.GetString()));
        Assert.DoesNotContain("hooks", dxg.Spec, StringComparison.Ordinal);
    }

    [Fact]
    public void Both_gpu_kinds_set_one_library_path_so_flag_order_cannot_matter()
    {
        // Where two specs set one variable, the last device asked for wins.
        Assert.Contains("LD_LIBRARY_PATH=" + NvidiaDeviceProvider.LibraryPath + "\"", new DxgDeviceProvider().Spec,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_dxg_spec_is_written_only_where_wsl_put_d3d12_and_is_single_quote_safe()
    {
        var dxg = new DxgDeviceProvider();
        var branch = dxg.Script[..dxg.Script.IndexOf("else", StringComparison.Ordinal)];

        Assert.Contains("[ -c /dev/dxg ]", branch, StringComparison.Ordinal);
        Assert.Contains(DxgDeviceProvider.D3d12, branch, StringComparison.Ordinal);
        Assert.Contains(DxgDeviceProvider.SpecFileName, branch, StringComparison.Ordinal);
        Assert.Contains($"built-in|{dxg.Kind}|all|exposed|", branch, StringComparison.Ordinal);
        Assert.DoesNotContain('\'', dxg.Spec);
    }

    [Fact]
    public void The_built_in_providers_declare_distinct_kinds_and_files()
    {
        Assert.Equal(DeviceProviders.BuiltIn.Count, DeviceProviders.BuiltIn.Select(p => p.Kind).Distinct().Count());
        Assert.Equal(DeviceProviders.BuiltIn.Count, DeviceProviders.BuiltIn.Select(p => p.SpecFile).Distinct().Count());
        Assert.Contains(DeviceProviders.BuiltIn, provider => provider is DxgDeviceProvider);
    }

    [Theory]
    [InlineData("offered", "offered to containers as nvidia.com/gpu=all (--gpus all)")]
    [InlineData("present", "present, not offered yet: restart the engine")]
    [InlineData("none", "none reaches the engine")]
    [InlineData(null, "unread")]
    public void The_gpu_reading_says_what_the_distribution_said(string? said, string expected)
    {
        Assert.Equal(
            expected == "unread" ? MachineReport.Unread : expected,
            LiveMachineReport.Gpu(said));
    }

    [Fact]
    public void The_distribution_probe_carries_the_gpu_word()
    {
        var state = DistributionState.Of("device=/dev/sdd\noptions=rw\nnvidia=offered\n");

        Assert.NotNull(state);
        Assert.Equal("offered", state.Nvidia);
        Assert.Contains(NvidiaDeviceProvider.SpecFileName, DistributionState.Script, StringComparison.Ordinal);
    }
}
