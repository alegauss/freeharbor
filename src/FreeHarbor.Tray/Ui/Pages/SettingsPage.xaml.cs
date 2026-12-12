using System.Windows;

namespace FreeHarbor.Tray.Ui.Pages;

/// <summary>
/// What the user prefers: today, where edits to details are saved (DD301).
/// </summary>
/// <remarks>
/// It reads and writes the window's own memory (DD39), so a choice made here is the one the edit
/// dialog opens on next, and a project that saved somewhere else there shows up here.
/// </remarks>
internal partial class SettingsPage : System.Windows.Controls.UserControl
{
    private readonly WindowRecall _recall;
    private readonly Core.Engine.IEngineInterlude _interlude;
    private bool _drawing;

    /// <summary>Construct the page over the window's memory.</summary>
    /// <param name="recall">Where the preference is kept.</param>
    /// <param name="interlude">
    /// How a disk move tells the tray it is taking the engine down, and puts it back (DD365).
    /// </param>
    internal SettingsPage(WindowRecall recall, Core.Engine.IEngineInterlude interlude)
    {
        ArgumentNullException.ThrowIfNull(recall);
        ArgumentNullException.ThrowIfNull(interlude);
        InitializeComponent();
        _recall = recall;
        _interlude = interlude;
        ReadOrder.ItemsSource = SavePreference.ReadOrder
            .Select((source, index) => $"{(index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}. {source}")
            .ToList();

        // Once now, for the pane and the accent bar, and again when loaded: the highlight brush is in
        // the window's Fluent resources, which a page has no way to reach before it is in a window.
        SelectPage(Page);
        Loaded += (_, _) => SelectPage(Page);
    }

    /// <summary>The sections the sidebar names, in its order.</summary>
    internal static IReadOnlyList<string> Pages { get; } = ["Details", "Engine"];

    /// <summary>The section on screen; kept across visits, like the window's own destination.</summary>
    internal string Page { get; private set; } = "Details";

