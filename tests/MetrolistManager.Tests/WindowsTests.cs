using System.Diagnostics;
using System.Runtime.Versioning;
using MetrolistManager.Core;
using MetrolistManager.Core.Windows;

namespace MetrolistManager.Tests;

// The end-to-end test runs manager processes that hold the per-user manager lock.
[Collection(nameof(ManagerLock))]
[SupportedOSPlatform("windows")]
public sealed class WindowsTests
{
    public WindowsTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    [Fact]
    public void The_manager_lock_is_exclusive()
    {
        using (ManagerLock.Acquire())
        {
            Assert.Throws<ManagerException>(ManagerLock.Acquire);
        }
        using (ManagerLock.Acquire())
        {
        }
    }

    [Fact]
    public void Running_installed_app_is_found_waited_for_and_terminated()
    {
        using var temp = new TempDirectory();
        using var process = StartFakeMetrolist(temp.Path);
        try
        {
            var deadline = Environment.TickCount64 + 5000;
            while (AppProcesses.Validate(temp.Path, (uint)process.Id) != (true, true))
            {
                Assert.True(Environment.TickCount64 < deadline, "Validate never matched the running launcher");
                Thread.Sleep(20);
            }
            Assert.Contains((uint)process.Id, AppProcesses.FindRunning(temp.Path));
            Assert.False(AppProcesses.WaitForExit(temp.Path, TimeSpan.FromMilliseconds(20)));
            AppProcesses.TerminateRunning(temp.Path);
            Assert.True(AppProcesses.WaitForExit(temp.Path, TimeSpan.FromSeconds(1)));
            Assert.Empty(AppProcesses.FindRunning(temp.Path));
        }
        finally
        {
            KillQuietly(process);
        }
    }

    [Fact]
    public void A_running_launcher_is_not_removed()
    {
        using var temp = new TempDirectory();
        using var process = StartFakeMetrolist(temp.Path);
        try
        {
            // Windows reports a running image as access denied, which both callers treat like a sharing violation.
            var error = Record.Exception(() => Installer.RemoveLauncherForReplacement(temp.Path));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Unexpected result: {error}");
            Assert.True(File.Exists(Installer.LauncherPath(temp.Path)));
        }
        finally
        {
            KillQuietly(process);
        }
        Installer.RemoveLauncherForReplacement(temp.Path);
        Assert.False(File.Exists(Installer.LauncherPath(temp.Path)));
    }

    [Fact]
    public void Shortcuts_are_written()
    {
        using var temp = new TempDirectory();
        var shortcut = temp.Combine("Metrolist.lnk");
        var target = Environment.ProcessPath!;
        Shortcut.Create(shortcut, target, Path.GetDirectoryName(target)!);
        Assert.True(new FileInfo(shortcut).Length > 0);
    }

    [Fact]
    public void The_installed_manager_cannot_run_as_the_uninstall_worker()
    {
        using var temp = new TempDirectory();
        var manager = Installer.ManagerPath(temp.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(manager)!);
        File.WriteAllText(manager, "manager");
        Assert.Throws<ManagerException>(() => Uninstaller.ValidateWorkerPath(temp.Path, manager));
        var outsideTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "MetrolistManager-uninstall-1.exe");
        Assert.Throws<ManagerException>(() => Uninstaller.ValidateWorkerPath(temp.Path, outsideTemp));
        Assert.Throws<ManagerException>(() => Uninstaller.ValidateWorkerPath(temp.Path, Path.Combine(Path.GetTempPath(), "Metrolist.exe")));
        Uninstaller.ValidateWorkerPath(temp.Path, Path.Combine(Path.GetTempPath(), "MetrolistManager-uninstall-1.exe"));
    }

    [Fact]
    public void Uninstall_cleanup_rejects_a_reinstalled_application()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine(Installer.AppDirectoryName));
        Directory.CreateDirectory(temp.Combine(Installer.ManagerDirectoryName));
        File.WriteAllText(temp.Combine(Installer.ManagerDirectoryName, "install.json"),
            """{"schema":1,"appId":"com.metrolist.desktop","installationId":"0123456789abcdef0123456789abcdef","version":"14.0.0-a5","desktopShortcut":false}""");
        Assert.Throws<ManagerException>(() => Uninstaller.ValidateCleanupTarget(temp.Path, "0123456789abcdef0123456789abcdef"));
    }

    /// <summary>Runs a copy of ping.exe named Metrolist.exe from root\app, so it looks like the installed launcher.</summary>
    private static Process StartFakeMetrolist(string root)
    {
        var launcher = Installer.LauncherPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), launcher);
        var start = new ProcessStartInfo(launcher) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-n", "60", "127.0.0.1" })
        {
            start.ArgumentList.Add(argument);
        }
        return Process.Start(start)!;
    }

    private static void KillQuietly(Process process)
    {
        try
        {
            process.Kill();
            process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
        }
    }
}
