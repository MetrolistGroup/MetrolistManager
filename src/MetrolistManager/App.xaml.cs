using Microsoft.UI.Xaml;

namespace MetrolistManager;

public sealed partial class App : Application
{
    private readonly Func<Window> createWindow;
    private Window? window;

    public App(Func<Window> createWindow)
    {
        this.createWindow = createWindow;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = createWindow();
        window.Activate();
    }
}
