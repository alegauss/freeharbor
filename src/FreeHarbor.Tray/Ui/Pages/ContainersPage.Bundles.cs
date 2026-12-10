using System.Windows;
using FreeHarbor.Core.Agent;
using FreeHarbor.Core.Api;
using FreeHarbor.Core.Bundles;

namespace FreeHarbor.Tray.Ui.Pages;

/// <summary>Export and import a compose project as one file (DD369).</summary>
/// <remarks>
/// Its own file so the page's list and detail code stay as they were; the bundle itself, and every
/// sentence said around it, live in <see cref="ProjectBundle"/> and <see cref="BundleWords"/>.
/// </remarks>
internal partial class ContainersPage
{
    /// <summary>The export or import in flight, which Cancel ends; one at a time.</summary>
    private CancellationTokenSource? _bundle;

    private void CancelBundleClicked(object sender, RoutedEventArgs e) => _bundle?.Cancel();

    /// <summary>Plan, ask, then write the bundle, off the thread that draws.</summary>
    private async void ExportProject(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ContainerRow { Project: { } project } head } || _bundle is not null)
        {
            return;
        }

        var files = (head.ConfigFiles ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (files.Length == 0)
        {
            Say(ExportStatus, ExportSaid, "Compose recorded no file for this project, so there is nothing to read.");
            return;
        }

        var folder = System.IO.Directory.Exists(head.WorkingDir) ? head.WorkingDir! : System.IO.Path.GetDirectoryName(files[0])!;
        Say(ExportStatus, ExportSaid, $"Reading {project} through compose…");
        BundlePlan? plan;
        string? failure;
        try
        {
            var images = await _api.ImagesAsync().ConfigureAwait(true);
            (plan, failure) = await Task.Run(() => ProjectBundle.Plan(
                new BundledComposeCli(), folder, files, ProjectBundle.Holder(images))).ConfigureAwait(true);
        }
        catch (DockerApiException refused)
        {
            (plan, failure) = (null, refused.Detail ?? refused.Message);
        }

        if (plan is null || plan.Missing.Count > 0)
        {
            Say(ExportStatus, ExportSaid, plan is null ? failure! : BundleWords.Missing(plan.Missing));
            return;
        }

        var owner = Window.GetWindow(this);
        if (System.Windows.MessageBox.Show(owner, BundleWords.ExportQuestion(plan), $"Export {project}",
                MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.OK) is not MessageBoxResult.OK)
        {
            ExportStatus.Visibility = Visibility.Collapsed;
            return;
        }

        var withEnv = plan.EnvFile is not null
            && System.Windows.MessageBox.Show(owner, BundleWords.EnvQuestion, $"Export {project}",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) is MessageBoxResult.Yes;

        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Title = $"Export {project}",
            FileName = project + ".zip",
            Filter = BundleWords.FileTypes,
            DefaultExt = ".zip",
            AddExtension = true,
        };
        if (picker.ShowDialog(owner) is not true)
        {
            ExportStatus.Visibility = Visibility.Collapsed;
            return;
        }

        var file = picker.FileName;
        await RunBundleAsync(ExportStatus, ExportSaid, CancelExport, $"Saving {project}'s images…", async token =>
        {
            await ProjectBundle.WriteAsync(plan, withEnv, file,
                (names, target, t) => ImageArchive.SaveAsync(n => _api.SaveImagesAsync(names, n), target, null, t),
                token).ConfigureAwait(false);
            return BundleWords.Exported(project, file, new System.IO.FileInfo(file).Length);
        }).ConfigureAwait(true);
    }

    /// <summary>Open a bundle, unpack it where somebody picks, load its images, and offer Start.</summary>
    private async void ImportProjectClicked(object sender, RoutedEventArgs e)
    {
        if (_bundle is not null)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var open = new Microsoft.Win32.OpenFileDialog { Title = "Import a project bundle", Filter = BundleWords.FileTypes };
        if (open.ShowDialog(owner) is not true)
        {
            return;
        }

        BundleManifest manifest;
        try
        {
            manifest = ProjectBundle.ReadManifest(open.FileName);
        }
        catch (Exception exception) when (exception is System.IO.InvalidDataException or System.IO.IOException
            or UnauthorizedAccessException)
        {
            Say(ImportSaid, ImportSaid, $"{System.IO.Path.GetFileName(open.FileName)} cannot be imported: {exception.Message}");
            return;
        }

        var place = new Microsoft.Win32.OpenFolderDialog { Title = $"Unpack {manifest.Project}'s compose file into" };
        if (place.ShowDialog(owner) is not true)
        {
            return;
        }

        var file = open.FileName;
        var folder = place.FolderName;
        (BundleManifest Manifest, ImagesLoaded Loaded)? imported = null;
        await RunBundleAsync(ImportSaid, ImportSaid, CancelImport, $"Loading {manifest.Project}'s images…", async token =>
        {
            imported = await ProjectBundle.ImportAsync(file, folder,
                (archive, t) => ImageArchive.LoadAsync(_api.LoadImagesAsync, archive, null, t), token)
                .ConfigureAwait(false);
            return $"Imported {manifest.Project} into {folder}.";
        }).ConfigureAwait(true);

        if (imported is not { } done
            || System.Windows.MessageBox.Show(owner, BundleWords.Imported(done.Manifest, done.Loaded, folder),
                $"Import {manifest.Project}", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.Yes) is not MessageBoxResult.Yes)
        {
            return;
        }

        await RunBundleAsync(ImportSaid, ImportSaid, null, $"Starting {manifest.Project}…", _ =>
        {
            var started = new BundledComposeCli().Run(folder, ProjectBundle.StartArguments(folder));
            return Task.FromResult(BundleWords.Started(manifest.Project, started.Succeeded, started.Failure ?? started.Output));
        }).ConfigureAwait(true);
    }

    /// <summary>Run one bundle step with its line and Cancel showing, and say how it ended.</summary>
    private async Task RunBundleAsync(
        FrameworkElement status, System.Windows.Controls.TextBlock said, FrameworkElement? cancel, string working,
        Func<CancellationToken, Task<string>> work)
    {
        using var running = new CancellationTokenSource();
        _bundle = running;
        ImportProject.IsEnabled = false;
        Say(status, said, working);
        if (cancel is not null)
        {
            cancel.Visibility = Visibility.Visible;
        }

        try
        {
            said.Text = await Task.Run(() => work(running.Token), running.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            said.Text = "Cancelled; nothing half-written was kept.";
        }
        catch (DockerApiException refused)
        {
            said.Text = refused.Detail ?? refused.Message;
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException
            or System.IO.InvalidDataException or InvalidOperationException)
        {
            said.Text = exception.Message;
        }
        finally
        {
            _bundle = null;
            ImportProject.IsEnabled = true;
            if (cancel is not null)
            {
                cancel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private static void Say(FrameworkElement status, System.Windows.Controls.TextBlock said, string text)
    {
        said.Text = text;
        status.Visibility = Visibility.Visible;
        said.Visibility = Visibility.Visible;
    }
}
