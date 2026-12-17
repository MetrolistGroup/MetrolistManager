using System.Runtime.Versioning;

namespace MetrolistManager.Core.Windows;

/// <summary>Startup checks and the install, update and repair flow shared by the window and silent mode.</summary>
[SupportedOSPlatform("windows")]
public sealed class ManagerSession
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    private ManagerSession(ReleaseTarget target, ManagerOptions options, string? installedVersion)
    {
        Target = target;
        Options = options;
        InstalledVersion = installedVersion;
    }

    public ReleaseTarget Target { get; }
    public ManagerOptions Options { get; }
    public string? InstalledVersion { get; }

    /// <summary>
    /// Whether the target is newer than the installed version, which makes this an update rather than a repair. Nightlies
    /// share their base version, so a different build of the same version also counts.
    /// </summary>
    public bool IsUpgrade
    {
        get
        {
            if (InstalledVersion is null)
            {
                return false;
            }
            var order = AppVersion.Compare(Target.Version, InstalledVersion);
            return order > 0 || (order == 0 && Target.Version != InstalledVersion);
        }
    }

    public static ManagerSession Prepare(ReleaseTarget target, ManagerOptions options)
    {
        target.Validate();
        var installation = InstallationRegistry.Load();
        if (installation is null)
        {
            if (options.Command is ManagerCommand.Update or ManagerCommand.Repair)
            {
                throw new ManagerException("Metrolist Desktop is not installed");
            }
            return new ManagerSession(target, options with
            {
                InstallRoot = options.InstallRoot.Length == 0 ? InstallationRegistry.DefaultInstallRoot() : options.InstallRoot,
            }, null);
        }
        if (options.RootSet && !FileSystem.SamePathText(options.InstallRoot, installation.Root))
        {
            throw new ManagerException("Metrolist Desktop is already installed in a different directory");
        }
        options = options with { Installed = true, InstallRoot = installation.Root };
        if (!options.DesktopSet)
        {
            try
            {
                options = options with { DesktopShortcut = Installer.ReadMarker(installation.Root).DesktopShortcut };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ManagerException)
            {
            }
        }
        if (AppVersion.Compare(target.Version, installation.Version) < 0 && !options.AllowDowngrade)
        {
            throw new ManagerException(
                $"Version {installation.Version} is already installed; this installer is for older version {target.Version}");
        }
        if (options.RunningPid != 0)
        {
            (bool Exists, bool Matches) process;
            try
            {
                process = AppProcesses.Validate(installation.Root, options.RunningPid);
            }
            catch (ManagerException error)
            {
                throw ManagerException.Wrap("Validate the Metrolist process", error);
            }
            if (process.Exists && !process.Matches)
            {
                throw new ManagerException("The supplied process ID does not belong to the installed Metrolist Desktop");
            }
        }
        return new ManagerSession(target, options, installation.Version);
    }

    /// <summary>Runs the operation with the window's choices applied on top of the command line.</summary>
    public async Task RunAsync(ManagerOptions options, Action<OperationEvent>? report,
        Func<CancellationToken, Task<bool>>? confirmForce, CancellationToken cancellationToken)
    {
        var installRoot = Path.GetFullPath(options.InstallRoot.Trim());
        var managerSource = Environment.ProcessPath ?? throw new ManagerException("Locate the manager executable");
        using var http = GitHubReleaseClient.CreateHttpClient();
        var client = new GitHubReleaseClient(http, $"MetrolistManager/{Target.Version}");
        await InstallOperation.RunAsync(new OperationRequest
        {
            Target = Target,
            InstallRoot = installRoot,
            ManagerSource = managerSource,
            DesktopShortcut = options.DesktopSet ? options.DesktopShortcut : null,
            LaunchAfter = options.Launch,
        }, new OperationDependencies
        {
            ResolveAsset = token => client.FindAssetAsync(ReleaseTarget.RepositoryOwner, ReleaseTarget.RepositoryName,
                Target.ReleaseTag, Target.DesktopAssetName, Target.IsNightly, token),
            Downloader = client,
            Registrar = new InstallationRegistry(),
            EnsureStopped = options.Installed
                ? token => EnsureAppStoppedAsync(installRoot, options.Force, confirmForce, token)
                : null,
            Launch = AppProcesses.Launch,
        }, report, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gives Metrolist Desktop 30 seconds to exit after it launched the update, then asks before terminating it.
    /// Fails if it restarts in the meantime.
    /// </summary>
    public static async Task EnsureAppStoppedAsync(string root, bool force, Func<CancellationToken, Task<bool>>? confirmForce,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)ShutdownTimeout.TotalMilliseconds;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                break;
            }
            var wait = TimeSpan.FromMilliseconds(Math.Min(remaining, 500));
            bool exited;
            try
            {
                exited = await Task.Run(() => AppProcesses.WaitForExit(root, wait), cancellationToken).ConfigureAwait(false);
            }
            catch (ManagerException error)
            {
                throw ManagerException.Wrap("Wait for Metrolist Desktop", error);
            }
            if (exited)
            {
                if (AppProcesses.FindRunning(root).Count == 0)
                {
                    return;
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!force && confirmForce is not null)
        {
            force = await confirmForce(cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!force)
        {
            throw new ManagerException("Metrolist Desktop is still running");
        }
        try
        {
            AppProcesses.TerminateRunning(root);
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap("Close Metrolist Desktop", error);
        }
        if (AppProcesses.FindRunning(root).Count != 0)
        {
            throw new ManagerException("Metrolist Desktop restarted while the manager was preparing the installation");
        }
    }
}
