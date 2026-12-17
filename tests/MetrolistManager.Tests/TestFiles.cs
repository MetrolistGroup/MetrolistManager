using System.IO.Compression;
using System.Text;
using MetrolistManager.Core;

namespace MetrolistManager.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory() => Path = Directory.CreateTempSubdirectory("metrolist-manager-test-").FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            FileSystem.RemoveAll(Path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class TestFiles
{
    public const string CorruptibleLauncher = "unique-launcher-contents";

    public static string ManifestJson(string version, TargetArchitecture? architecture = null) =>
        $$"""{"schema":1,"appId":"com.metrolist.desktop","version":"{{version}}","platform":"windows","architecture":"{{(architecture ?? TargetArchitectures.Current).ManifestName()}}","launcher":"Metrolist.exe"}""";

    public static Dictionary<string, string> Payload(string version, Dictionary<string, string>? extra = null)
    {
        var files = new Dictionary<string, string>
        {
            [PayloadArchive.ManifestName] = ManifestJson(version),
            ["Metrolist.exe"] = "launcher",
        };
        foreach (var (name, content) in extra ?? [])
        {
            files[name] = content;
        }
        return files;
    }

    public static string WriteZip(string directory, IReadOnlyDictionary<string, string> files, bool stored = false)
    {
        var path = System.IO.Path.Combine(directory, $"payload-{Guid.NewGuid():N}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return path;
    }

    /// <summary>Flips one byte of the stored launcher so its CRC no longer matches.</summary>
    public static void CorruptLauncher(string archive)
    {
        var data = File.ReadAllBytes(archive);
        var offset = data.AsSpan().IndexOf(Encoding.UTF8.GetBytes(CorruptibleLauncher));
        Assert.True(offset >= 0, "launcher contents not found in stored ZIP");
        data[offset] ^= 0xff;
        File.WriteAllBytes(archive, data);
    }

    public static string WriteStoredPayload(string directory, string version) =>
        WriteZip(directory, new Dictionary<string, string>
        {
            [PayloadArchive.ManifestName] = ManifestJson(version),
            ["Metrolist.exe"] = CorruptibleLauncher,
        }, stored: true);

    public static string WriteManager(string directory)
    {
        var path = System.IO.Path.Combine(directory, "manager.exe");
        File.WriteAllText(path, "manager");
        return path;
    }
}
