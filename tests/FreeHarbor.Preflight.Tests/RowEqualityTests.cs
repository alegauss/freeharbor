using FreeHarbor.Core;
using FreeHarbor.Core.Api;
using FreeHarbor.Core.Fixtures;
using FreeHarbor.Tray.Ui;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>
/// Rows built twice from the same daemon answers are equal, so a refresh keeps them (DD373).
/// </summary>
/// <remarks>
/// <c>LiveRows</c> replaces only a row that differs from the one on screen. A list member compared by
/// reference made every refresh replace every row, and the Images page lost its selection to any
/// container event.
/// </remarks>
public sealed class RowEqualityTests
{
    private static readonly SampleMachine Machine = new();

    [Fact]
    public async Task Image_rows_from_the_same_answers_are_equal()
    {
        var images = await Machine.ImagesAsync();
        var containers = await Machine.ContainersAsync();

        var first = ImageRow.From(images, containers);
        var second = ImageRow.From(images, containers);

        Assert.Contains(first, row => row.UsedBy.Count > 0);
        Assert.Equal(first, second);
        Assert.Equal(first.Select(row => row.GetHashCode()), second.Select(row => row.GetHashCode()));
    }

    [Fact]
    public async Task A_change_in_who_holds_an_image_still_makes_the_row_differ()
    {
        var images = await Machine.ImagesAsync();
        var containers = await Machine.ContainersAsync();
        var row = ImageRow.From(images, containers).First(image => image.UsedBy.Count > 0);

        Assert.NotEqual(row, row with { UsedBy = new ValueList<string>([.. row.UsedBy, "another"]) });
    }

    [Fact]
    public async Task Volume_rows_from_the_same_answers_are_equal()
    {
        var volumes = await Machine.VolumesAsync();
        var containers = await Machine.ContainersAsync();

        Assert.Equal(VolumeRow.From(volumes, containers), VolumeRow.From(volumes, containers));
    }

    [Fact]
    public void A_volume_row_mounted_by_the_same_containers_is_equal()
    {
        var mounted = new VolumeSummary { Name = "data" };
        var holder = new ContainerSummary
        {
            Id = "c1",
            Names = ["/app"],
            Mounts = [new MountPoint { Type = "volume", Name = "data" }],
        };

        var first = Assert.Single(VolumeRow.From([mounted], [holder]));

        Assert.Equal(["app"], first.MountedBy);
        Assert.Equal(first, Assert.Single(VolumeRow.From([mounted], [holder])));
    }

    [Fact]
    public async Task Container_rows_from_the_same_answers_are_equal()
    {
        var containers = await Machine.ContainersAsync();

        var first = containers.Select(ContainerRow.From).ToList();
        var second = containers.Select(ContainerRow.From).ToList();

        Assert.Contains(first, row => row.Ports.Count > 0);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Value_lists_compare_by_their_items_in_order()
    {
        var list = new ValueList<string>(["a", "b"]);

        Assert.Equal(list, new ValueList<string>(["a", "b"]));
        Assert.Equal(list.GetHashCode(), new ValueList<string>(["a", "b"]).GetHashCode());
        Assert.NotEqual(list, new ValueList<string>(["b", "a"]));
        Assert.Equal(ValueList<string>.Empty, new ValueList<string>([]));
    }
}
