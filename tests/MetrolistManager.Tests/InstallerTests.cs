using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class InstallerTests
{
    [Fact]
    public void Apply_installs_and_replaces_the_app_directory()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        var manager = TestFiles.WriteManager(temp.Path);
        Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1", new() { ["old.txt"] = "old" })),
            InstallRoot = root,
            ManagerSource = manager,
            ExpectedVersion = "14.0.1",
            DesktopShortcut = true,
        });
        Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.2", new() { ["new.txt"] = "new" })),
            InstallRoot = root,
            ManagerSource = Installer.ManagerPath(root),
            ExpectedVersion = "14.0.2",
        });

        Assert.False(File.Exists(Path.Combine(root, Installer.AppDirectoryName, "old.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(root, Installer.AppDirectoryName, "new.txt")));
        Assert.Equal("manager", File.ReadAllText(Installer.ManagerPath(root)));
        var marker = Installer.ReadMarker(root);
        Assert.Equal("14.0.2", marker.Version);
        Assert.True(marker.DesktopShortcut, "an update without a shortcut choice kept the earlier choice");
    }

    [Fact]
    public void Apply_rejects_an_unowned_non_empty_directory()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Documents");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "personal.txt"), "keep");
        var error = Assert.Throws<ManagerException>(() => Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")),
            InstallRoot = root,
            ManagerSource = TestFiles.WriteManager(temp.Path),
            ExpectedVersion = "14.0.1",
        }));
        Assert.Contains("not owned", error.Message, StringComparison.Ordinal);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(root, "personal.txt")));
    }

    [Fact]
    public void Apply_checks_the_manager_before_removing_the_existing_app()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        InstallOld(temp, root);
        Assert.Throws<ManagerException>(() => Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.2")),
            InstallRoot = root,
            ManagerSource = temp.Combine("missing.exe"),
            ExpectedVersion = "14.0.2",
        }));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, Installer.AppDirectoryName, "old.txt")));
    }

    [Fact]
    public void Apply_verifies_the_payload_before_removing_the_existing_app()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        InstallOld(temp, root);
        var corrupt = TestFiles.WriteStoredPayload(temp.Path, "14.0.2");
        TestFiles.CorruptLauncher(corrupt);
        Assert.Throws<ManagerException>(() => Installer.Apply(new ApplyRequest
        {
            ArchivePath = corrupt,
            InstallRoot = root,
            ManagerSource = TestFiles.WriteManager(temp.Path),
            ExpectedVersion = "14.0.2",
        }));
        Assert.Equal("old", File.ReadAllText(Path.Combine(root, Installer.AppDirectoryName, "old.txt")));
    }

    [Fact]
    public void A_failed_fresh_install_stays_retryable()
    {
        using var temp = new TempDirectory();
        var root = temp.Combine("Metrolist");
        var manager = TestFiles.WriteManager(temp.Path);
        var archivePath = TestFiles.WriteStoredPayload(temp.Path, "14.0.1");
        using (var archive = PayloadArchive.Open(archivePath, "14.0.1", TargetArchitectures.Current))
        {
            archive.Verify(TestContext.Current.CancellationToken);
            // The file changes after verification, so extraction must catch it.
            TestFiles.CorruptLauncher(archivePath);
            Assert.Throws<ManagerException>(() => Installer.Apply(new ApplyRequest
            {
                Archive = archive,
                InstallRoot = root,
                ManagerSource = manager,
                ExpectedVersion = "14.0.1",
            }));
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1")),
            InstallRoot = root,
            ManagerSource = manager,
            ExpectedVersion = "14.0.1",
        });
        Assert.True(File.Exists(Installer.LauncherPath(root)));
    }

    [Theory]
    [InlineData("""{"schema":1,"appId":"com.metrolist.desktop","installationId":"0123456789abcdef0123456789abcdef","version":"14.0.1","desktopShortcut":false}{}""")]
    [InlineData("""{"schema":1,"appId":"com.metrolist.desktop","installationId":"0123456789abcdef","version":"14.0.1","desktopShortcut":false}""")]
    [InlineData("""{"schema":2,"appId":"com.metrolist.desktop","installationId":"0123456789abcdef0123456789abcdef","version":"14.0.1","desktopShortcut":false}""")]
    [InlineData("""{"schema":1,"appId":"com.metrolist.desktop","installationId":"0123456789abcdef0123456789abcdef","version":"14.0","desktopShortcut":false}""")]
    public void ReadMarker_rejects_invalid_markers(string marker)
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(temp.Combine(Installer.ManagerDirectoryName));
        File.WriteAllText(temp.Combine(Installer.ManagerDirectoryName, "install.json"), marker);
        Assert.Throws<ManagerException>(() => Installer.ReadMarker(temp.Path));
    }

    private static void InstallOld(TempDirectory temp, string root) =>
        Installer.Apply(new ApplyRequest
        {
            ArchivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1", new() { ["old.txt"] = "old" })),
            InstallRoot = root,
            ManagerSource = TestFiles.WriteManager(temp.Path),
            ExpectedVersion = "14.0.1",
        });

    [Fact]
    public void RemoveAll_leaves_link_targets_untouched()
    {
        using var temp = new TempDirectory();
        var outside = Directory.CreateDirectory(temp.Combine("outside")).FullName;
        var kept = Path.Combine(outside, "kept.txt");
        File.WriteAllText(kept, "kept");
        File.SetAttributes(kept, FileAttributes.ReadOnly);
        var tree = Directory.CreateDirectory(temp.Combine("tree")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(tree, "link"), outside);

        FileSystem.RemoveAll(tree);

        Assert.False(Directory.Exists(tree));
        Assert.True(File.GetAttributes(kept).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(kept, FileAttributes.Normal);
    }
}
