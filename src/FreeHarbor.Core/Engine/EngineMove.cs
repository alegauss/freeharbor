namespace FreeHarbor.Core.Engine;

/// <summary>What moving the engine disk did.</summary>
/// <param name="Lines">One line per step, in order, ready to print.</param>
/// <param name="Succeeded">Whether the distribution is registered at the target with its disk there.</param>
public sealed record EngineMoveReport(IReadOnlyList<string> Lines, bool Succeeded);

/// <summary>What a move needs to know about the drive a target folder is on.</summary>
/// <param name="Type">What kind of drive it is.</param>
/// <param name="FreeBytes">What it has free, or <see langword="null"/> where it would not say.</param>
public sealed record MoveTargetDrive(DriveType Type, long? FreeBytes);

/// <summary>
/// Move the engine's virtual disk to another folder, keeping the distribution and everything in it
/// (DD365).
/// </summary>
/// <remarks>
/// <para><b>WSL moves it, and WSL then says where it is.</b> <c>wsl --manage --move</c> (WSL 2.3 and
/// later) moves the disk and rewrites the distribution's BasePath in one operation, and
/// <see cref="EnginePaths.DistributionDirectory"/> reads that BasePath, so nothing here records the
/// new folder: compaction, the size readout and removal follow the disk because they ask WSL.</para>
///
/// <para><b>An older WSL gets the long way round, ordered so a failure loses nothing.</b> The disk is
/// exported to the target first, as a copy. Only then is the distribution unregistered, which
/// deletes the original, and the copy is imported in place. If that import fails the copy is still
/// at the target and the step says how to register it by hand.</para>
///
/// <para>The engine must be stopped by the caller; this terminates the distribution again, because
/// a disk WSL holds open cannot be moved.</para>
/// </remarks>
public sealed class EngineMove
{
    /// <summary>How long one WSL step of a move may take.</summary>
    /// <remarks>
    /// A copy of tens of gigabytes between two drives, which <see cref="WslBudget.Work"/>'s five
    /// minutes does not cover on a spinning disk. A move cut off by a timeout is worse than a slow
    /// one, so the budget is generous.
    /// </remarks>
    public static readonly TimeSpan Budget = TimeSpan.FromHours(2);

    /// <summary>The room a target must have beyond the disk itself.</summary>
    /// <remarks>
    /// The larger of two gigabytes and a tenth of the disk: a move that fills the target drive has
    /// moved the problem it was meant to solve onto another drive.
    /// </remarks>
    /// <param name="diskBytes">The disk's size.</param>
    /// <returns>The margin, in bytes.</returns>
    public static long Margin(long diskBytes) => Math.Max(2L << 30, diskBytes / 10);

    /// <summary>The first WSL release with <c>--manage --move</c>.</summary>
    public static readonly Version FirstWithMove = new(2, 3);

    /// <summary>How long a move waits for WSL to let go of the disk after the terminate.</summary>
    /// <remarks>
    /// <c>wsl --terminate</c> returns with the disk still attached to the utility VM, which lets go
    /// of it only when the VM idles out: measured at 60 seconds alone, the default
    /// <c>vmIdleTimeout</c>, and 75 with another distribution running. A move asked for inside that
    /// window is refused with <c>ERROR_SHARING_VIOLATION</c>. Three minutes covers both with room.
    /// </remarks>
    public static readonly TimeSpan ReleaseBudget = TimeSpan.FromMinutes(3);

    /// <summary>How often the wait looks at the disk again.</summary>
    public static readonly TimeSpan ReleasePoll = TimeSpan.FromSeconds(1);

    private readonly IWsl _wsl;
    private readonly EnginePaths _paths;
    private readonly Func<string, MoveTargetDrive> _drive;
    private readonly string? _virtualised;
    private readonly Func<string, bool> _diskFree;
    private readonly Action<TimeSpan> _pause;

    /// <summary>Construct a move.</summary>
    /// <param name="wsl">The launcher.</param>
    /// <param name="paths">The install whose disk this moves.</param>
    /// <param name="drive">What a folder's drive is; the real drives where omitted.</param>
    /// <param name="virtualised">
    /// A folder this process sees through package virtualisation and WSL does not, so a target
    /// inside it is refused: <c>%LOCALAPPDATA%</c> for the Store copy, the same boundary DD316
    /// found for its first launch, and <see langword="null"/> for the installer's.
    /// </param>
    /// <param name="diskFree">
    /// Whether nothing holds the disk file any more; an exclusive open where omitted.
    /// </param>
    /// <param name="pause">How the wait for the disk sleeps; <see cref="Thread.Sleep(TimeSpan)"/> where omitted.</param>
    public EngineMove(
        IWsl wsl,
        EnginePaths paths,
        Func<string, MoveTargetDrive>? drive = null,
        string? virtualised = null,
        Func<string, bool>? diskFree = null,
        Action<TimeSpan>? pause = null)
    {
        ArgumentNullException.ThrowIfNull(wsl);
        ArgumentNullException.ThrowIfNull(paths);
        _wsl = wsl;
        _paths = paths;
        _drive = drive ?? DriveOf;
        _virtualised = virtualised is { Length: > 0 } ? Normal(virtualised) : null;
        _diskFree = diskFree ?? NothingHolds;
        _pause = pause ?? Thread.Sleep;
    }

