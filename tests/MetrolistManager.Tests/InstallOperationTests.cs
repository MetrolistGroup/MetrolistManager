using System.Security.Cryptography;
using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class InstallOperationTests
{
    [Fact]
    public async Task Run_verifies_waits_installs_registers_and_launches()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        var release = new LocalRelease(TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")));
        var registrar = new RecordingRegistrar();
        var stopped = false;
        string? launched = null;
        var stages = new List<OperationStage>();

        await InstallOperation.RunAsync(Request(root, temp, launch: true), new OperationDependencies
        {
            ResolveAsset = release.ResolveAsync,
            Downloader = release,
            Registrar = registrar,
            EnsureStopped = _ =>
            {
                stopped = true;
                return Task.CompletedTask;
            },
            Launch = path => launched = path,
        }, operationEvent => stages.Add(operationEvent.Stage), TestContext.Current.CancellationToken);

        Assert.True(stopped);
        Assert.Equal(root, registrar.Root);
        Assert.Equal(Installer.LauncherPath(root), launched);
        Assert.Equal(OperationStage.Complete, stages[^1]);
        var verifying = stages.IndexOf(OperationStage.Verifying);
        var waiting = stages.IndexOf(OperationStage.Waiting);
        Assert.True(verifying >= 0 && waiting >= 0, "the operation reported both the Verifying and Waiting stages");
        Assert.True(verifying < waiting, "the payload was verified before waiting for the app");
    }

    [Fact]
    public async Task Run_honors_cancellation_before_installing()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        using var cancellation = new CancellationTokenSource();
        var release = new LocalRelease(TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")), cancellation.Cancel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InstallOperation.RunAsync(Request(root, temp), new OperationDependencies
        {
            ResolveAsset = release.ResolveAsync,
            Downloader = release,
            Registrar = new RecordingRegistrar(),
        }, null, cancellation.Token));
        Assert.False(Directory.Exists(Path.Combine(root, Installer.AppDirectoryName)));
    }

    [Fact]
    public async Task Run_does_not_replace_the_app_when_shutdown_is_declined()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        var release = new LocalRelease(TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")));

        await Assert.ThrowsAsync<ManagerException>(() => InstallOperation.RunAsync(Request(root, temp), new OperationDependencies
        {
            ResolveAsset = release.ResolveAsync,
            Downloader = release,
            Registrar = new RecordingRegistrar(),
            EnsureStopped = _ => throw new ManagerException("shutdown declined"),
        }, null, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(root, Installer.AppDirectoryName)));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../app.zip")]
    [InlineData(@"C:\app.zip")]
    public async Task Run_rejects_unsafe_asset_names(string name)
    {
        using var temp = new TempDirectory();
        var release = new LocalRelease(TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")));
        await Assert.ThrowsAsync<ManagerException>(() => InstallOperation.RunAsync(Request(temp.Combine("Metrolist"), temp), new OperationDependencies
        {
            ResolveAsset = async token => (await release.ResolveAsync(token)) with { Name = name },
            Downloader = release,
            Registrar = new RecordingRegistrar(),
        }, null, TestContext.Current.CancellationToken));
    }

    private static OperationRequest Request(string root, TempDirectory temp, bool launch = false) => new()
    {
        Target = new ReleaseTarget("14.0.1", TargetArchitectures.Current),
        InstallRoot = root,
        ManagerSource = TestFiles.WriteManager(temp.Path),
        LaunchAfter = launch,
    };

    private sealed class LocalRelease(string archive, Action? afterDownload = null) : IAssetDownloader
    {
        public Task<ReleaseAsset> ResolveAsync(CancellationToken cancellationToken)
        {
            var content = File.ReadAllBytes(archive);
            return Task.FromResult(new ReleaseAsset("app.zip", "local", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content)), content.Length));
        }

        public Task DownloadAsync(ReleaseAsset asset, string destination, Action<long, long>? progress, CancellationToken cancellationToken)
        {
            File.Copy(archive, destination);
            progress?.Invoke(asset.Size, asset.Size);
            afterDownload?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingRegistrar : IInstallationRegistrar
    {
        public string? Root { get; private set; }

        public void Register(string root, string version, bool desktopShortcut) => Root = root;
    }
}
