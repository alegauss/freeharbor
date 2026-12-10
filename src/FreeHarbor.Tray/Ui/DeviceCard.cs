using System.Windows;
using FreeHarbor.Core.Engine.Devices;

namespace FreeHarbor.Tray.Ui;

/// <summary>One card in the Engine page's Devices section (DD372).</summary>
/// <param name="Device">The device, as the distribution reported it.</param>
/// <remarks>
/// The card says what a person asks for in a compose file, where the device came from and whether a
/// container can have it, and holds the three actions that need nothing more than that. A skipped spec
/// keeps its card, with the reason, and loses its actions: copying a request the engine would refuse
/// is a compose up that fails later and somewhere else.
/// </remarks>
internal sealed record DeviceCard(ExposedDevice Device)
{
    /// <summary>The name a container asks for, such as <c>nvidia.com/gpu=all</c>.</summary>
    public string Name => Device.Device.Length > 0 ? $"{Device.Kind}={Device.Device}" : Device.Kind;

    /// <summary>Where it came from.</summary>
    public string Source => Device.Source == "built-in"
        ? "built in to FreeHarbor"
        : $"from {Device.Source} in your specs folder";

    /// <summary>Whether a container can have it, and how it is asked for, or why not.</summary>
    public string State => Device.Exposed
        ? (DeviceUse.IsNvidia(Device) ? "offered: --gpus all, gpus: all" : $"offered: --device {DeviceUse.Request(Device)}")
        : $"skipped: {Device.Reason}";

    /// <summary>Whether the actions are drawn.</summary>
    public Visibility Actions => Device.Exposed ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The cards, in the order the distribution reported the devices.</summary>
    /// <param name="devices">The devices.</param>
    /// <returns>One card each.</returns>
    public static IReadOnlyList<DeviceCard> Of(IEnumerable<ExposedDevice> devices) =>
        [.. (devices ?? []).Select(device => new DeviceCard(device))];

    /// <summary>What the section says above its cards.</summary>
    /// <param name="devices">The devices.</param>
    /// <returns>One sentence.</returns>
    /// <remarks>
    /// Where there are none, the sentence is the instruction: a machine with no GPU and no spec is the
    /// ordinary case, and the one thing to know there is where a spec goes.
    /// </remarks>
    public static string Heading(IReadOnlyList<ExposedDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (devices.Count == 0)
        {
            return @"No device is offered to containers. A vendor's CDI spec put in %LOCALAPPDATA%\FreeHarbor\cdi is offered from the next engine start.";
        }

        var offered = devices.Count(device => device.Exposed);
        var skipped = devices.Count - offered;
        var said = $"Devices: {offered} offered to containers";
        return skipped == 0 ? said : $"{said}, {skipped} skipped";
    }
}
