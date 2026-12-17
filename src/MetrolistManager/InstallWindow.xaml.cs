using System.Globalization;
using MetrolistManager.Core;
using MetrolistManager.Core.Windows;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;

namespace MetrolistManager;

/// <summary>Install, update and repair window. Updates started by Metrolist Desktop run as soon as it opens.</summary>
public sealed partial class InstallWindow : Window
{
    private const string UpdateDescription = "Install this update without changing your settings. Metrolist will restart afterward.";

    private readonly ManagerSession session;
    private readonly string actionText;
    private readonly bool installed;
    private readonly bool automatic;
    private CancellationTokenSource? cancellation;
    private bool running;
    private bool complete;
    // Set from the operation's thread as soon as files start changing, so a late Cancel cannot interrupt the swap.
    private volatile bool destructive;

    public InstallWindow(ManagerSession session)
    {
        this.session = session;
        InitializeComponent();
        var options = session.Options;
        installed = options.Installed;
        automatic = options.Command == ManagerCommand.Update;
        string description;
        (actionText, description) = !installed
            ? ("Install", "Install Metrolist Desktop and create its Windows shortcuts.")
            : automatic || session.IsUpgrade
                ? ("Update", UpdateDescription)
                : ("Repair", "Reinstall the app without removing your settings or library.");

        WindowChrome.Apply(this, WindowTitleBar, "Metrolist Desktop " + actionText, 600, 360);
        Heading.Text = "Metrolist Desktop " + session.Target.Version;
        Description.Text = description;
        Destination.Text = options.InstallRoot;
        DesktopShortcut.IsChecked = options.DesktopShortcut;
        LaunchAfter.IsChecked = options.Launch;
        Action.Content = actionText;
        SetInputsEnabled(true);
        AppWindow.Closing += (_, args) => args.Cancel = running;
        if (automatic)
        {
            Root.Loaded += OnRootLoaded;
        }
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= OnRootLoaded;
        await StartAsync();
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (complete)
        {
            Close();
            return;
        }
        if (running)
        {
            if (cancellation is not null && !destructive)
            {
                cancellation.Cancel();
                Action.IsEnabled = false;
                Status.Text = "Canceling...";
            }
            return;
        }
        await StartAsync();
    }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(AppWindow.Id);
        var suggested = NearestExistingDirectory(Destination.Text.Trim());
        if (suggested is not null)
        {
            picker.SuggestedFolder = suggested;
        }
        var result = await picker.PickSingleFolderAsync();
        if (result is not null)
        {
            Destination.Text = result.Path;
        }
    }

    private async Task StartAsync()
    {
        if (running)
        {
            return;
        }
        var root = Destination.Text.Trim();
        if (root.Length == 0)
        {
            await Dialogs.ShowAsync(Content.XamlRoot, "Metrolist Manager", "Choose an installation directory.");
            return;
        }
        running = true;
        destructive = false;
        using var operationCancellation = new CancellationTokenSource();
        cancellation = operationCancellation;
        SetInputsEnabled(false);
        Action.Content = "Cancel";
        Action.IsEnabled = true;
        Progress.IsIndeterminate = true;
        var launch = LaunchAfter.IsChecked == true;
        var options = session.Options with
        {
            InstallRoot = root,
            DesktopShortcut = DesktopShortcut.IsChecked == true,
            DesktopSet = !installed || session.Options.DesktopSet,
            Launch = launch,
        };
        var queue = DispatcherQueue;
        var xamlRoot = Content.XamlRoot;
        Exception? failure = null;
        try
        {
            await Task.Run(() => session.RunAsync(options, progress =>
            {
                if (progress.Stage == OperationStage.Installing)
                {
                    destructive = true;
                }
                queue.TryEnqueue(() => ShowProgress(progress));
            }, token => Dialogs.OnUiThread(queue, () => Dialogs.ConfirmAsync(xamlRoot, "Metrolist is still running",
                "Metrolist Desktop did not close within 30 seconds. Force it to close? Unsaved state may be lost.",
                "Force close", token)), operationCancellation.Token));
        }
        catch (Exception error)
        {
            failure = error;
        }
        finally
        {
            running = false;
            cancellation = null;
        }

        if (failure is null)
        {
            complete = true;
            Progress.IsIndeterminate = false;
            Progress.Value = 100;
            Status.Text = launch ? "Metrolist is ready. Right-click its taskbar icon to pin it." : "Metrolist Desktop is ready.";
            Action.Content = "Close";
            Action.IsEnabled = true;
            return;
        }
        Action.Content = actionText;
        Action.IsEnabled = true;
        SetInputsEnabled(true);
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        if (failure is OperationCanceledException && operationCancellation.IsCancellationRequested)
        {
            Status.Text = "Canceled";
            return;
        }
        ManagerLog.Write($"{actionText} failed: {failure}");
        Status.Text = actionText + " failed";
        await Dialogs.ShowAsync(xamlRoot, actionText + " failed", failure.Message);
    }

    private void ShowProgress(OperationEvent progress)
    {
        if (complete)
        {
            return;
        }
        Status.Text = progress.Stage switch
        {
            OperationStage.Resolving => "Finding release",
            OperationStage.Downloading when progress.Total > 0 => string.Format(CultureInfo.CurrentCulture,
                "Downloading Metrolist Desktop ({0:0.0} of {1:0.0} MB)", progress.Downloaded / 1048576.0, progress.Total / 1048576.0),
            OperationStage.Downloading => "Downloading Metrolist Desktop",
            OperationStage.Verifying => "Verifying Metrolist Desktop",
            OperationStage.Waiting => "Waiting for Metrolist Desktop to close",
            OperationStage.Installing => "Installing Metrolist Desktop",
            OperationStage.Registering => "Registering shortcuts",
            OperationStage.Launching => "Launching Metrolist Desktop",
            _ => "Installation complete",
        };
        if (progress.Stage == OperationStage.Downloading && progress.Total > 0)
        {
            Progress.IsIndeterminate = false;
            Progress.Value = progress.Downloaded * 100.0 / progress.Total;
        }
        else
        {
            Progress.IsIndeterminate = true;
        }
        if (progress.Stage == OperationStage.Installing)
        {
            Action.IsEnabled = false;
        }
    }

    private void SetInputsEnabled(bool enabled)
    {
        Destination.IsEnabled = enabled && !installed;
        Browse.IsEnabled = enabled && !installed;
        DesktopShortcut.IsEnabled = enabled && !installed;
        LaunchAfter.IsEnabled = enabled && !automatic;
    }

    private static string? NearestExistingDirectory(string path)
    {
        try
        {
            for (var directory = path.Length == 0 ? null : Path.GetFullPath(path); directory is not null; directory = Path.GetDirectoryName(directory))
            {
                if (Directory.Exists(directory))
                {
                    return directory;
                }
            }
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return null;
    }
}
