using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace MetrolistManager.Core.Windows;

/// <summary>Finds Metrolist.exe processes in this session that run the installed launcher, matched by file identity.</summary>
[SupportedOSPlatform("windows")]
public static class AppProcesses
{
    public static IReadOnlyList<uint> FindRunning(string root)
    {
        var processes = OpenRunning(root, Native.ProcessQueryLimitedInformation);
        try
        {
            return [.. processes.Select(process => process.Id)];
        }
        finally
        {
            Close(processes);
        }
    }

    /// <summary>Whether <paramref name="pid"/> exists and, if so, whether it runs the installed launcher.</summary>
    public static (bool Exists, bool Matches) Validate(string root, uint pid)
    {
        if (pid == 0)
        {
            return (false, false);
        }
        var launcher = Installer.LauncherPath(root);
        if (!File.Exists(launcher))
        {
            throw new ManagerException("Inspect the installed launcher: Metrolist.exe is missing");
        }
        using var process = Native.OpenProcess(Native.ProcessQueryLimitedInformation | Native.Synchronize, false, pid);
        if (process.IsInvalid)
        {
            var error = Native.LastError($"Open process {pid}");
            if (error.ErrorCode == Native.ErrorInvalidParameter)
            {
                return (false, false);
            }
            throw error;
        }
        if (HasExited(process))
        {
            return (false, false);
        }
        try
        {
            return (true, RunsFile(process, launcher));
        }
        catch (ManagerException) when (HasExited(process))
        {
            return (false, false);
        }
    }

    /// <summary>Waits up to <paramref name="timeout"/> for every installed Metrolist.exe to exit.</summary>
    public static bool WaitForExit(string root, TimeSpan timeout)
    {
        var processes = OpenRunning(root, Native.Synchronize | Native.ProcessQueryLimitedInformation);
        try
        {
            var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
            foreach (var process in processes)
            {
                var remaining = Math.Max(0, deadline - Environment.TickCount64);
                var result = Native.WaitForSingleObject(process.Handle, (uint)remaining);
                if (result == Native.WaitTimeout)
                {
                    return false;
                }
                if (result == Native.WaitFailed)
                {
                    throw Native.LastError($"Wait for Metrolist process {process.Id}");
                }
                if (result != Native.WaitObject0)
                {
                    throw new ManagerException($"Waiting for Metrolist process {process.Id} returned {result}");
                }
            }
            return true;
        }
        finally
        {
            Close(processes);
        }
    }

    public static void TerminateRunning(string root)
    {
        var processes = OpenRunning(root, Native.ProcessTerminate | Native.Synchronize | Native.ProcessQueryLimitedInformation);
        try
        {
            foreach (var process in processes)
            {
                if (!Native.TerminateProcess(process.Handle, 1))
                {
                    throw Native.LastError($"Terminate Metrolist process {process.Id}");
                }
                var result = Native.WaitForSingleObject(process.Handle, 10_000);
                if (result == Native.WaitFailed)
                {
                    throw Native.LastError($"Wait for terminated Metrolist process {process.Id}");
                }
                if (result != Native.WaitObject0)
                {
                    throw new ManagerException($"Metrolist process {process.Id} did not exit after it was terminated");
                }
            }
        }
        finally
        {
            Close(processes);
        }
    }

    /// <summary>Waits for an arbitrary process. A process that no longer exists counts as exited.</summary>
    public static bool WaitForProcess(uint pid, TimeSpan timeout)
    {
        using var process = Native.OpenProcess(Native.Synchronize, false, pid);
        if (process.IsInvalid)
        {
            var error = Native.LastError($"Open process {pid}");
            if (error.ErrorCode == Native.ErrorInvalidParameter)
            {
                return true;
            }
            throw error;
        }
        var result = Native.WaitForSingleObject(process, (uint)timeout.TotalMilliseconds);
        if (result == Native.WaitFailed)
        {
            throw Native.LastError($"Wait for process {pid}");
        }
        return result == Native.WaitObject0;
    }

    public static void Launch(string path)
    {
        using var process = Process.Start(new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(path)!,
        }) ?? throw new ManagerException($"Start \"{path}\": no process was created");
    }

    private static List<RunningProcess> OpenRunning(string root, uint access)
    {
        var launcher = Installer.LauncherPath(root);
        if (!File.Exists(launcher))
        {
            return [];
        }
        if (!Native.ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession))
        {
            throw Native.LastError("Identify the current Windows session");
        }
        var opened = new List<RunningProcess>();
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(PayloadArchive.Launcher));
        try
        {
            foreach (var candidate in candidates)
            {
                var pid = (uint)candidate.Id;
                if (!Native.ProcessIdToSessionId(pid, out var session))
                {
                    var error = Native.LastError($"Identify the Windows session for process {pid}");
                    if (error.ErrorCode == Native.ErrorInvalidParameter)
                    {
                        continue;
                    }
                    throw error;
                }
                if (session != currentSession)
                {
                    continue;
                }
                if (OpenMatching(pid, access, launcher) is { } process)
                {
                    opened.Add(process);
                }
            }
            return opened;
        }
        catch
        {
            Close(opened);
            throw;
        }
        finally
        {
            foreach (var candidate in candidates)
            {
                candidate.Dispose();
            }
        }
    }

    private static RunningProcess? OpenMatching(uint pid, uint access, string launcher)
    {
        var handle = Native.OpenProcess(access | Native.ProcessQueryLimitedInformation | Native.Synchronize, false, pid);
        if (handle.IsInvalid)
        {
            var error = Native.LastError($"Inspect Metrolist.exe process {pid}");
            handle.Dispose();
            if (error.ErrorCode == Native.ErrorInvalidParameter)
            {
                return null;
            }
            throw error;
        }
        try
        {
            if (!HasExited(handle) && RunsFile(handle, launcher))
            {
                return new RunningProcess(pid, handle);
            }
        }
        catch (ManagerException) when (HasExited(handle))
        {
        }
        catch
        {
            handle.Dispose();
            throw;
        }
        handle.Dispose();
        return null;
    }

    private static bool HasExited(SafeProcessHandle process) => Native.WaitForSingleObject(process, 0) == Native.WaitObject0;

    private static unsafe bool RunsFile(SafeProcessHandle process, string file)
    {
        var buffer = new char[32_768];
        var size = (uint)buffer.Length;
        fixed (char* pointer = buffer)
        {
            if (!Native.QueryFullProcessImageName(process, 0, pointer, ref size))
            {
                throw Native.LastError("Query the process image");
            }
        }
        var image = new string(buffer, 0, (int)size);
        return File.Exists(image) && FileSystem.SameFile(image, file);
    }

    private static void Close(List<RunningProcess> processes)
    {
        foreach (var process in processes)
        {
            process.Handle.Dispose();
        }
    }

    private sealed record RunningProcess(uint Id, SafeProcessHandle Handle);
}
