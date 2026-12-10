using FreeHarbor.Core.Agent;
using FreeHarbor.Core.Engine.Devices;
using FreeHarbor.Core.Fixtures;
using FreeHarbor.Tray.Ui;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>The Devices section's snippets, test and cards (DD372).</summary>
public sealed class DeviceUseTests
{
    private static readonly ExposedDevice Nvidia = new("built-in", "nvidia.com/gpu", "all", true, "");
    private static readonly ExposedDevice Dxg = new("built-in", "microsoft.com/dxg", "all", true, "");
    private static readonly ExposedDevice User = new("tpu.yaml", "example.com/tpu", "0,1", true, "");
    private static readonly ExposedDevice Skipped =
        new("accel.json", "example.com/accel", "0", false, "/dev/accel0 is not in the distribution");

    [Fact]
    public void The_nvidia_card_is_asked_for_the_way_docker_desktop_users_already_ask()
    {
        Assert.Equal("docker run --gpus all <image>", DeviceUse.DockerRun(Nvidia));
        Assert.Equal("    gpus: all\n", DeviceUse.Compose(Nvidia));
    }

    [Fact]
    public void Every_other_device_is_asked_for_by_its_cdi_name()
    {
        Assert.Equal("docker run --device microsoft.com/dxg=all <image>", DeviceUse.DockerRun(Dxg));
        Assert.Equal("    devices:\n      - \"microsoft.com/dxg=all\"\n", DeviceUse.Compose(Dxg));

        // A spec naming several devices is asked for by its first, which is enough to prove it.
        Assert.Equal("example.com/tpu=0", DeviceUse.Request(User));
    }

    [Fact]
    public void A_user_spec_with_the_nvidia_kind_would_not_get_gpus_all()
    {
        // Only the built-in provider makes Moby register its nvidia driver; DD370 refuses the kind
        // from a file anyway, and this keeps the snippet honest if that ever changed.
        var stray = Nvidia with { Source = "nvidia.yaml" };

        Assert.False(DeviceUse.IsNvidia(stray));
        Assert.StartsWith("docker run --device nvidia.com/gpu=all", DeviceUse.DockerRun(stray), StringComparison.Ordinal);
    }

    [Fact]
    public void The_test_runs_what_the_snippet_says_in_a_container_that_removes_itself()
    {
        Assert.Equal(["run", "--rm", "--gpus", "all", DeviceUse.GlibcImage, "nvidia-smi"],
            DeviceUse.TestArguments(Nvidia));
        Assert.Equal(["run", "--rm", "--device", "microsoft.com/dxg=all", DeviceUse.ShellImage, "ls", "-l", "/dev"],
            DeviceUse.TestArguments(Dxg));
    }

    [Fact]
    public async Task The_cli_test_reports_the_exit_and_what_was_printed()
    {
        var cli = new Recording(new ComposeResult(0, "  GPU 0: a card\n", null));
        var passed = await new CliDeviceTest(cli).TestAsync(Nvidia);

        Assert.True(passed.Passed);
        Assert.Equal("GPU 0: a card", passed.Output);
        Assert.Equal(DeviceUse.TestArguments(Nvidia), cli.Arguments);

        var failed = await new CliDeviceTest(new Recording(new ComposeResult(null, "", "docker was not found"))).TestAsync(Dxg);
        Assert.False(failed.Passed);
        Assert.Equal("docker was not found", failed.Output);
        Assert.Equal("microsoft.com/dxg=all did not reach a container", DeviceUse.Verdict(Dxg, failed));
    }

    [Fact]
    public async Task The_fixture_test_refuses_so_a_capture_never_starts_a_container()
    {
        var result = await new NoDeviceTest().TestAsync(Nvidia);

        Assert.False(result.Passed);
        Assert.Contains("fixture", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_card_says_what_to_ask_for_where_it_came_from_and_hides_actions_when_skipped()
    {
        var offered = new DeviceCard(Dxg);
        Assert.Equal("microsoft.com/dxg=all", offered.Name);
        Assert.Equal("built in to FreeHarbor", offered.Source);
        Assert.Equal("offered: --device microsoft.com/dxg=all", offered.State);
        Assert.Equal(System.Windows.Visibility.Visible, offered.Actions);

        var skipped = new DeviceCard(Skipped);
        Assert.Equal("from accel.json in your specs folder", skipped.Source);
        Assert.Equal("skipped: /dev/accel0 is not in the distribution", skipped.State);
        Assert.Equal(System.Windows.Visibility.Collapsed, skipped.Actions);

        Assert.Equal("offered: --gpus all, gpus: all", new DeviceCard(Nvidia).State);
    }

    [Fact]
    public void The_heading_counts_or_says_where_a_spec_goes()
    {
        Assert.Equal("Devices: 2 offered to containers", DeviceCard.Heading([Nvidia, Dxg]));
        Assert.Equal("Devices: 1 offered to containers, 1 skipped", DeviceCard.Heading([Dxg, Skipped]));
        Assert.Contains(@"%LOCALAPPDATA%\FreeHarbor\cdi", DeviceCard.Heading([]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_fixture_machine_carries_every_card_shape()
    {
        var health = await new SampleMachineReport().ReadAsync();

        Assert.Contains(health.Devices, DeviceUse.IsNvidia);
        Assert.Contains(health.Devices, device => device.Exposed && !DeviceUse.IsNvidia(device));
        Assert.Contains(health.Devices, device => !device.Exposed && device.Reason.Length > 0);
    }

    [Fact]
    public void A_container_names_the_devices_it_asked_for_as_inspect_reports_them()
    {
        // As Moby 29 reports `--device microsoft.com/dxg=all` and `--gpus all` side by side.
        const string json = """
            {"Id":"x","HostConfig":{"DeviceRequests":[
              {"Driver":"cdi","Count":0,"DeviceIDs":["microsoft.com/dxg=all"],"Capabilities":null,"Options":null},
              {"Driver":"","Count":-1,"DeviceIDs":null,"Capabilities":[["gpu"]],"Options":{}}]}}
            """;
        var inspect = System.Text.Json.JsonSerializer.Deserialize<FreeHarbor.Core.Api.ContainerInspect>(json)!;

        Assert.Equal(["microsoft.com/dxg=all", "GPU: all"], DeviceUse.Held(inspect.HostConfig.DeviceRequests));
    }

    [Fact]
    public void A_gpu_request_by_count_or_id_says_which_and_none_says_nothing()
    {
        Assert.Equal(["GPU: 1"], DeviceUse.Held([new() { Count = 1, Capabilities = [["gpu"]] }]));
        Assert.Equal(["GPU: 0,2"], DeviceUse.Held([new() { DeviceIds = ["0", "2"], Capabilities = [["gpu", "utility"]] }]));
        Assert.Empty(DeviceUse.Held(null));
        Assert.Empty(DeviceUse.Held([]));
    }

    private sealed class Recording(ComposeResult answer) : IComposeCli
    {
        public string[] Arguments { get; private set; } = [];

        public ComposeResult Run(string workingDirectory, params string[] arguments)
        {
            Arguments = arguments;
            return answer;
        }
    }
}
