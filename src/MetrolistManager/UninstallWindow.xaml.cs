using MetrolistManager.Core;
using MetrolistManager.Core.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MetrolistManager;

public sealed partial class UninstallWindow : Window
{
    private readonly ManagerOptions options;
    private bool running;

    public UninstallWindow(ManagerOptions options, string installRoot)
    {
        this.options = options;
        InitializeComponent();
        WindowChrome.Apply(this, WindowTitleBar, "Uninstall Metrolist Desktop", 540, 250);
        InstallRoot.Text = installRoot;
        ToolTipService.SetToolTip(InstallRoot, installRoot);
        PurgeData.IsChecked = options.PurgeData;
        AppWindow.Closing += (_, args) => args.Cancel = running;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        var xamlRoot = Content.XamlRoot;
        if (!await Dialogs.ConfirmAsync(xamlRoot, "Uninstall Metrolist Desktop", "Remove Metrolist Desktop from this computer?", "Uninstall"))
        {
            return;
        }
        running = true;
        SetButtonsEnabled(false);
        Status.Text = "Removing Metrolist Desktop";
        var purge = PurgeData.IsChecked == true;
        var queue = DispatcherQueue;
        try
        {
            await Task.Run(() => Uninstaller.StartAsync(purge, options.Force, silent: false, token =>
                Dialogs.OnUiThread(queue, () => Dialogs.ConfirmAsync(xamlRoot, "Metrolist is running",
                    "Metrolist Desktop is still running. Force it to close before uninstalling? Unsaved state may be lost.",
                    "Force close", token))));
        }
        catch (Exception error)
        {
            running = false;
            SetButtonsEnabled(true);
            Status.Text = "Uninstall failed";
            ManagerLog.Write($"Uninstall failed: {error}");
            await Dialogs.ShowAsync(xamlRoot, "Uninstall failed", error.Message);
            return;
        }
        running = false;
        Close();
    }

    private void SetButtonsEnabled(bool enabled)
    {
        CancelButton.IsEnabled = enabled;
        UninstallButton.IsEnabled = enabled;
        PurgeData.IsEnabled = enabled;
    }
}
