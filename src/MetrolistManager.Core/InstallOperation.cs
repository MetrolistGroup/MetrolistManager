namespace MetrolistManager.Core;

public enum OperationStage
{
    Resolving,
    Downloading,
    Verifying,
    Waiting,
    Installing,
    Registering,
    Launching,
    Complete,
}

public readonly record struct OperationEvent(OperationStage Stage, long Downloaded = 0, long Total = 0);

public interface IInstallationRegistrar
{
    void Register(string root, string version, bool desktopShortcut);
}

public sealed class OperationRequest
{
    public required ReleaseTarget Target { get; init; }
    public required string InstallRoot { get; init; }
    public required string ManagerSource { get; init; }

    /// <summary>Null keeps the existing installation's choice.</summary>
    public bool? DesktopShortcut { get; init; }
    public bool LaunchAfter { get; init; }
}

public sealed class OperationDependencies
{
    public required Func<CancellationToken, Task<ReleaseAsset>> ResolveAsset { get; init; }
    public required IAssetDownloader Downloader { get; init; }
    public required IInstallationRegistrar Registrar { get; init; }

    /// <summary>Waits for a running Metrolist Desktop to exit. Null for fresh installs.</summary>
    public Func<CancellationToken, Task>? EnsureStopped { get; init; }
    public Action<string>? Launch { get; init; }
}

/// <summary>
/// Downloads, verifies and installs one release. Everything up to <see cref="OperationStage.Installing"/> can be
/// canceled without touching the existing installation.
/// </summary>
public static class InstallOperation
{
    public static async Task RunAsync(OperationRequest request, OperationDependencies dependencies,
        Action<OperationEvent>? report, CancellationToken cancellationToken)
    {
        if (request.LaunchAfter && dependencies.Launch is null)
        {
            throw new InvalidOperationException("The launch dependency is missing");
        }
        cancellationToken.ThrowIfCancellationRequested();
        report?.Invoke(new OperationEvent(OperationStage.Resolving));
        var asset = await dependencies.ResolveAsset(cancellationToken).ConfigureAwait(false);
        if (asset.Name.Length == 0 || asset.Name is "." or ".." || asset.Name.IndexOfAny(['\\', '/', ':']) >= 0
            || Path.GetFileName(asset.Name) != asset.Name)
        {
            throw new ManagerException($"Invalid archive name \"{asset.Name}\"");
        }
        DirectoryInfo temporary;
        try
        {
            temporary = Directory.CreateTempSubdirectory("metrolist-manager-");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap("Create the download directory", error);
        }
        try
        {
            var archivePath = Path.Combine(temporary.FullName, asset.Name);
            report?.Invoke(new OperationEvent(OperationStage.Downloading, 0, asset.Size));
            await dependencies.Downloader.DownloadAsync(asset, archivePath,
                (downloaded, total) => report?.Invoke(new OperationEvent(OperationStage.Downloading, downloaded, total)),
                cancellationToken).ConfigureAwait(false);

            report?.Invoke(new OperationEvent(OperationStage.Verifying));
            using var archive = OpenPayload(archivePath, request.Target);
            await Task.Run(() => archive.Verify(cancellationToken), cancellationToken).ConfigureAwait(false);

            if (dependencies.EnsureStopped is not null)
            {
                report?.Invoke(new OperationEvent(OperationStage.Waiting));
                cancellationToken.ThrowIfCancellationRequested();
                await dependencies.EnsureStopped(cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();

            report?.Invoke(new OperationEvent(OperationStage.Installing));
            var marker = Installer.Apply(new ApplyRequest
            {
                Archive = archive,
                Architecture = request.Target.Architecture,
                InstallRoot = request.InstallRoot,
                ManagerSource = request.ManagerSource,
                ExpectedVersion = request.Target.Version,
                DesktopShortcut = request.DesktopShortcut,
            });
            report?.Invoke(new OperationEvent(OperationStage.Registering));
            try
            {
                dependencies.Registrar.Register(request.InstallRoot, request.Target.Version, marker.DesktopShortcut);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                throw ManagerException.Wrap("Register the installation", error);
            }
            if (request.LaunchAfter)
            {
                report?.Invoke(new OperationEvent(OperationStage.Launching));
                try
                {
                    dependencies.Launch!(Installer.LauncherPath(request.InstallRoot));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw ManagerException.Wrap("Launch Metrolist Desktop", error);
                }
            }
            report?.Invoke(new OperationEvent(OperationStage.Complete));
        }
        finally
        {
            try
            {
                temporary.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static PayloadArchive OpenPayload(string archivePath, ReleaseTarget target)
    {
        try
        {
            return PayloadArchive.Open(archivePath, target.Version, target.Architecture);
        }
        catch (PayloadVersionMismatchException error) when (target.IsNightly)
        {
            // The nightly tag keeps its asset names, so a rebuild replaces the package this installer was built for.
            throw new ManagerException(
                $"A newer nightly replaced {target.Version}. Download the current nightly installer and run it again.", error);
        }
    }
}
