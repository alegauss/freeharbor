using FreeHarbor.Core.Engine;
using Xunit;

namespace FreeHarbor.Preflight.Tests;

/// <summary>Moving the engine disk to another drive (DD365).</summary>
/// <remarks>
/// Driven against a fake <c>wsl.exe</c>: a real move takes the engine down and copies its whole
/// disk, which is not something a test run may do to the machine it runs on.
/// </remarks>
public sealed class EngineMoveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fh-move-{Guid.NewGuid():N}");
    private readonly string _target;

    public EngineMoveTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "distro"));
        File.WriteAllBytes(Path.Combine(_root, "distro", "ext4.vhdx"), new byte[1024]);
        _target = Path.Combine(_root + "-target", "engine");
    }

    public void Dispose()
    {
        foreach (var folder in new[] { _root, _root + "-target" })
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static MoveTargetDrive Roomy(string _) => new(DriveType.Fixed, 500L << 30);

    private EngineMove Move(FakeWsl wsl, Func<string, MoveTargetDrive>? drive = null) =>
        new(wsl, new EnginePaths(_root), drive ?? Roomy);

    [Fact]
    public void A_wsl_with_manage_move_moves_in_one_step_after_terminating()
    {
        var wsl = new FakeWsl();

        var report = Move(wsl).Move(_target, "2.6.1.0");

        Assert.True(report.Succeeded);
        Assert.Equal(["--terminate", "--manage"], wsl.Invocations.Select(argv => argv[0]));
        Assert.Equal(["--manage", "freeharbor", "--move", _target], wsl.Invocations[1]);
        Assert.Equal(EngineMove.Budget, wsl.Budgets[1]);
    }

    [Fact]
    public void An_older_wsl_copies_before_it_unregisters()
    {
        // The export is a copy, so the unregister that deletes the original comes after the copy
        // exists. The other order is a failure in the middle that loses the engine.
        var wsl = new FakeWsl();

        var report = Move(wsl).Move(_target, "2.2.4.0");

        Assert.True(report.Succeeded);
        Assert.Equal(
            ["--terminate", "--export", "--unregister", "--import-in-place"],
            wsl.Invocations.Select(argv => argv[0]));
        var disk = Path.Combine(_target, "ext4.vhdx");
        Assert.Equal(["--export", "freeharbor", disk, "--vhd"], wsl.Invocations[1]);
        Assert.Equal(["--import-in-place", "freeharbor", disk], wsl.Invocations[3]);
    }

    [Fact]
    public void A_failed_copy_unregisters_nothing()
    {
        var wsl = new FakeWsl();
        wsl.Answer(0).Answer(1, "Wsl/E_DISK_FULL");

        var report = Move(wsl).Move(_target, "2.2.4.0");

        Assert.False(report.Succeeded);
        Assert.DoesNotContain(wsl.Invocations, argv => argv[0] == "--unregister");
        Assert.Contains("nothing was unregistered, so the engine is as it was", report.Lines);
    }

    [Fact]
    public void A_failed_import_says_where_the_disk_is_and_how_to_register_it()
    {
        var wsl = new FakeWsl();
        wsl.Answer(0).Answer(0).Answer(0).Answer(1, "Wsl/E_ACCESSDENIED");

        var report = Move(wsl).Move(_target, "2.2.4.0");

        Assert.False(report.Succeeded);
        Assert.Contains(report.Lines, line => line.Contains("wsl --import-in-place freeharbor", StringComparison.Ordinal));
    }

    [Fact]
    public void A_refused_manage_move_leaves_the_disk_where_it_was()
    {
        var wsl = new FakeWsl();
        wsl.Answer(0).Answer(1, "Wsl/E_INVALIDARG");

        var report = Move(wsl).Move(_target, null);

        Assert.False(report.Succeeded);
        Assert.Contains("nothing was moved, so the disk is where it was", report.Lines);
    }

    [Fact]
    public void The_move_waits_for_wsl_to_let_go_of_the_disk_after_the_terminate()
    {
        // WSL keeps the disk attached for a minute after --terminate; a move asked for inside that
        // minute was refused with ERROR_SHARING_VIOLATION.
        var wsl = new FakeWsl();
        var held = 3;
        var slept = new List<TimeSpan>();
        var move = new EngineMove(wsl, new EnginePaths(_root), Roomy,
            diskFree: _ => wsl.Invocations.Count > 0 && --held < 0, pause: slept.Add);

        var report = move.Move(_target, "2.6.1.0");

        Assert.True(report.Succeeded);
        Assert.Equal(3, slept.Count);
        Assert.Equal(["--terminate", "--manage"], wsl.Invocations.Select(argv => argv[0]));
        Assert.Contains("waited 3 s for WSL to let go of the disk", report.Lines);
    }

    [Fact]
    public void A_watched_move_says_each_step_as_it_happens()
    {
        var wsl = new FakeWsl();
        var held = 25;
        var said = new List<string>();
        var move = new EngineMove(wsl, new EnginePaths(_root), Roomy,
            diskFree: _ => --held < 0, pause: _ => { });

        var report = move.Move(_target, "2.6.1.0", said.Add);

        Assert.True(report.Succeeded);
        Assert.All(report.Lines, line => Assert.Contains(line, said));
        Assert.Equal("terminating freeharbor", said[0]);
        Assert.StartsWith("waiting for WSL", said[1], StringComparison.Ordinal);
        Assert.Contains("still waiting for WSL to let go of the disk (10 s)", said);
        Assert.Contains("still waiting for WSL to let go of the disk (20 s)", said);
        Assert.Contains(said, line => line.StartsWith("WSL is copying", StringComparison.Ordinal));
        Assert.Equal(report.Lines[^1], said[^1]);
    }

    [Fact]
    public void A_disk_wsl_never_lets_go_of_is_not_moved()
    {
        var wsl = new FakeWsl();
        var move = new EngineMove(wsl, new EnginePaths(_root), Roomy, diskFree: _ => false, pause: _ => { });

        var report = move.Move(_target, "2.6.1.0");

        Assert.False(report.Succeeded);
        Assert.Equal(["--terminate"], wsl.Invocations.Select(argv => argv[0]));
        Assert.Contains(report.Lines, line => line.StartsWith("WSL still held", StringComparison.Ordinal)
            && line.EndsWith("nothing was moved, so the disk is where it was", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("2.3.24.0", true)]
    [InlineData("2.6.1.0", true)]
    [InlineData("2.2.4.0", false)]
    [InlineData("1.2.5.0", false)]
    [InlineData(null, true)]
    [InlineData("not a version", true)]
    public void Manage_move_is_used_from_wsl_2_3(string? version, bool expected) =>
        Assert.Equal(expected, EngineMove.CanMove(version));

    [Fact]
    public void A_refused_target_stops_before_wsl_is_asked_anything()
    {
        var wsl = new FakeWsl();

        var report = Move(wsl, _ => new MoveTargetDrive(DriveType.Removable, 500L << 30))
            .Move(_target, "2.6.1.0");

        Assert.False(report.Succeeded);
        Assert.Empty(wsl.Invocations);
        Assert.StartsWith("not moved:", report.Lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public void The_target_checks_name_what_is_wrong_with_it()
    {
        var move = Move(new FakeWsl());

        Assert.Contains("not a full path", move.Refusal("engine", 1024), StringComparison.Ordinal);
        Assert.Contains("network path", move.Refusal(@"\\server\share\engine", 1024), StringComparison.Ordinal);
        Assert.Contains("already in", move.Refusal(Path.Combine(_root, "distro"), 1024), StringComparison.Ordinal);
        Assert.Contains("inside the folder", move.Refusal(Path.Combine(_root, "distro", "sub"), 1024),
            StringComparison.Ordinal);
        Assert.Null(move.Refusal(_target, 1024));
    }

    [Fact]
    public void The_store_copy_refuses_a_folder_it_sees_through_its_package()
    {
        var local = Path.Combine(_root + "-target", "Local");
        var store = new EngineMove(new FakeWsl(), new EnginePaths(_root), Roomy, virtualised: local);

        Assert.Contains("Store copy",
            store.Refusal(Path.Combine(local, "Engine"), 1024), StringComparison.Ordinal);
        Assert.Null(store.Refusal(_target, 1024));
    }

    [Fact]
    public void A_folder_holding_another_disk_is_refused()
    {
        Directory.CreateDirectory(_target);
        File.WriteAllBytes(Path.Combine(_target, "ext4.vhdx"), [0]);

        Assert.Contains("already holds an ext4.vhdx",
            Move(new FakeWsl()).Refusal(_target, 1024), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DriveType.Network, "network drive")]
    [InlineData(DriveType.Removable, "removable drive")]
    [InlineData(DriveType.NoRootDirectory, "not on a drive")]
    public void A_drive_wsl_cannot_keep_a_disk_on_is_refused(DriveType type, string said) =>
        Assert.Contains(said,
            Move(new FakeWsl(), _ => new MoveTargetDrive(type, 500L << 30)).Refusal(_target, 1024),
            StringComparison.Ordinal);

    [Fact]
    public void A_drive_without_room_for_the_disk_and_its_margin_is_refused()
    {
        const long Disk = 40L << 30;
        var tight = Move(new FakeWsl(), _ => new MoveTargetDrive(DriveType.Fixed, Disk + (1L << 30)));
        var roomy = Move(new FakeWsl(), _ => new MoveTargetDrive(DriveType.Fixed, Disk + EngineMove.Margin(Disk)));

        Assert.Contains("free", tight.Refusal(_target, Disk), StringComparison.Ordinal);
        Assert.Null(roomy.Refusal(_target, Disk));
        Assert.Equal(4L << 30, EngineMove.Margin(Disk));
        Assert.Equal(2L << 30, EngineMove.Margin(1L << 30));
    }

    // ---- removal follows the disk -----------------------------------------------------------------

    [Fact]
    public void Removal_deletes_the_folder_a_moved_disk_was_in_where_nothing_else_is_there()
    {
        Directory.CreateDirectory(_target);
        var paths = new EnginePaths(_root, EnginePaths.CurrentDistribution, _ => _target);

        var report = new EngineRemoval(new FakeWsl(), paths, _ => { }).Remove(all: false);

        Assert.True(report.Succeeded);
        Assert.False(Directory.Exists(_target));
        Assert.Contains($"deleted {_target}", report.Lines);
    }

    [Fact]
    public void Removal_leaves_a_moved_folder_holding_somebody_elses_files()
    {
        Directory.CreateDirectory(_target);
        File.WriteAllText(Path.Combine(_target, "notes.txt"), "mine");
        var paths = new EnginePaths(_root, EnginePaths.CurrentDistribution, _ => _target);

        var report = new EngineRemoval(new FakeWsl(), paths, _ => { }).Remove(all: false);

        Assert.True(File.Exists(Path.Combine(_target, "notes.txt")));
        Assert.Contains(report.Lines, line => line.StartsWith($"left {_target}", StringComparison.Ordinal));
    }
}