    private void NavChosen(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string page })
        {
            SelectPage(page);
        }
    }

    /// <summary>Show one section and mark it in the sidebar, as claude-tray's settings do.</summary>
    /// <param name="page">One of <see cref="Pages"/>; anything else shows the first.</param>
    internal void SelectPage(string page)
    {
        Page = Pages.Contains(page) ? page : Pages[0];
        var details = Page == "Details";

        DetailsPane.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        EnginePane.Visibility = details ? Visibility.Collapsed : Visibility.Visible;
        AccentDetails.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        AccentEngine.Visibility = details ? Visibility.Collapsed : Visibility.Visible;

        var selected = TryFindResource("SubtleFillColorSecondaryBrush") as System.Windows.Media.Brush
            ?? System.Windows.Media.Brushes.Transparent;
        var clear = System.Windows.Media.Brushes.Transparent;
        NavDetails.Background = details ? selected : clear;
        NavEngine.Background = details ? clear : selected;
    }

    /// <summary>Draw what is remembered now: an edit dialog may have changed it since the last visit.</summary>
    internal void Refresh()
    {
        var preference = _recall.SavePreference;

        // The radio buttons are set from the store, and setting one raises Checked; this keeps that
        // from being read as the user choosing it and written straight back.
        _drawing = true;
        (preference.Default switch
        {
            SaveDestination.ProjectFile => ToProjectFile,
            SaveDestination.ComposeFile => ToComposeFile,
            _ => ToFreeHarbor,
        }).IsChecked = true;
        _drawing = false;

        var overrides = preference.Projects
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new KeyValuePair<string, string>(pair.Key, SavePreference.Name(pair.Value)))
            .ToList();
        Overrides.ItemsSource = overrides;
        NoOverrides.Visibility = overrides.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        OverridesTable.Visibility = overrides.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        DrawDisk();
        _ = DrawWslAsync();
    }

    private bool _readingWsl;
    private bool _updatingWsl;

    /// <summary>The installed WSL against the newest release (DD378).</summary>
    /// <remarks>
    /// Off the thread that draws: <c>wsl --version</c> is a subprocess, and on a day GitHub is asked
    /// that is a request too. The answer is cached for a day by <see cref="Core.Releases.WslRelease"/>,
    /// so a visit costs one subprocess and usually no request.
    /// </remarks>
    private async Task DrawWslAsync()
    {
        if (_readingWsl || _updatingWsl)
        {
            return;
        }

        _readingWsl = true;
        try
        {
            var release = new Core.Releases.WslRelease(new Core.Engine.EnginePaths().WslRelease);
            var installed = await Task.Run(Cli.EngineCommand.InstalledWslVersion).ConfigureAwait(true);
            var latest = await release.LatestAsync().ConfigureAwait(true);
            var currency = Core.Releases.WslRelease.Compare(installed, latest);

            WslInstalled.Text = Core.Releases.WslRelease.Parse(installed) is { } mine
                ? $"WSL {mine.ToString(3)}"
                : "WSL";
            WslTag.Text = currency switch
            {
                Core.Releases.WslCurrency.Outdated => "update available",
                Core.Releases.WslCurrency.Current => "up to date",
                _ => "",
            };
            WslTag.Visibility = WslTag.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            WslSaid.Text = Core.Releases.WslRelease.Describe(installed, latest);

            // Offered where it is known to help, and where it could not be known: a wsl --update on a
            // current WSL says so and changes nothing.
            UpdateWslButton.Visibility = currency is Core.Releases.WslCurrency.Current
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        finally
        {
            _readingWsl = false;
        }
    }

    /// <summary>Run <c>wsl --update</c>, once asked (DD378).</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="e">Unused.</param>
    /// <remarks>
    /// The update stops every distribution, so the tray is told the stop is wanted and the engine is
    /// put back afterwards, the way the disk move does it (DD365). Windows may ask for administrator
    /// rights, and that prompt is WSL's own.
    /// </remarks>
    private async void UpdateWsl(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(
            Window.GetWindow(this),
            "WSL updates from Microsoft, which stops every WSL distribution, the engine and its containers "
            + "included. Windows may ask for administrator rights. The engine starts again when it is done."
            + "\n\nUpdate WSL now?",
            "Update WSL",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No);
        if (answer is not System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        _updatingWsl = true;
        UpdateWslButton.IsEnabled = false;
        WslProgress.Visibility = Visibility.Visible;
        WslUpdateSaid.Visibility = Visibility.Visible;
        WslUpdateSaid.Text = "Stopping the engine…";

        _interlude.Expected();
        Core.Engine.WslResult? result = null;
        try
        {
            result = await Task.Run(() =>
            {
                Cli.EngineCommand.StopForRemoval();

                // The step that can sit for minutes, behind a UAC prompt, so it is named as itself
                // and not left under "Stopping".
                Dispatcher.BeginInvoke(() => WslUpdateSaid.Text = WslInstallingText);
                return new Core.Engine.Wsl().Run(WslUpdateBudget, "--update");
            }).ConfigureAwait(true);

            WslUpdateSaid.Text = WslUpdateOutcome(result);
        }
        catch (Exception failure) when (failure is System.IO.IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            // A handler on the UI thread that throws takes the tray with it; the ending below says
            // the update did not happen, which is what is known.
        }
        finally
        {
            // On every ending: the window stopped the engine, so the window puts it back (DD213).
            _interlude.StartAgain();
        }

        // The start is the tray's and returns at once, so "starting again" is only true until the
        // engine answers; the page waits for that and says where things ended up.
        var back = await EngineAnswersAsync(EngineBackBudget).ConfigureAwait(true);
        WslUpdateSaid.Text = WslUpdateEnding(result, back);
        WslProgress.Visibility = Visibility.Collapsed;
        UpdateWslButton.IsEnabled = true;
        _updatingWsl = false;
        _ = DrawWslAsync();
    }

    /// <summary>What the page says while <c>wsl --update</c> runs.</summary>
    internal const string WslInstallingText =
        "Installing the WSL update. Windows may ask for administrator rights.";

    /// <summary>How long the page waits for the engine to answer after an update.</summary>
    internal static readonly TimeSpan EngineBackBudget = TimeSpan.FromMinutes(2);

    /// <summary>Ask the engine until it answers or the budget runs out.</summary>
    /// <param name="budget">How long to keep asking.</param>
    /// <returns><see langword="true"/> once it answered.</returns>
    private static async Task<bool> EngineAnswersAsync(TimeSpan budget)
    {
        var deadline = DateTimeOffset.UtcNow + budget;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if ((await Core.Engine.EnginePing.AskAsync().ConfigureAwait(true)).Answered)
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
        }

        return false;
    }

    /// <summary>The last word on an update, once the engine answered or did not (DD378).</summary>
    /// <param name="result">What <c>wsl --update</c> did, or null where the stop before it threw.</param>
    /// <param name="engineBack">Whether the engine answered again.</param>
    /// <returns>One or two sentences.</returns>
    internal static string WslUpdateEnding(Core.Engine.WslResult? result, bool engineBack)
    {
        var engine = engineBack
            ? "The engine is running again."
            : $"The engine has not answered after {EngineBackBudget.TotalMinutes:0} minutes; the Engine page shows what it is doing.";
        if (result is null)
        {
            return $"WSL was not updated. {engine}";
        }

        var said = WhatWslSaid(result);
        if (result.TimedOut)
        {
            return $"wsl --update did not finish within {WslUpdateBudget.TotalMinutes:0} minutes. {engine}";
        }

        return result.ExitCode == 0
            ? $"WSL updated. {engine}{said}"
            : $"WSL was not updated (exit {result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}). {engine}{said}";
    }

    private static string WhatWslSaid(Core.Engine.WslResult result)
    {
        var last = result.Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        return string.IsNullOrEmpty(last) ? "" : $" WSL said: {last}";
    }

    /// <summary>How long <c>wsl --update</c> may take: a download of a few hundred MB and an install.</summary>
    internal static readonly TimeSpan WslUpdateBudget = TimeSpan.FromMinutes(10);

    /// <summary>What to say once <c>wsl --update</c> returned (DD378).</summary>
    /// <param name="result">What it did.</param>
    /// <returns>One or two sentences, with WSL's own last line where it wrote one.</returns>
    internal static string WslUpdateOutcome(Core.Engine.WslResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var said = WhatWslSaid(result);

        if (result.TimedOut)
        {
            return $"wsl --update did not finish within {WslUpdateBudget.TotalMinutes:0} minutes. Starting the engine again.";
        }

        return result.ExitCode == 0
            ? $"WSL updated. Starting the engine again.{said}"
            : $"WSL was not updated (exit {result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}). Starting the engine again.{said}";
    }

    /// <summary>Where WSL says the disk is, and how large its folder is (DD365).</summary>
    private void DrawDisk()
    {
        var paths = new Core.Engine.EnginePaths();
        var registered = paths.DistributionRegistered;
        DiskPath.Text = paths.VirtualDisk;
        DiskSize.Text = !registered
            ? "No engine is installed yet"
            : Core.Engine.EngineRemoval.DiskBytes(paths) is { } bytes
                ? Core.Engine.MachineReport.Size(bytes)
                : "Size unread";
        MoveDiskButton.IsEnabled = registered;
    }

    /// <summary>Move the disk to a folder the user picks, once they have confirmed it (DD365).</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="e">Unused.</param>
    /// <remarks>
    /// The target is checked before anything is asked or stopped, so a drive that cannot take the
    /// disk costs a sentence and not the running containers. The tray is told the stop is wanted, as
    /// the Engine page's check tells it (DD210), and starts the engine again once the disk has moved:
    /// the window interrupted somebody, so the window puts things back (DD213).
    /// </remarks>
    private async void MoveTheDisk(object sender, RoutedEventArgs e)
    {
        var paths = new Core.Engine.EnginePaths();
        var picker = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Move the engine disk to",
        };
        if (picker.ShowDialog(Window.GetWindow(this)) is not true)
        {
            return;
        }

        var target = picker.FolderName;
        var move = Cli.EngineCommand.NewMove(paths);
        var bytes = Core.Engine.EngineRemoval.DiskBytes(paths);
        MoveSaid.Visibility = Visibility.Visible;
        if (move.Refusal(target, bytes) is { } refusal)
        {
            MoveSaid.Text = $"Not moved: {refusal}.";
            return;
        }

        var size = bytes is { } known ? $" ({Core.Engine.MachineReport.Size(known)})" : "";
        var answer = System.Windows.MessageBox.Show(
            Window.GetWindow(this),
            $"The engine stops, its disk{size} moves to {target}, and it starts again from there. "
            + "Every image, container and volume moves with it. A large disk takes minutes.\n\nMove the disk?",
            "Move the engine disk",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Question,
            System.Windows.MessageBoxResult.No);
        if (answer is not System.Windows.MessageBoxResult.Yes)
        {
            MoveSaid.Visibility = Visibility.Collapsed;
            return;
        }

        MoveDiskButton.IsEnabled = false;
        MoveProgress.Visibility = Visibility.Visible;
        MoveLog.Text = "";
        MoveLogBox.Visibility = Visibility.Visible;

        var log = new System.Text.StringBuilder();
        void Log(string line) => Dispatcher.BeginInvoke(() =>
        {
            log.Append(DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))
                .Append("  ").AppendLine(line);
            MoveLog.Text = log.ToString().TrimEnd();
        });

        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Tick() => MoveSaid.Text =
            $"Moving the disk, {MoveElapsed(clock.Elapsed)} so far. The engine is stopped until this finishes.";
        var ticker = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        ticker.Tick += (_, _) => Tick();
        Tick();
        ticker.Start();

        _interlude.Expected();
        try
        {
            var report = await Task.Run(() =>
            {
                Log("stopping the engine");
                Cli.EngineCommand.StopForRemoval();
                Log("the engine is stopped");
                return move.Move(target, Cli.EngineCommand.InstalledWslVersion(), Log);
            }).ConfigureAwait(true);

            MoveSaid.Text = (report.Succeeded
                    ? $"Moved in {MoveElapsed(clock.Elapsed)}. Starting the engine from its new place."
                    : $"Not moved, after {MoveElapsed(clock.Elapsed)}. Starting the engine again.");
        }
        finally
        {
            ticker.Stop();
            // On every ending, a thrown one included: a refused move left the disk where it was, and
            // a start where nothing is registered is one the tray's own start declines (DD120).
            _interlude.StartAgain();
            MoveProgress.Visibility = Visibility.Collapsed;
            DrawDisk();
        }
    }

    /// <summary>How long a move has run, as minutes and seconds.</summary>
    /// <param name="elapsed">The time so far.</param>
    /// <returns>Such as <c>2:05</c>.</returns>
    internal static string MoveElapsed(TimeSpan elapsed) =>
        $"{((int)elapsed.TotalMinutes).ToString(System.Globalization.CultureInfo.InvariantCulture)}:"
        + elapsed.Seconds.ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    private void DefaultChosen(object sender, RoutedEventArgs e)
    {
        if (_drawing || sender is not FrameworkElement { Tag: string name }
            || !Enum.TryParse<SaveDestination>(name, out var destination))
        {
            return;
        }

        // A project that had chosen what is now the default no longer departs from it.
        var preference = _recall.SavePreference with { Default = destination };
        foreach (var same in preference.Projects.Where(pair => pair.Value == destination).Select(pair => pair.Key).ToList())
        {
            preference = preference.Follow(same);
        }

        _recall.RememberSavePreference(preference);
        Refresh();
    }

    /// <summary>Take the engine off this machine, once asked twice (DD317).</summary>
    /// <param name="sender">Unused.</param>
    /// <param name="e">Unused.</param>
    /// <remarks>
    /// The same stop and the same <see cref="Core.Engine.EngineRemoval"/> the verb runs, off the
    /// thread that draws. What it printed is shown under the button, because the space that came
    /// back and a folder WSL still held are both things the reader acts on.
    /// </remarks>
    private async void RemoveTheEngine(object sender, RoutedEventArgs e)
    {
        var paths = new Core.Engine.EnginePaths();
        var answer = System.Windows.MessageBox.Show(
            Window.GetWindow(this),
            Core.Engine.EngineRemoval.Confirmation(Core.Engine.EngineRemoval.DiskBytes(paths)),
            "Remove the engine",
            System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning,
            System.Windows.MessageBoxResult.No);

        if (answer is not System.Windows.MessageBoxResult.Yes)
        {
            return;
        }

        RemoveEngineButton.IsEnabled = false;
        RemovalSaid.Visibility = Visibility.Visible;
        RemovalSaid.Text = "Stopping the engine and removing it…";
        try
        {
            var removal = await Task.Run(() =>
            {
                Cli.EngineCommand.StopForRemoval();
                return new Core.Engine.EngineRemoval(new Core.Engine.Wsl(), paths).Remove(all: false);
            }).ConfigureAwait(true);

            RemovalSaid.Text = string.Join(Environment.NewLine, removal.Lines);
        }
        finally
        {
            RemoveEngineButton.IsEnabled = true;
        }
    }

    private void FollowDefault(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string key })
        {
            _recall.RememberSavePreference(_recall.SavePreference.Follow(key));
            Refresh();
        }
    }
}