    /// <summary>Why a folder cannot take the disk, or <see langword="null"/> where it can.</summary>
    /// <param name="target">The folder asked for.</param>
    /// <param name="diskBytes">The disk's size, or <see langword="null"/> where it could not be read.</param>
    /// <returns>The refusal, as one clause.</returns>
    public string? Refusal(string target, long? diskBytes)
    {
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target))
        {
            return $"{target} is not a full path such as D:\\FreeHarbor";
        }

        if (!target.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var to = Normal(target);
            var from = Normal(_paths.DistributionDirectory);
            if (string.Equals(to, from, StringComparison.OrdinalIgnoreCase))
            {
                return $"the disk is already in {target}";
            }

            if (to.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return $"{target} is inside the folder the disk is in now";
            }
        }

        return TargetRefusal(target, _drive, diskBytes, _virtualised);
    }

    /// <summary>
    /// Why a folder cannot hold the engine's disk at all, whether it is moved there or first made
    /// there (DD366), or <see langword="null"/> where it can.
    /// </summary>
    /// <param name="target">The folder.</param>
    /// <param name="driveOf">What a folder's drive is.</param>
    /// <param name="diskBytes">
    /// The disk it has to take, or <see langword="null"/> for a new one, which only needs the margin.
    /// </param>
    /// <param name="virtualised">
    /// A folder this process sees through package virtualisation, or <see langword="null"/>.
    /// </param>
    /// <returns>The refusal, as one clause.</returns>
    public static string? TargetRefusal(
        string target, Func<string, MoveTargetDrive>? driveOf, long? diskBytes, string? virtualised)
    {
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target))
        {
            return $"{target} is not a full path such as D:\\FreeHarbor";
        }

        if (target.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return $"{target} is a network path, and WSL cannot keep a disk there";
        }

        var to = Normal(target);
        if (virtualised is { Length: > 0 }
            && Normal(virtualised) is var hidden
            && (string.Equals(to, hidden, StringComparison.OrdinalIgnoreCase)
                || to.StartsWith(hidden + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            return $"{target} is under {hidden}, which the Store copy sees through its package and WSL does not";
        }

        if (File.Exists(Path.Combine(target, "ext4.vhdx")))
        {
            return $"{target} already holds an ext4.vhdx, which is another distribution's disk";
        }

        var drive = (driveOf ?? DriveOf)(target);
        var size = diskBytes ?? 0;
        if (drive.Type is DriveType.Network)
        {
            return $"{target} is on a network drive, and WSL cannot keep a disk there";
        }

        if (drive.Type is DriveType.Removable or DriveType.CDRom)
        {
            return $"{target} is on a removable drive, and the engine would stop the moment it was unplugged";
        }

        if (drive.Type is not DriveType.Fixed)
        {
            return $"{target} is not on a drive this machine has";
        }

        if (drive.FreeBytes is { } free && free < size + Margin(size))
        {
            return $"{target} has {EngineRemoval.Spell(free)} free, and the disk needs "
                + $"{EngineRemoval.Spell(size + Margin(size))} with room to grow";
        }

        return null;
    }

    /// <summary>Move the disk.</summary>
    /// <param name="target">The folder to move it to; checked first with <see cref="Refusal"/>.</param>
    /// <param name="wslVersion">
    /// The installed WSL's version, such as <c>2.6.1.0</c>, or <see langword="null"/> where unknown,
    /// which tries <c>--manage --move</c>.
    /// </param>
    /// <returns>What was done, and whether it worked.</returns>
    /// <param name="progress">
    /// Told each line as it happens, and how the wait and the copy are going in between, so a move
    /// that takes minutes is not a bar with nothing under it. Null where nobody watches.
    /// </param>
    public EngineMoveReport Move(string target, string? wslVersion, Action<string>? progress = null)
    {
        _progress = progress;
        var lines = new List<string>();
        var name = _paths.DistributionName;
        var from = _paths.DistributionDirectory;
        var refusal = Refusal(target, EngineRemoval.DiskBytes(_paths));
        if (refusal is not null)
        {
            Note(lines, $"not moved: {refusal}");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        _progress?.Invoke($"terminating {name}");
        _wsl.Run(WslBudget.Work, "--terminate", name);
        if (!WaitForRelease(lines))
        {
            return new EngineMoveReport(lines, Succeeded: false);
        }

        Note(lines, $"moving {name} from {from} to {target}");
        _progress?.Invoke(
            "WSL is copying the disk now and reports nothing until it is done; a large disk takes minutes");

        return CanMove(wslVersion) ? ByManage(name, target, lines) : ByExport(name, target, lines);
    }

    private Action<string>? _progress;

    /// <summary>Keep a line for the report and say it to whoever is watching.</summary>
    private void Note(List<string> lines, string line)
    {
        lines.Add(line);
        _progress?.Invoke(line);
    }

    /// <summary>How often the wait says how long it has waited so far.</summary>
    public static readonly TimeSpan ReleaseTell = TimeSpan.FromSeconds(10);

    /// <summary>Wait until WSL has let go of the disk, which it does a minute after the terminate.</summary>
    /// <param name="lines">Where the wait is said, when there was one.</param>
    /// <returns>Whether the disk is free to move.</returns>
    private bool WaitForRelease(List<string> lines)
    {
        var disk = _paths.VirtualDisk;
        var waited = TimeSpan.Zero;
        while (!_diskFree(disk))
        {
            if (waited >= ReleaseBudget)
            {
                Note(lines, $"WSL still held {disk} after {Seconds(waited)}; nothing was moved, so the disk is where it was");
                return false;
            }

            if (waited == TimeSpan.Zero)
            {
                _progress?.Invoke("waiting for WSL to let go of the disk, which takes about a minute");
            }
            else if (waited.Ticks % ReleaseTell.Ticks == 0)
            {
                _progress?.Invoke($"still waiting for WSL to let go of the disk ({Seconds(waited)})");
            }

            _pause(ReleasePoll);
            waited += ReleasePoll;
        }

        if (waited > TimeSpan.Zero)
        {
            Note(lines, $"waited {Seconds(waited)} for WSL to let go of the disk");
        }

        return true;
    }

    private static string Seconds(TimeSpan span) =>
        $"{((int)span.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture)} s";

    /// <summary>Whether the file opens with nobody else sharing it; an absent file is free.</summary>
    private static bool NothingHolds(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether this WSL has <c>--manage --move</c>.</summary>
    /// <param name="wslVersion">Its version, or <see langword="null"/> where unknown.</param>
    /// <returns>True where it does or might.</returns>
    internal static bool CanMove(string? wslVersion) =>
        wslVersion is null || !Version.TryParse(wslVersion, out var version) || version >= FirstWithMove;

    private EngineMoveReport ByManage(string name, string target, List<string> lines)
    {
        var moved = _wsl.Run(Budget, "--manage", name, "--move", target);
        if (!moved.Succeeded)
        {
            Note(lines, $"WSL refused the move: {moved.Detail()}");
            Note(lines, "nothing was moved, so the disk is where it was");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        Note(lines, $"moved; WSL now keeps {name} in {target}");
        return new EngineMoveReport(lines, Succeeded: true);
    }

    private EngineMoveReport ByExport(string name, string target, List<string> lines)
    {
        var disk = Path.Combine(target, "ext4.vhdx");
        try
        {
            Directory.CreateDirectory(target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Note(lines, $"could not create {target}: {exception.Message}");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        var exported = _wsl.Run(Budget, "--export", name, disk, "--vhd");
        if (!exported.Succeeded)
        {
            Note(lines, $"could not copy the disk to {target}: {exported.Detail()}");
            Note(lines, "nothing was unregistered, so the engine is as it was");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        Note(lines, $"copied the disk to {disk}");

        var unregistered = _wsl.Run(WslBudget.Work, "--unregister", name);
        if (!unregistered.Succeeded)
        {
            Note(lines, $"could not unregister {name}: {unregistered.Detail()}");
            Note(lines, $"the engine still runs from its old disk; the copy in {target} can be deleted");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        var imported = _wsl.Run(Budget, "--import-in-place", name, disk);
        if (!imported.Succeeded)
        {
            Note(lines, $"could not register the copy: {imported.Detail()}");
            Note(lines, $"the disk is safe in {disk}; register it with: wsl --import-in-place {name} \"{disk}\"");
            return new EngineMoveReport(lines, Succeeded: false);
        }

        Note(lines, $"moved; WSL now keeps {name} in {target}");
        return new EngineMoveReport(lines, Succeeded: true);
    }

    private static string Normal(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static MoveTargetDrive DriveOf(string target)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(target) ?? target);
            return new MoveTargetDrive(drive.DriveType, drive.IsReady ? drive.AvailableFreeSpace : null);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException
            or UnauthorizedAccessException)
        {
            return new MoveTargetDrive(DriveType.Unknown, null);
        }
    }
}
