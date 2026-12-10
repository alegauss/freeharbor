namespace FreeHarbor.Core.Engine.Devices;

/// <summary>
/// One kind of host device the engine can hand to a container, described to Moby as a CDI spec
/// (DD364).
/// </summary>
/// <remarks>
/// <para><b>CDI and not a vendor's runtime.</b> CDI is Moby's own vendor-neutral description of a
/// device (nodes, mounts, environment), read from <see cref="DeviceProviders.SpecDirectory"/> and
/// on by default since Moby 28. A provider writes a spec there and nothing about the engine is
/// forked or wrapped, so a new vendor is one more provider (DD371) and a user's own spec is the
/// same file written by somebody else (DD370).</para>
///
/// <para><b>Detected inside the distribution, at every start.</b> What a spec has to name is only
/// known there: WSL mounts each driver package under <c>/usr/lib/wsl/drivers</c> in a folder whose
/// name carries a hash that changes with every driver update. So a provider is a shell fragment the
/// launch runs before it execs dockerd, and a spec is never stale by more than one start.</para>
/// </remarks>
public interface IDeviceProvider
{
    /// <summary>The CDI kind the spec declares, such as <c>nvidia.com/gpu</c>.</summary>
    string Kind { get; }

    /// <summary>The spec's file name under <see cref="DeviceProviders.SpecDirectory"/>.</summary>
    /// <remarks>
    /// Starts with <see cref="DeviceProviders.SpecPrefix"/>, which is what lets every start remove
    /// the specs the last one wrote without touching one somebody else put there.
    /// </remarks>
    string SpecFile { get; }

    /// <summary>
    /// The POSIX shell that writes the spec where this provider's hardware is present and writes
    /// nothing where it is not.
    /// </summary>
    /// <remarks>
    /// Run by BusyBox <c>sh</c> as root, in a subshell, with its output going to the daemon's log. It
    /// may use the directories <see cref="DeviceProviders.SpecDirectory"/> and
    /// <see cref="DeviceProviders.BinDirectory"/>, which exist and are empty when it runs.
    /// </remarks>
    string Script { get; }
}

/// <summary>The providers the engine runs at every start, and the launch prefix they make.</summary>
public static class DeviceProviders
{
    /// <summary>The CDI directory this project writes to.</summary>
    /// <remarks>
    /// The runtime one, not <c>/etc/cdi</c>: <c>/run</c> is a tmpfs in the distribution, so a spec
    /// written here goes when the distribution stops and cannot outlive the hardware it describes.
    /// <c>/etc/cdi</c> is left for specs somebody chose to keep (DD370).
    /// </remarks>
    public const string SpecDirectory = "/var/run/cdi";

    /// <summary>What every spec a provider writes is named with.</summary>
    public const string SpecPrefix = "freeharbor-";

    /// <summary>
    /// A directory put in front of dockerd's <c>PATH</c>, for executables Moby looks for by name.
    /// </summary>
    /// <remarks>See <see cref="NvidiaDeviceProvider.HookStub"/> for the one that needs it.</remarks>
    public const string BinDirectory = "/run/freeharbor/bin";

    /// <summary>
    /// The device model (DD370): one line per spec, <c>source|kind|devices|exposed-or-invalid|reason</c>,
    /// written by every source at every start and read back by <see cref="DistributionState"/>.
    /// </summary>
    public const string StatusFile = "/run/freeharbor/devices";

    /// <summary>The providers this build ships.</summary>
    public static IReadOnlyList<IDeviceProvider> BuiltIn { get; } = [new NvidiaDeviceProvider(), new DxgDeviceProvider()];

    /// <summary>What the launch command runs before anything else.</summary>
    /// <param name="providers">The providers to run; <see cref="BuiltIn"/> in production.</param>
    /// <param name="user">The user specs' fragment from <see cref="UserDeviceSpecs.Script"/>, run after the providers (DD370).</param>
    /// <returns>A shell prefix ending in a separator, ready to go in front of <c>exec dockerd</c>.</returns>
    /// <remarks>
    /// <para><b>Nothing here can stop the engine.</b> Each provider runs in its own subshell, its
    /// output and errors go to the daemon's log rather than to <c>wsl.exe</c>, and the shell runs
    /// without <c>set -e</c>, so whatever the group exits with, the <c>exec</c> still follows. A device that could not be described is a container without that device. It is
    /// never an engine that did not start.</para>
    ///
    /// <para>The previous start's specs and executables are removed first, so a card that was taken
    /// out (or a driver that was uninstalled) stops being offered at the next start rather than
    /// being offered and failing at <c>docker run</c>.</para>
    /// </remarks>
    public static string ShellPrefix(IEnumerable<IDeviceProvider> providers, string user = "")
    {
        ArgumentNullException.ThrowIfNull(providers);

        var run = string.Concat(providers.Select(provider => $"({provider.Script}); "));
        return "{ "
            + $"mkdir -p {SpecDirectory} {BinDirectory}; "
            + $"rm -f {SpecDirectory}/{SpecPrefix}* {BinDirectory}/* {StatusFile}; "
            + run
            + (string.IsNullOrEmpty(user) ? "" : $"({user}); ")
            + $"}} >>{EngineLifecycle.LogPath} 2>&1; "
            + $"export PATH={BinDirectory}:$PATH; ";
    }
}
