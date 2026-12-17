using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace MetrolistManager;

/// <summary>Title bar, backdrop, icon and DPI-scaled size shared by the manager's windows.</summary>
internal static partial class WindowChrome
{
    public static void Apply(Window window, TitleBar titleBar, string title, int width, int height)
    {
        window.Title = title;
        titleBar.Title = title;
        window.ExtendsContentIntoTitleBar = true;
        window.SetTitleBar(titleBar);
        window.SystemBackdrop = new MicaBackdrop();

        var appWindow = window.AppWindow;
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        var scale = GetDpiForWindow(Win32Interop.GetWindowFromWindowId(appWindow.Id)) / 96.0;
        var workArea = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        // The content scrolls above a fixed footer, so a window shrunk to fit a small screen keeps its buttons visible.
        var size = new SizeInt32(
            Math.Min((int)Math.Round(width * scale), workArea.Width),
            Math.Min((int)Math.Round(height * scale), workArea.Height));
        appWindow.MoveAndResize(new RectInt32(
            workArea.X + (workArea.Width - size.Width) / 2,
            workArea.Y + (workArea.Height - size.Height) / 2,
            size.Width,
            size.Height));

        // Release builds bundle Metrolist's icon; development builds run without one.
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Metrolist.ico");
        if (File.Exists(icon))
        {
            appWindow.SetIcon(icon);
            titleBar.IconSource = new ImageIconSource { ImageSource = new BitmapImage(new Uri(icon)) };
        }
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);
}
