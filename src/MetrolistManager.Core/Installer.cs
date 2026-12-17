using System.Security.Cryptography;
using System.Text.Json;
using MetrolistManager.Core.Windows;

namespace MetrolistManager.Core;

public sealed class ApplyRequest
{
    /// <summary>A payload already opened and verified by the caller. When null, <see cref="ArchivePath"/> is opened.</summary>
    public PayloadArchive? Archive { get; init; }
    public string? ArchivePath { get; init; }
    public TargetArchitecture Architecture { get; init; } = TargetArchitectures.Current;
    public required string InstallRoot { get; init; }
    public required string ManagerSource { get; init; }
    public required string ExpectedVersion { get; init; }

    /// <summary>Null keeps the existing installation's choice.</summary>
    public bool? DesktopShortcut { get; init; }
}

/// <summary>
/// Owns the installation layout: <c>app</c> is replaced on every install, <c>manager</c> keeps the manager and its marker.
/// </summary>
public static class Installer
{
    public const string AppDirectoryName = "app";
    public const string ManagerDirectoryName = "manager";
    public const string ManagerExecutable = "MetrolistManager.exe";
    private const string MarkerName = "install.json";
    private const int MaxMarkerSize = 64 << 10;

    public static string LauncherPath(string root) => Path.Combine(root, AppDirectoryName, PayloadArchive.Launcher);

    public static string ManagerPath(string root) => Path.Combine(root, ManagerDirectoryName, ManagerExecutable);

