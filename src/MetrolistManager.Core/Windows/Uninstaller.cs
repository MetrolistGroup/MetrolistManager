using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace MetrolistManager.Core.Windows;

/// <summary>
/// Uninstalling runs in two processes: the installed manager removes the app and registration, then a copy of itself
/// in %TEMP% waits for it to exit and removes the manager directory it was running from.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Uninstaller
{
    private const string WorkerPrefix = "MetrolistManager-uninstall-";
    private static readonly TimeSpan ParentExitTimeout = TimeSpan.FromSeconds(30);

    public static async Task StartAsync(bool purge, bool force, bool silent, Func<CancellationToken, Task<bool>>? confirmForce,
        CancellationToken cancellationToken = default)
    {
        var installation = InstallationRegistry.Load() ?? throw new ManagerException("Metrolist Desktop is not installed");
        var root = installation.Root;
        InstallMarker marker;
        try
        {
            marker = Installer.ReadMarker(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ManagerException)
        {
            throw ManagerException.Wrap("Read the installation identity", error);
        }
        IReadOnlyList<uint> running;
        try
        {
            running = AppProcesses.FindRunning(root);
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap("Check for a running Metrolist Desktop", error);
        }
        if (running.Count != 0)
        {
            if (!force && confirmForce is not null)
            {
                force = await confirmForce(cancellationToken).ConfigureAwait(false);
            }
            if (!force)
            {
                throw new ManagerException("Metrolist Desktop is still running; close it or use --force");
            }
            try
            {
                AppProcesses.TerminateRunning(root);
            }
            catch (ManagerException error)
            {
                throw ManagerException.Wrap("Close Metrolist Desktop", error);
            }
        }

        var executable = Environment.ProcessPath ?? throw new ManagerException("Locate the manager executable");
        var worker = Path.Combine(Path.GetTempPath(),
            $"{WorkerPrefix}{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8))}.exe");
        var workerStarted = false;
        try
        {
            using (var source = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var copy = new FileStream(worker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(copy);
                copy.Flush(flushToDisk: true);
            }
            try
            {
                Installer.RemoveLauncherForReplacement(root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap("Prevent Metrolist Desktop from restarting during uninstall", error);
            }
            try
            {
                FileSystem.RemoveAll(Path.Combine(root, Installer.AppDirectoryName));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap("Remove the Metrolist Desktop application files", error);
            }
            if (purge)
            {
                ManagerLog.Close();
                UserData.Remove();
            }
            InstallationRegistry.Unregister();

            var start = new ProcessStartInfo(worker) { UseShellExecute = false };
            foreach (var argument in new[]
            {
                "uninstall-worker",
                "--install-dir", root,
                "--parent-pid", Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                "--installation-id", marker.InstallationId!,
            })
            {
                start.ArgumentList.Add(argument);
            }
            if (silent)
            {
                start.ArgumentList.Add("--silent");
            }
            try
            {
                using var process = Process.Start(start) ?? throw new ManagerException("No process was created");
            }
            catch (Exception error) when (error is Win32Exception or ManagerException)
            {
                Exception? restore = null;
                try
                {
                    new InstallationRegistry().Register(root, marker.Version!, marker.DesktopShortcut);
                }
                catch (Exception registerError) when (registerError is not OperationCanceledException)
                {
                    restore = registerError;
                }
                throw ManagerException.Join(ManagerException.Wrap("Start the uninstall cleanup worker", error), restore);
            }
            workerStarted = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap("Prepare the uninstall cleanup worker", error);
        }
        finally
        {
            if (!workerStarted)
            {
                try
                {
                    File.Delete(worker);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public static void RunWorker(ManagerOptions options)
    {
        if (options.InstallRoot.Length == 0 || options.ParentPid == 0 || options.InstallationId.Length == 0)
        {
            throw new ManagerException("The uninstall worker is missing required arguments");
        }
        var root = Path.GetFullPath(options.InstallRoot);
        var worker = Environment.ProcessPath ?? throw new ManagerException("Locate the uninstall worker");
        ValidateWorkerPath(root, worker);
        try
        {
            ValidateCleanupTarget(root, options.InstallationId);
            if (!AppProcesses.WaitForProcess(options.ParentPid, ParentExitTimeout))
            {
                throw new ManagerException("The installed uninstaller did not exit within 30 seconds");
            }
            using var managerLock = ManagerLock.Acquire();
            ValidateCleanupTarget(root, options.InstallationId);
            Retry(() => FileSystem.RemoveAll(Path.Combine(root, Installer.ManagerDirectoryName)), "Remove the Metrolist Manager files");
            Retry(() =>
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root);
                }
            }, "Remove the installation directory");
        }
        finally
        {
            ScheduleSelfRemoval(worker);
        }
    }

    internal static void ValidateCleanupTarget(string root, string installationId)
    {
        InstallMarker marker;
        try
        {
            marker = Installer.ReadMarker(root);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ManagerException)
        {
            throw ManagerException.Wrap("Verify the uninstall identity", error);
        }
        if (marker.InstallationId != installationId)
        {
            throw new ManagerException("The uninstall identity does not match the installation");
        }
        if (Directory.Exists(Path.Combine(root, Installer.AppDirectoryName)))
        {
            throw new ManagerException("Metrolist Desktop was reinstalled before uninstall cleanup completed");
        }
        Installation? registered;
        try
        {
            registered = InstallationRegistry.Load();
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap("Check for a new installation registration", error);
        }
        if (registered is not null && FileSystem.SamePathText(registered.Root, root))
        {
            throw new ManagerException("Metrolist Desktop was registered again before uninstall cleanup completed");
        }
    }

    internal static void ValidateWorkerPath(string root, string worker)
    {
        if (File.Exists(Installer.ManagerPath(root)) && FileSystem.SameFile(worker, Installer.ManagerPath(root)))
        {
            throw new ManagerException("The installed manager cannot run as the uninstall worker");
        }
        var relative = Path.GetRelativePath(Path.GetTempPath(), worker);
        if (relative == "." || relative == ".." || Path.IsPathRooted(relative)
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ManagerException("The uninstall worker is not in the temporary directory");
        }
        var name = Path.GetFileName(worker);
        if (!name.StartsWith(WorkerPrefix, StringComparison.Ordinal) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ManagerException("The uninstall worker has an invalid file name");
        }
    }

    private static void Retry(Action operation, string context)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    throw ManagerException.Wrap(context, error);
                }
                Thread.Sleep(250);
            }
        }
    }

    /// <summary>
    /// Deletes the worker executable and the files .NET extracted for it once it exits. A running executable cannot
    /// delete itself on Windows.
    /// </summary>
    private static void ScheduleSelfRemoval(string worker)
    {
        var systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
        if (string.IsNullOrEmpty(systemRoot))
        {
            return;
        }
        // Single-file builds extract to <base>\<executable name>\<bundle ID>, where <base> is
        // DOTNET_BUNDLE_EXTRACT_BASE_DIR or %TEMP%\.net. The worker's name is unique.
        var extractionBase = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Path.GetTempPath(), ".net");
        var extraction = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var extractionRoot = extraction?.Parent is { } parent
            && string.Equals(extraction.Name, Path.GetFileNameWithoutExtension(worker), StringComparison.OrdinalIgnoreCase)
            && FileSystem.SamePathText(parent.FullName, extractionBase)
                ? extraction.FullName
                : "";
        var start = new ProcessStartInfo(Path.Combine(systemRoot, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (var argument in new[]
        {
            "-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command",
            "Wait-Process -Id $env:METROLIST_CLEANUP_PID -ErrorAction SilentlyContinue; "
                + "Remove-Item -LiteralPath $env:METROLIST_CLEANUP_PATH -Force -ErrorAction SilentlyContinue; "
                + "if ($env:METROLIST_CLEANUP_EXTRACTION) { Remove-Item -LiteralPath $env:METROLIST_CLEANUP_EXTRACTION -Recurse -Force -ErrorAction SilentlyContinue }",
        })
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["METROLIST_CLEANUP_PID"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        start.Environment["METROLIST_CLEANUP_PATH"] = worker;
        start.Environment["METROLIST_CLEANUP_EXTRACTION"] = extractionRoot;
        try
        {
            using var process = Process.Start(start);
        }
        catch (Win32Exception)
        {
        }
    }
}
