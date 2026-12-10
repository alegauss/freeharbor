using FreeHarbor.Core.Engine.Devices;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>Import spec on the Engine page's Devices line (DD372).</summary>
public sealed class DeviceSpecImportTests : IDisposable
{
    private const string Valid =
        """{"cdiVersion":"0.6.0","kind":"example.com/camera","devices":[{"name":"front","containerEdits":{"deviceNodes":[{"path":"/dev/video0"}]}}]}""";

    private static readonly string[] BuiltIn = ["nvidia.com/gpu", "microsoft.com/dxg"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh-import-" + Guid.NewGuid().ToString("N"));

    private string Picked(string name, string text)
    {
        var picked = Path.Combine(_root, "picked");
        Directory.CreateDirectory(picked);
        var file = Path.Combine(picked, name);
        File.WriteAllText(file, text);
        return file;
    }

    private string Folder => Path.Combine(_root, "cdi");

    [Fact]
    public async Task A_valid_spec_is_copied_into_a_folder_that_did_not_exist()
    {
        var plan = DeviceSpecImport.Plan(Picked("camera.json", Valid), Folder, BuiltIn);

        Assert.Null(plan.Refusal);
        Assert.False(plan.Replaces);
        Assert.Equal("example.com/camera", plan.Spec.Kind);

        await plan.CopyAsync();

        Assert.Equal(Valid, await File.ReadAllTextAsync(Path.Combine(Folder, "camera.json")));
        Assert.Contains("next engine start", plan.Copied, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_spec_the_start_would_refuse_is_not_copied()
    {
        var plan = DeviceSpecImport.Plan(
            Picked("gpu.json", """{"cdiVersion":"0.6.0","kind":"nvidia.com/gpu","devices":[{"name":"a"}]}"""),
            Folder, BuiltIn);

        Assert.NotNull(plan.Refusal);
        Assert.Contains("FreeHarbor's own provider", plan.Refusal, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => plan.CopyAsync());
        Assert.False(Directory.Exists(Folder));
    }

    [Theory]
    [InlineData("camera.txt", "a CDI spec is a .json, .yaml or .yml file")]
    public void A_file_the_start_never_reads_is_refused_before_it_is_read(string name, string expected)
    {
        Assert.Equal(expected, DeviceSpecImport.Plan(Picked(name, Valid), Folder, BuiltIn).Refusal);
    }

    [Fact]
    public void A_file_larger_than_any_spec_is_refused()
    {
        var plan = DeviceSpecImport.Plan(
            Picked("big.json", new string(' ', UserDeviceSpecs.MaxBytes + 1)), Folder, BuiltIn);

        Assert.Contains("larger than", plan.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_spec_of_the_same_name_is_reported_as_replaced()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "camera.json"), "old");

        Assert.True(DeviceSpecImport.Plan(Picked("camera.json", Valid), Folder, BuiltIn).Replaces);
    }

    [Fact]
    public void A_fixture_window_with_no_folder_copies_nothing()
    {
        var plan = DeviceSpecImport.Plan(Picked("camera.json", Valid), "", BuiltIn);

        Assert.Contains("fixture", plan.Refusal, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