    public static InstallMarker Apply(ApplyRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.InstallRoot))
        {
            throw new ManagerException("The installation directory is empty");
        }
        try
        {
            AppVersion.Validate(request.ExpectedVersion);
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap("Invalid installer version", error);
        }
        var root = Path.GetFullPath(request.InstallRoot);
        var archive = request.Archive;
        var ownsArchive = false;
        if (archive is null)
        {
            archive = PayloadArchive.Open(request.ArchivePath ?? throw new ManagerException("No payload was supplied"),
                request.ExpectedVersion, request.Architecture);
            ownsArchive = true;
        }
        else if (archive.Manifest.Version != request.ExpectedVersion)
        {
            throw new ManagerException("The prepared payload version does not match the installer version");
        }
        else if (archive.Manifest.Architecture != request.Architecture.ManifestName())
        {
            throw new ManagerException("The prepared payload architecture does not match the installer architecture");
        }
        try
        {
            return Apply(request, root, archive);
        }
        finally
        {
            if (ownsArchive)
            {
                archive.Dispose();
            }
        }
    }

    private static InstallMarker Apply(ApplyRequest request, string root, PayloadArchive archive)
    {
        archive.Verify();
        var (marker, exists) = InspectRoot(root);
        if (!exists)
        {
            marker = new InstallMarker
            {
                Schema = 1,
                AppId = PayloadArchive.AppId,
                InstallationId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            };
        }
        marker!.Version = request.ExpectedVersion;
        if (request.DesktopShortcut is { } desktopShortcut)
        {
            marker.DesktopShortcut = desktopShortcut;
        }
        var managerDirectory = Path.Combine(root, ManagerDirectoryName);
        var managerDestination = Path.Combine(managerDirectory, ManagerExecutable);
        using var managerSource = OpenManagerSource(request.ManagerSource, managerDestination);
        var appDirectory = Path.Combine(root, AppDirectoryName);
        try
        {
            try
            {
                RemoveLauncherForReplacement(root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap("Prevent Metrolist Desktop from restarting during replacement", error);
            }
            try
            {
                FileSystem.RemoveAll(appDirectory);
                Directory.CreateDirectory(appDirectory);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap("Replace the existing application", error);
            }
            try
            {
                archive.Extract(appDirectory);
                if (!File.Exists(LauncherPath(root)))
                {
                    throw new ManagerException("The extracted payload does not contain a regular Metrolist.exe launcher");
                }
            }
            catch
            {
                TryRemove(appDirectory);
                throw;
            }
            Directory.CreateDirectory(managerDirectory);
            if (managerSource is not null)
            {
                CopyExecutable(managerSource, managerDestination);
            }
            WriteMarker(root, marker);
            return marker;
        }
        catch (Exception error) when (!exists)
        {
            // A failed fresh install leaves an empty directory so that a retry passes the ownership check.
            throw ManagerException.Join(error, TryRemove(appDirectory), TryRemove(managerDirectory));
        }
    }

    private const int LauncherRemovalAttempts = 20;
    private static readonly TimeSpan LauncherRemovalRetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Deletes Metrolist.exe while holding it without read or write sharing, so nothing can start it mid-replacement.
    /// Deleting fails while the launcher is running.
    /// </summary>
    public static void RemoveLauncherForReplacement(string root)
    {
        var launcher = LauncherPath(root);
        // Windows keeps an exited process's image mapped for a moment, so a delete right after Metrolist closes can fail.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var handle = File.OpenHandle(launcher, FileMode.Open, FileAccess.Read, FileShare.Delete);
                    File.Delete(launcher);
                }
                else
                {
                    File.Delete(launcher);
                }
                return;
            }
            catch (Exception error) when (FileSystem.IsMissing(error))
            {
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException && attempt < LauncherRemovalAttempts)
            {
                Thread.Sleep(LauncherRemovalRetryDelay);
            }
        }
    }

    public static InstallMarker ReadMarker(string root)
    {
        InstallMarker marker;
        using (var stream = new FileStream(MarkerPath(root), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            marker = StrictJson.Read(stream, MaxMarkerSize, StrictJsonContext.Default.InstallMarker, "installation marker");
        }
        var installationId = marker.InstallationId;
        if (marker.Schema != 1 || marker.AppId != PayloadArchive.AppId || installationId is not { Length: 32 }
            || !installationId.All(Uri.IsHexDigit) || string.IsNullOrEmpty(marker.Version))
        {
            throw new ManagerException("The installation marker is invalid");
        }
        try
        {
            AppVersion.Validate(marker.Version);
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap("The installation marker has an invalid version", error);
        }
        return marker;
    }

    private static (InstallMarker? Marker, bool Exists) InspectRoot(string root)
    {
        try
        {
            return (ReadMarker(root), true);
        }
        catch (Exception error) when (FileSystem.IsMissing(error))
        {
        }
        if (!Directory.Exists(root))
        {
            return (null, false);
        }
        try
        {
            if (Directory.EnumerateFileSystemEntries(root).Any())
            {
                throw new ManagerException("The installation directory is not empty and is not owned by Metrolist");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap("Inspect the installation directory", error);
        }
        return (null, false);
    }

    private static void WriteMarker(string root, InstallMarker marker)
    {
        var path = MarkerPath(root);
        var temporary = path + ".new";
        try
        {
            File.Delete(temporary);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, marker, StrictJsonContext.Default.InstallMarker);
                file.WriteByte((byte)'\n');
                file.Flush(flushToDisk: true);
            }
            FileSystem.ReplaceFile(temporary, path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NativeException)
        {
            TryRemove(temporary);
            throw ManagerException.Wrap("Write the installation marker", error);
        }
    }

    private static string MarkerPath(string root) => Path.Combine(root, ManagerDirectoryName, MarkerName);

    /// <summary>Opens the running manager so it can be copied, or returns null when it already is the installed copy.</summary>
    private static FileStream? OpenManagerSource(string source, string destination)
    {
        if (string.IsNullOrEmpty(source))
        {
            throw new ManagerException("The manager executable path is empty");
        }
        FileStream file;
        try
        {
            file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap("Open the manager executable", error);
        }
        if (Directory.Exists(destination))
        {
            file.Dispose();
            throw new ManagerException("The installed manager path is not a regular file");
        }
        if (File.Exists(destination) && FileSystem.SameFile(source, destination))
        {
            file.Dispose();
            return null;
        }
        return file;
    }

    private static void CopyExecutable(FileStream source, string destination)
    {
        var temporary = destination + ".new";
        try
        {
            File.Delete(temporary);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            FileSystem.ReplaceFile(temporary, destination);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NativeException)
        {
            TryRemove(temporary);
            throw ManagerException.Wrap("Install the manager executable", error);
        }
    }

    private static Exception? TryRemove(string path)
    {
        try
        {
            FileSystem.RemoveAll(path);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return error;
        }
    }
}
