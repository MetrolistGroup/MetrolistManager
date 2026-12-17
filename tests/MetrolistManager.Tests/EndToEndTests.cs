using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using MetrolistManager.Core;
using MetrolistManager.Core.Windows;
using Microsoft.Win32;

namespace MetrolistManager.Tests;

/// <summary>
/// Installs into the real per-user registry and Start Menu, so it runs only when METROLIST_MANAGER_E2E_BINARY names a
/// built manager. METROLIST_MANAGER_E2E_PAYLOAD and METROLIST_MANAGER_E2E_VERSION replace the synthetic payloads with a
/// real portable ZIP.
/// </summary>
[Collection(nameof(ManagerLock))]
[SupportedOSPlatform("windows")]
public sealed class EndToEndTests
{
    [Fact]
    public async Task Install_update_and_uninstall()
    {
        var binary = Environment.GetEnvironmentVariable("METROLIST_MANAGER_E2E_BINARY");
        Assert.SkipWhen(!OperatingSystem.IsWindows() || string.IsNullOrEmpty(binary),
            "set METROLIST_MANAGER_E2E_BINARY on Windows to run against the real registry and Start Menu");
        Assert.Null(InstallationRegistry.Load());
        using var temp = new TempDirectory();
        var steps = new List<(string Payload, string Version)>
        {
            (TestFiles.WriteZip(temp.Path, E2EPayload("14.0.0")), "14.0.0"),
            (TestFiles.WriteZip(temp.Path, E2EPayload("14.0.1")), "14.0.1"),
        };
        if (Environment.GetEnvironmentVariable("METROLIST_MANAGER_E2E_PAYLOAD") is { Length: > 0 } payload)
        {
            var version = Environment.GetEnvironmentVariable("METROLIST_MANAGER_E2E_VERSION")!;
            // Installing the same release twice covers repair over an existing installation.
            steps = [(payload, version), (payload, version)];
        }
        var root = temp.Combine("Metrolist");
        try
        {
            foreach (var (archive, version) in steps)
            {
                await InstallAsync(binary!, root, archive, version);
                AssertDesktopUpdaterContract(root, version);
            }

            // Apps and Features runs the registered QuietUninstallString.
            string? quiet;
            using (var key = Registry.CurrentUser.OpenSubKey(InstallationRegistry.UninstallRegistryPath))
            {
                quiet = key?.GetValue("QuietUninstallString") as string;
            }
            var manager = Installer.ManagerPath(root);
            Assert.Equal($"\"{manager}\" uninstall --silent", quiet);
            using (var uninstall = Process.Start(new ProcessStartInfo(manager, ["uninstall", "--silent"]) { UseShellExecute = false })!)
            {
                await uninstall.WaitForExitAsync(TestContext.Current.CancellationToken);
                Assert.Equal(0, uninstall.ExitCode);
            }
            var deadline = Environment.TickCount64 + 60_000;
            // Load() would remove a stale registration itself, so check that the uninstaller removed both keys.
            while (Directory.Exists(root) || RegistryKeyExists(InstallationRegistry.AppRegistryPath)
                || RegistryKeyExists(InstallationRegistry.UninstallRegistryPath))
            {
                Assert.True(Environment.TickCount64 < deadline, "uninstall did not finish");
                await Task.Delay(250, TestContext.Current.CancellationToken);
            }
            // The uninstall worker holds the manager lock until it exits, after it has removed the installation.
            while (!TryAcquireManagerLock())
            {
                Assert.True(Environment.TickCount64 < deadline, "the uninstall worker did not release the manager lock");
                await Task.Delay(250, TestContext.Current.CancellationToken);
            }
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            Assert.False(File.Exists(Path.Combine(programs, "Metrolist.lnk")), "the Start Menu shortcut remains after uninstall");
        }
        finally
        {
            try
            {
                InstallationRegistry.Unregister();
            }
            catch (ManagerException)
            {
            }
        }
    }

    private static async Task InstallAsync(string binary, string root, string archive, string version)
    {
        var content = await File.ReadAllBytesAsync(archive);
        using var http = new HttpClient(new PayloadHandler(content));
        var client = new GitHubReleaseClient(http, "MetrolistManager/e2e");
        var asset = new ReleaseAsset("payload.zip", "https://payload.example.test/payload.zip",
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content)), content.Length);
        await InstallOperation.RunAsync(new OperationRequest
        {
            Target = new ReleaseTarget(version, TargetArchitectures.Current),
            InstallRoot = root,
            ManagerSource = binary,
            DesktopShortcut = false,
        }, new OperationDependencies
        {
            ResolveAsset = _ => Task.FromResult(asset),
            Downloader = client,
            Registrar = new InstallationRegistry(),
        }, null, TestContext.Current.CancellationToken);
    }

    /// <summary>Checks what Metrolist Desktop's DesktopUpdateManager reads before it offers an in-app update.</summary>
    private static void AssertDesktopUpdaterContract(string root, string version)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(InstallationRegistry.AppRegistryPath))
        {
            Assert.NotNull(key);
            Assert.True(FileSystem.SamePathText(root, (string)key.GetValue("InstallLocation")!));
            Assert.Equal(version, key.GetValue("Version"));
        }
        using var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, Installer.ManagerDirectoryName, "install.json")));
        Assert.Equal(1, marker.RootElement.GetProperty("schema").GetInt32());
        Assert.Equal("com.metrolist.desktop", marker.RootElement.GetProperty("appId").GetString());
        Assert.Equal(version, marker.RootElement.GetProperty("version").GetString());
        Assert.True(File.Exists(Installer.LauncherPath(root)));
        Assert.True(File.Exists(Installer.ManagerPath(root)));
    }

    private static bool TryAcquireManagerLock()
    {
        try
        {
            ManagerLock.Acquire().Dispose();
            return true;
        }
        catch (ManagerException)
        {
            return false;
        }
    }

    private static bool RegistryKeyExists(string path)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key is not null;
    }

    private static Dictionary<string, string> E2EPayload(string version) =>
        TestFiles.Payload(version, new() { ["app/Metrolist.cfg"] = "[Application]", ["runtime/bin/server.dll"] = version });

    private sealed class PayloadHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content), RequestMessage = request });
    }
}
