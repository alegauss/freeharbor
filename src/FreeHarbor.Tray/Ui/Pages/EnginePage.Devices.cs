using System.Windows;
using FreeHarbor.Core.Engine.Devices;

namespace FreeHarbor.Tray.Ui.Pages;

/// <summary>The Engine page's Devices section (DD372).</summary>
internal sealed partial class EnginePage
{
    private readonly IDeviceTest _deviceTest;

    /// <summary>Whether a test is running, so a second click does not start a second container.</summary>
    private bool _testing;

    /// <summary>Draw one card per device, and the sentence above them.</summary>
    /// <param name="devices">What the distribution reported.</param>
    private void DrawDevices(IReadOnlyList<ExposedDevice> devices)
    {
        DevicesHeading.Text = DeviceCard.Heading(devices);
        DeviceCards.ItemsSource = DeviceCard.Of(devices);
        ShowDevices.Visibility = devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (devices.Count == 0)
        {
            Fold(true);
        }
    }

    /// <summary>Whether the cards are folded away.</summary>
    internal bool DevicesFolded => DeviceCards.Visibility != Visibility.Visible;

    /// <summary>Fold or unfold the cards; the capture unfolds them to photograph them.</summary>
    /// <param name="folded">Whether to fold.</param>
    internal void Fold(bool folded)
    {
        DeviceCards.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
        ShowDevices.Content = folded ? "Show" : "Hide";
        if (folded)
        {
            DeviceTested.Visibility = Visibility.Collapsed;
        }
    }

    private void ToggleDevices(object sender, RoutedEventArgs e) => Fold(!DevicesFolded);

    /// <summary>Run a throwaway container asking for the device, and show what it printed.</summary>
    /// <param name="sender">The card's Test button.</param>
    /// <param name="e">Unused.</param>
    /// <remarks>
    /// No confirmation: the container removes itself and touches nothing of the user's. The image may
    /// be pulled the first time, which the line above the output says while it runs.
    /// </remarks>
    private async void TestDevice(object sender, RoutedEventArgs e)
    {
        if (_testing || (sender as FrameworkElement)?.Tag is not DeviceCard card)
        {
            return;
        }

        _testing = true;
        DeviceTested.Visibility = Visibility.Visible;
        DeviceVerdict.Text = $"Testing {DeviceUse.Request(card.Device)} in a throwaway container (the image is pulled the first time)…";
        DeviceOutput.Text = "";
        try
        {
            var result = await _deviceTest.TestAsync(card.Device).ConfigureAwait(true);
            DeviceVerdict.Text = DeviceUse.Verdict(card.Device, result);
            DeviceOutput.Text = result.Output;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            DeviceVerdict.Text = $"{DeviceUse.Request(card.Device)} could not be tested";
            DeviceOutput.Text = exception.Message;
        }
        finally
        {
            _testing = false;
        }
    }

    private void CopyForCompose(object sender, RoutedEventArgs e) =>
        CopyDevice(sender, DeviceUse.Compose, "compose");

    private void CopyForDockerRun(object sender, RoutedEventArgs e) =>
        CopyDevice(sender, DeviceUse.DockerRun, "docker run");

    /// <summary>Put one snippet on the clipboard and say so under the cards.</summary>
    private void CopyDevice(object sender, Func<ExposedDevice, string> snippet, string where)
    {
        if ((sender as FrameworkElement)?.Tag is not DeviceCard card)
        {
            return;
        }

        var text = snippet(card.Device);
        DeviceTested.Visibility = Visibility.Visible;
        try
        {
            System.Windows.Clipboard.SetText(text);
            DeviceVerdict.Text = $"Copied for {where}:";
            DeviceOutput.Text = text.TrimEnd('\n');
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            DeviceVerdict.Text = "Windows would not hand over the clipboard. Try that again.";
            DeviceOutput.Text = "";
        }
    }
}
