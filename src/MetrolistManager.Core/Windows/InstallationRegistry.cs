using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace MetrolistManager.Core.Windows;

public sealed record Installation(string Root, string Version);

/// <summary>
/// The per-user registration. Metrolist Desktop's updater reads InstallLocation and Version from the app key, and
/// Apps and Features reads the uninstall key.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class InstallationRegistry : IInstallationRegistrar
{
    public const string AppRegistryPath = @"Software\Metrolist\Desktop";
    public const string UninstallRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Metrolist";
    private const string ShortcutName = "Metrolist.lnk";

    public static string DefaultInstallRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "Programs", "Metrolist");

    /// <summary>The registered installation, or null when none exists. A registration whose directory is gone is removed.</summary>
    public static Installation? Load()
    {
        string? root;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AppRegistryPath);
            if (key is null)
            {
                return null;
            }
            root = key.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            throw ManagerException.Wrap("Open the Metrolist registry key", error);
        }
        if (root is null)
        {
            throw new ManagerException("Read the installation location: the value is missing");
        }
        if (!Path.IsPathFullyQualified(root))
        {
            throw new ManagerException("The registered installation location is not an absolute path");
        }
        root = Path.GetFullPath(root);
        try
        {
            return new Installation(root, Installer.ReadMarker(root).Version!);
        }
        catch (Exception error) when (FileSystem.IsMissing(error))
        {
            bool empty;
            try
            {
                empty = !Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any();
            }
            catch (Exception inspectError) when (inspectError is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap("Inspect the registered installation", inspectError);
            }
            if (!empty)
            {
                throw ManagerException.Wrap("Validate the installation marker", error);
            }
            try
            {
                Unregister();
            }
            catch (Exception cleanupError) when (cleanupError is not OperationCanceledException)
            {
                throw ManagerException.Wrap("Clean the stale Metrolist registration", cleanupError);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ManagerException)
        {
            throw ManagerException.Wrap("Validate the installation marker", error);
        }
    }

    public void Register(string root, string version, bool desktopShortcut)
    {
        var launcher = Installer.LauncherPath(root);
        var manager = Installer.ManagerPath(root);

        // Register the app key first so the installed manager can find and repair a half-registered installation.
        bool appKeyExisted;
        using (var probe = Registry.CurrentUser.OpenSubKey(AppRegistryPath))
        {
            appKeyExisted = probe is not null;
        }
        using (var appKey = Registry.CurrentUser.CreateSubKey(AppRegistryPath, writable: true))
        {
            try
            {
                appKey.SetValue("InstallLocation", root, RegistryValueKind.String);
            }
            catch
            {
                if (!appKeyExisted)
                {
                    Registry.CurrentUser.DeleteSubKey(AppRegistryPath, throwOnMissingSubKey: false);
                }
                throw;
            }
            appKey.SetValue("Version", version, RegistryValueKind.String);
        }

        var programsLink = Path.Combine(ShortcutFolder(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.Create), ShortcutName);
        var desktopLink = Path.Combine(ShortcutFolder(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.Create), ShortcutName);
        Shortcut.Create(programsLink, launcher, Path.GetDirectoryName(launcher)!);
        if (desktopShortcut)
        {
            Shortcut.Create(desktopLink, launcher, Path.GetDirectoryName(launcher)!);
        }
        else
        {
            File.Delete(desktopLink);
        }

        using var uninstallKey = Registry.CurrentUser.CreateSubKey(UninstallRegistryPath, writable: true);
        uninstallKey.SetValue("DisplayName", "Metrolist Desktop", RegistryValueKind.String);
        uninstallKey.SetValue("DisplayVersion", version, RegistryValueKind.String);
        uninstallKey.SetValue("Publisher", ReleaseTarget.RepositoryOwner, RegistryValueKind.String);
        uninstallKey.SetValue("InstallLocation", root, RegistryValueKind.String);
        uninstallKey.SetValue("DisplayIcon", launcher, RegistryValueKind.String);
        uninstallKey.SetValue("UninstallString", $"\"{manager}\" uninstall", RegistryValueKind.String);
        uninstallKey.SetValue("QuietUninstallString", $"\"{manager}\" uninstall --silent", RegistryValueKind.String);
        uninstallKey.SetValue("URLInfoAbout", $"https://github.com/{ReleaseTarget.RepositoryOwner}/{ReleaseTarget.RepositoryName}", RegistryValueKind.String);
        uninstallKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
        if (TryDirectorySize(root) is { } size)
        {
            uninstallKey.SetValue("EstimatedSize", unchecked((int)(uint)Math.Min(size / 1024, uint.MaxValue)), RegistryValueKind.DWord);
        }
    }

    /// <summary>Removes the shortcuts, then the registration. Keys stay if a shortcut cannot be removed, so a retry finds them.</summary>
    public static void Unregister()
    {
        var errors = new List<Exception>();
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            try
            {
                File.Delete(Path.Combine(ShortcutFolder(folder, Environment.SpecialFolderOption.DoNotVerify), ShortcutName));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ManagerException)
            {
                errors.Add(error);
            }
        }
        if (errors.Count != 0)
        {
            throw ManagerException.Join(errors[0], [.. errors.Skip(1)]);
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallRegistryPath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(AppRegistryPath, throwOnMissingSubKey: false);
    }

    private static string ShortcutFolder(Environment.SpecialFolder folder, Environment.SpecialFolderOption option)
    {
        var path = Environment.GetFolderPath(folder, option);
        return path.Length != 0 ? path : throw new ManagerException($"Locate the {folder} folder");
    }

    private static long? TryDirectorySize(string root)
    {
        try
        {
            return new DirectoryInfo(root)
                .EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Sum(file => file.Length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
