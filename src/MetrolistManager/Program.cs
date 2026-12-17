using System.Runtime.InteropServices;
using MetrolistManager.Core;
using MetrolistManager.Core.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WinRT;

namespace MetrolistManager;

internal static partial class Program
{
    private const uint MessageBoxIconError = 0x10;

    [STAThread]
    private static int Main(string[] args)
    {
        ManagerLog.Open();
        if (!ManagerOptions.TryParse(args, out var options, out var error))
        {
            return Fail(options.Silent, error ?? "Invalid command line");
        }
        try
        {
            return Run(options);
        }
        catch (Exception failure)
        {
            // Like the Go manager, any failure ends the process with a message instead of an unhandled-exception dialog.
            ManagerLog.Write(failure.ToString());
            return Fail(options.Silent, failure.Message);
        }
    }

    private static int Run(ManagerOptions options)
    {
        if (options.Command == ManagerCommand.UninstallWorker)
        {
            try
            {
                Uninstaller.RunWorker(options);
            }
            catch (ManagerException failure)
            {
                return Fail(options.Silent, "Uninstall failed: " + failure.Message);
            }
            return 0;
        }
        using var managerLock = ManagerLock.Acquire();
        if (options.Command == ManagerCommand.Uninstall)
        {
            if (options.Silent)
            {
                Uninstaller.StartAsync(options.PurgeData, options.Force, silent: true, confirmForce: null).GetAwaiter().GetResult();
                return 0;
            }
            var installation = InstallationRegistry.Load() ?? throw new ManagerException("Metrolist Desktop is not installed");
            RunWindow(() => new UninstallWindow(options, installation.Root));
            return 0;
        }
        var session = ManagerSession.Prepare(new ReleaseTarget(BuildInfo.Version, TargetArchitectures.Current), options);
        if (options.Silent)
        {
            session.RunAsync(session.Options, report: null, confirmForce: null, CancellationToken.None).GetAwaiter().GetResult();
            return 0;
        }
        RunWindow(() => new InstallWindow(session));
        return 0;
    }

    private static void RunWindow(Func<Window> createWindow)
    {
        ComWrappersSupport.InitializeComWrappers();
        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(createWindow);
        });
    }

    private static int Fail(bool silent, string message)
    {
        ManagerLog.Write("fatal: " + message);
        if (!silent)
        {
            _ = MessageBoxW(0, message, "Metrolist Manager", MessageBoxIconError);
        }
        return 1;
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint type);
}
