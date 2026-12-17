using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class PayloadArchiveTests
{
    [Fact]
    public void Open_and_extract_a_valid_payload()
    {
        using var temp = new TempDirectory();
        var archivePath = TestFiles.WriteZip(temp.Path, TestFiles.Payload("14.0.1", new() { ["runtime/bin/java.exe"] = "runtime" }));
        using var archive = PayloadArchive.Open(archivePath, "14.0.1", TargetArchitectures.Current);
        Assert.Equal("Metrolist.exe", archive.Manifest.Launcher);

        var destination = temp.Combine("app");
        archive.Extract(destination);
        Assert.Equal("runtime", File.ReadAllText(Path.Combine(destination, "runtime", "bin", "java.exe")));
    }

    public static TheoryData<string, Dictionary<string, string>, string> UnsafePayloads => new()
    {
        { "traversal", TestFiles.Payload("14.0.1", new() { ["../outside"] = "bad" }), "unsafe path" },
        { "embedded traversal segment", TestFiles.Payload("14.0.1", new() { ["runtime/../alias"] = "bad" }), "unsafe path" },
        { "empty path segment", TestFiles.Payload("14.0.1", new() { ["runtime//java.exe"] = "bad" }), "unsafe path" },
        { "absolute path", TestFiles.Payload("14.0.1", new() { ["/etc/passwd"] = "bad" }), "unsafe path" },
        { "backslash", TestFiles.Payload("14.0.1", new() { [@"runtime\java.exe"] = "bad" }), "unsafe path" },
        { "wrong version", TestFiles.Payload("14.0.1", new() { [PayloadArchive.ManifestName] = TestFiles.ManifestJson("14.0.2") }), "does not match" },
        { "missing launcher", new() { [PayloadArchive.ManifestName] = TestFiles.ManifestJson("14.0.1") }, "launcher" },
        { "trailing dot alias", TestFiles.Payload("14.0.1", new() { ["settings."] = "bad" }), "unsafe Windows path" },
        { "alternate data stream", TestFiles.Payload("14.0.1", new() { ["Metrolist.exe:stream"] = "bad" }), "unsafe Windows path" },
        { "reserved device name", TestFiles.Payload("14.0.1", new() { ["con.txt"] = "bad" }), "reserved Windows path" },
        { "reserved console alias", TestFiles.Payload("14.0.1", new() { ["CONOUT$.txt"] = "bad" }), "reserved Windows path" },
        { "reserved superscript device name", TestFiles.Payload("14.0.1", new() { ["COM¹.txt"] = "bad" }), "reserved Windows path" },
        { "case-insensitive duplicate", TestFiles.Payload("14.0.1", new() { ["metrolist.EXE"] = "bad" }), "duplicate path" },
        { "file used as directory", TestFiles.Payload("14.0.1", new() { ["runtime"] = "file", ["runtime/java"] = "bad" }), "also used as a directory" },
        { "trailing manifest data", TestFiles.Payload("14.0.1", new() { [PayloadArchive.ManifestName] = TestFiles.ManifestJson("14.0.1") + "{}" }), "Decode install manifest" },
        { "unknown manifest field", TestFiles.Payload("14.0.1", new() { [PayloadArchive.ManifestName] = TestFiles.ManifestJson("14.0.1").Replace("}", ",\"extra\":1}", StringComparison.Ordinal) }), "Decode install manifest" },
    };

    [Theory]
    [MemberData(nameof(UnsafePayloads))]
    public void Open_rejects_unsafe_and_mismatched_payloads(string name, Dictionary<string, string> files, string message)
    {
        using var temp = new TempDirectory();
        var error = Assert.ThrowsAny<ManagerException>(() =>
            PayloadArchive.Inspect(TestFiles.WriteZip(temp.Path, files), "14.0.1", TargetArchitectures.Current));
        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{name}: {error.Message}");
    }

    [Fact]
    public void Open_rejects_a_payload_for_another_architecture()
    {
        using var temp = new TempDirectory();
        var other = TargetArchitectures.Current == TargetArchitecture.X64 ? TargetArchitecture.Arm64 : TargetArchitecture.X64;
        var files = TestFiles.Payload("14.0.1", new() { [PayloadArchive.ManifestName] = TestFiles.ManifestJson("14.0.1", other) });
        var error = Assert.Throws<ManagerException>(() =>
            PayloadArchive.Inspect(TestFiles.WriteZip(temp.Path, files), "14.0.1", TargetArchitectures.Current));
        Assert.Contains("expected windows/", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_rejects_an_invalid_expected_version()
    {
        using var temp = new TempDirectory();
        var files = TestFiles.Payload("banana", null);
        var error = Assert.Throws<ManagerException>(() =>
            PayloadArchive.Inspect(TestFiles.WriteZip(temp.Path, files), "banana", TargetArchitectures.Current));
        Assert.Contains("Invalid expected payload version", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_rejects_corrupt_file_data()
    {
        using var temp = new TempDirectory();
        var archivePath = TestFiles.WriteStoredPayload(temp.Path, "14.0.1");
        TestFiles.CorruptLauncher(archivePath);
        using var archive = PayloadArchive.Open(archivePath, "14.0.1", TargetArchitectures.Current);
        Assert.Throws<ManagerException>(() => archive.Verify(TestContext.Current.CancellationToken));
    }
}
