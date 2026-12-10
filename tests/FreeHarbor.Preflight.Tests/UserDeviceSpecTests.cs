using FreeHarbor.Core.Engine;
using FreeHarbor.Core.Engine.Devices;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>CDI specs somebody else wrote, handed to the engine (DD370).</summary>
public sealed class UserDeviceSpecTests
{
    private static readonly string[] BuiltIn = ["nvidia.com/gpu"];

    private const string Camera = """
        {
          "cdiVersion": "0.6.0",
          "kind": "acme.com/camera",
          "devices": [
            { "name": "cam0", "containerEdits": { "deviceNodes": [ { "path": "/dev/video0" } ] } }
          ],
          "containerEdits": { "mounts": [ { "hostPath": "/usr/lib/acme", "containerPath": "/usr/lib/acme" } ] }
        }
        """;

    [Fact]
    public void A_valid_json_spec_names_its_kind_devices_and_the_paths_the_distribution_must_have()
    {
        var spec = UserDeviceSpecs.Check("camera.json", Camera, BuiltIn);

        Assert.Null(spec.Refusal);
        Assert.Equal("acme.com/camera", spec.Kind);
        Assert.Equal(["cam0"], spec.Devices);
        Assert.Equal(["/dev/video0", "/usr/lib/acme"], spec.HostPaths);
    }

    [Fact]
    public void A_yaml_spec_is_read_by_its_lines()
    {
        const string yaml = """
            cdiVersion: "0.6.0"
            kind: acme.com/sensor
            devices:
              - name: temp0
                containerEdits:
                  deviceNodes:
                    - path: /dev/ttyACM0
            """;

        var spec = UserDeviceSpecs.Check("sensor.yaml", yaml, BuiltIn);

        Assert.Null(spec.Refusal);
        Assert.Equal("acme.com/sensor", spec.Kind);
        Assert.Equal(["temp0"], spec.Devices);
        Assert.Equal(["/dev/ttyACM0"], spec.HostPaths);
    }

    [Theory]
    [InlineData("{ not json", "not valid JSON")]
    [InlineData("""{"kind":"acme.com/x","devices":[{"name":"a"}]}""", "no cdiVersion")]
    [InlineData("""{"cdiVersion":"9.0.0","kind":"acme.com/x","devices":[{"name":"a"}]}""", "cdiVersion 9.0.0")]
    [InlineData("""{"cdiVersion":"0.6.0","kind":"camera","devices":[{"name":"a"}]}""", "not vendor.com/class")]
    [InlineData("""{"cdiVersion":"0.6.0","kind":"nvidia.com/gpu","devices":[{"name":"a"}]}""", "FreeHarbor's own provider")]
    [InlineData("""{"cdiVersion":"0.6.0","kind":"acme.com/x","devices":[]}""", "no device")]
    public void A_broken_spec_is_refused_with_its_reason(string text, string reason)
    {
        var spec = UserDeviceSpecs.Check("broken.json", text, BuiltIn);

        Assert.NotNull(spec.Refusal);
        Assert.Contains(reason, spec.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_spec_larger_than_a_start_passes_is_refused() =>
        Assert.Contains(
            "larger than",
            UserDeviceSpecs.Check("big.json", Camera + new string(' ', UserDeviceSpecs.MaxBytes), BuiltIn).Refusal,
            StringComparison.Ordinal);

    [Fact]
    public void The_start_writes_a_valid_spec_only_where_its_paths_exist_and_names_a_refused_one()
    {
        var script = UserDeviceSpecs.Script(
        [
            UserDeviceSpecs.Check("camera.json", Camera, BuiltIn),
            UserDeviceSpecs.Check("broken.json", "{", BuiltIn),
        ]);

        Assert.Contains("rm -f /etc/cdi/freeharbor-user-*", script, StringComparison.Ordinal);
        Assert.Contains("[ ! -e '/dev/video0' ]", script, StringComparison.Ordinal);
        Assert.Contains("base64 -d >'/etc/cdi/freeharbor-user-camera.json'", script, StringComparison.Ordinal);
        Assert.Contains("'camera.json|acme.com/camera|cam0|exposed|'", script, StringComparison.Ordinal);
        Assert.Contains("'broken.json|||invalid|it is not valid JSON", script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_quote_in_a_path_cannot_leave_its_shell_word() =>
        Assert.Equal("'/dev/o'\\''brien'", UserDeviceSpecs.Quote("/dev/o'brien"));

    [Fact]
    public void Specs_past_what_one_start_passes_are_named_and_not_sent()
    {
        var big = Camera.Replace("cam0", "cam0" + new string('x', 12_000), StringComparison.Ordinal);
        var script = UserDeviceSpecs.Script(
        [
            UserDeviceSpecs.Check("a.json", big, BuiltIn),
            UserDeviceSpecs.Check("b.json", big, BuiltIn),
        ]);

        Assert.Contains("b.json|acme.com/camera|", script, StringComparison.Ordinal);
        Assert.Contains("fill what one start passes", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_prefix_clears_the_device_list_and_runs_the_user_specs_after_the_providers()
    {
        var prefix = DeviceProviders.ShellPrefix([new NvidiaDeviceProvider()], "echo user");

        Assert.Contains($"rm -f /var/run/cdi/freeharbor-* /run/freeharbor/bin/* {DeviceProviders.StatusFile}; ", prefix, StringComparison.Ordinal);
        Assert.True(prefix.IndexOf("(echo user); ", StringComparison.Ordinal) > prefix.IndexOf("nvidia", StringComparison.Ordinal));
    }

    [Fact]
    public void The_distribution_state_reads_the_device_list_back()
    {
        var state = DistributionState.Of(
            "device=/dev/sdc\noptions=rw\nnvidia=offered\n"
            + "cdi=built-in|nvidia.com/gpu|all|exposed|\n"
            + "cdi=camera.json|acme.com/camera|cam0|invalid|/dev/video0 is not in the distribution\n");

        Assert.NotNull(state);
        Assert.Equal(2, state.Devices.Count);
        Assert.Equal("nvidia.com/gpu=all from built-in: exposed (--device nvidia.com/gpu=all)", state.Devices[0].Said);
        Assert.Equal(
            "acme.com/camera=cam0 from camera.json: invalid, /dev/video0 is not in the distribution",
            state.Devices[1].Said);
        Assert.Equal("/dev/sdc", state.Device);
    }

    [Fact]
    public void A_missing_folder_is_no_specs() =>
        Assert.Empty(UserDeviceSpecs.Read(Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}"), BuiltIn));

    [Fact]
    public void The_folder_lives_under_the_install_root() =>
        Assert.Equal(@"C:\root\cdi", new EnginePaths(@"C:\root").DeviceSpecs);
}
