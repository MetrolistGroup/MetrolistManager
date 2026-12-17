using System.IO.Compression;
using System.IO.Hashing;

namespace MetrolistManager.Core;

/// <summary>
/// A validated Metrolist portable ZIP. Opening checks every path and the manifest; <see cref="Verify"/> reads every
/// entry and checks its expanded size and CRC before anything on disk is replaced.
/// </summary>
public sealed class PayloadArchive : IDisposable
{
    public const string ManifestName = "install-manifest.json";
    public const string AppId = "com.metrolist.desktop";
    public const string Launcher = "Metrolist.exe";

    private const int MaxManifestSize = 64 << 10;
    private const long MaxExtractedSize = 8L << 30;
    private const int MaxArchiveFileCount = 100_000;
    private const int MaxRelativePath = 240;
    private const int MaxComponentLength = 255;

    private readonly ZipArchive zip;
    private readonly IReadOnlyList<Entry> entries;
    private bool verified;
    private bool disposed;

    private PayloadArchive(ZipArchive zip, IReadOnlyList<Entry> entries, InstallManifest manifest)
    {
        this.zip = zip;
        this.entries = entries;
        Manifest = manifest;
    }

    public InstallManifest Manifest { get; }

    public static PayloadArchive Open(string archivePath, string expectedVersion, TargetArchitecture architecture)
    {
        ZipArchive zip;
        try
        {
            // Write sharing matches Go's zip reader. Extract re-checks every CRC, and the unbuffered
            // stream makes it read the file again instead of bytes cached during Verify.
            var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);
            try
            {
                zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap("Open payload", error);
        }
        try
        {
            return Inspect(zip, expectedVersion, architecture);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    public static InstallManifest Inspect(string archivePath, string expectedVersion, TargetArchitecture architecture)
    {
        using var archive = Open(archivePath, expectedVersion, architecture);
        return archive.Manifest;
    }

    public void Verify(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (verified)
        {
            return;
        }
        long total = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Directory)
            {
                continue;
            }
            total += CopyChecked(entry, Stream.Null, "Verify", cancellationToken);
            if (total > MaxExtractedSize)
            {
                throw new ManagerException("The payload expands beyond the 8 GiB safety limit");
            }
        }
        verified = true;
    }

    public void Extract(string destination)
    {
        Verify();
        var root = Path.GetFullPath(destination);
        long extracted = 0;
        foreach (var entry in entries)
        {
            var target = Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (entry.Directory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap($"Create payload directory \"{entry.Path}\"", error);
            }
            FileStream output;
            try
            {
                output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw ManagerException.Wrap($"Create payload file \"{entry.Path}\"", error);
            }
            try
            {
                using (output)
                {
                    extracted += CopyChecked(entry, output, "Extract", CancellationToken.None);
                }
            }
            catch
            {
                TryDelete(target);
                throw;
            }
            if (extracted > MaxExtractedSize)
            {
                throw new ManagerException("The payload expands beyond the 8 GiB safety limit");
            }
        }
    }

    public void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            zip.Dispose();
        }
    }

    private static long CopyChecked(Entry entry, Stream output, string action, CancellationToken cancellationToken)
    {
        var crc = new Crc32();
        long written = 0;
        try
        {
            using var input = entry.Zip.Open();
            var buffer = new byte[81920];
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                written += read;
                if (written > entry.Zip.Length)
                {
                    break;
                }
                crc.Append(buffer.AsSpan(0, read));
                output.Write(buffer, 0, read);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw ManagerException.Wrap($"{action} payload file \"{entry.Path}\"", error);
        }
        if (written != entry.Zip.Length)
        {
            throw new ManagerException($"Payload file \"{entry.Path}\" has an invalid expanded size");
        }
        if (crc.GetCurrentHashAsUInt32() != entry.Zip.Crc32)
        {
            throw new ManagerException($"Payload file \"{entry.Path}\" failed its CRC check");
        }
        return written;
    }

    private static PayloadArchive Inspect(ZipArchive zip, string expectedVersion, TargetArchitecture architecture)
    {
        if (zip.Entries.Count > MaxArchiveFileCount)
        {
            throw new ManagerException($"The payload contains too many files: {zip.Entries.Count}");
        }
        var entries = new List<Entry>(zip.Entries.Count);
        var types = new Dictionary<string, bool>(zip.Entries.Count, StringComparer.Ordinal);
        long total = 0;
        Entry? manifestEntry = null;
        foreach (var file in zip.Entries)
        {
            var clean = SafeArchivePath(file.FullName);
            var key = clean.ToLowerInvariant();
            if (types.ContainsKey(key))
            {
                throw new ManagerException($"The payload contains duplicate path \"{file.FullName}\"");
            }
            var directory = IsDirectory(file);
            if (!directory && !IsRegularFile(file))
            {
                throw new ManagerException($"The payload contains unsupported file type \"{file.FullName}\"");
            }
            if (file.Length < 0 || file.Length > MaxExtractedSize - total)
            {
                throw new ManagerException("The payload expands beyond the 8 GiB safety limit");
            }
            total += file.Length;
            types[key] = directory;
            var entry = new Entry(file, clean, directory);
            entries.Add(entry);
            if (clean == ManifestName)
            {
                manifestEntry = entry;
            }
        }
        foreach (var name in types.Keys)
        {
            for (var parent = ParentOf(name); parent is not null; parent = ParentOf(parent))
            {
                if (types.TryGetValue(parent, out var isDirectory) && !isDirectory)
                {
                    throw new ManagerException($"Payload file \"{parent}\" is also used as a directory");
                }
            }
        }
        if (manifestEntry is null)
        {
            throw new ManagerException("The payload is missing install-manifest.json at its root");
        }
        if (manifestEntry.Directory || manifestEntry.Zip.Length > MaxManifestSize)
        {
            throw new ManagerException("The install manifest is not a valid file");
        }
        var manifest = ReadManifest(manifestEntry);
        ValidateManifest(manifest, expectedVersion, architecture);
        if (!types.TryGetValue(manifest.Launcher!.ToLowerInvariant(), out var launcherIsDirectory) || launcherIsDirectory)
        {
            throw new ManagerException($"Payload launcher \"{manifest.Launcher}\" is missing or is not a file");
        }
        return new PayloadArchive(zip, entries, manifest);
    }

    private static InstallManifest ReadManifest(Entry entry)
    {
        try
        {
            using var stream = entry.Zip.Open();
            return StrictJson.Read(stream, MaxManifestSize, StrictJsonContext.Default.InstallManifest, "install manifest");
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            throw ManagerException.Wrap("Read install manifest", error);
        }
    }

    private static void ValidateManifest(InstallManifest manifest, string expectedVersion, TargetArchitecture architecture)
    {
        try
        {
            AppVersion.Validate(expectedVersion);
        }
        catch (ManagerException error)
        {
            throw ManagerException.Wrap($"Invalid expected payload version \"{expectedVersion}\"", error);
        }
        if (manifest.Schema != 1)
        {
            throw new ManagerException($"Unsupported install manifest schema {manifest.Schema}");
        }
        if (manifest.AppId != AppId)
        {
            throw new ManagerException($"Unexpected app ID \"{manifest.AppId}\"");
        }
        if (manifest.Version != expectedVersion)
        {
            throw new PayloadVersionMismatchException(
                $"Payload version \"{manifest.Version}\" does not match installer version \"{expectedVersion}\"");
        }
        var expectedArchitecture = architecture.ManifestName();
        if (manifest.Platform != "windows" || manifest.Architecture != expectedArchitecture)
        {
            throw new ManagerException($"The payload targets {manifest.Platform}/{manifest.Architecture}, expected windows/{expectedArchitecture}");
        }
        if (manifest.Launcher != Launcher)
        {
            throw new ManagerException($"Unexpected payload launcher \"{manifest.Launcher}\"");
        }
    }

    private static bool IsDirectory(ZipArchiveEntry entry)
    {
        if (entry.FullName.EndsWith('/'))
        {
            return true;
        }
        var unixType = UnixType(entry);
        return unixType == 0x4000 || (UnixMode(entry) == 0 && (entry.ExternalAttributes & 0x10) != 0);
    }

    private static bool IsRegularFile(ZipArchiveEntry entry)
    {
        var unixType = UnixType(entry);
        return unixType is 0 or 0x8000;
    }

    private static int UnixMode(ZipArchiveEntry entry) => (int)((uint)entry.ExternalAttributes >> 16);

    private static int UnixType(ZipArchiveEntry entry) => UnixMode(entry) & 0xF000;

    private static string? ParentOf(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash > 0 ? path[..slash] : null;
    }

    internal static string SafeArchivePath(string name)
    {
        if (name.Length == 0 || name.Contains('\0', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal))
        {
            throw Unsafe("unsafe path", name);
        }
        var trimmed = name.EndsWith('/') ? name[..^1] : name;
        var components = trimmed.Split('/');
        foreach (var component in components)
        {
            if (component is "" or "." or "..")
            {
                throw Unsafe("unsafe path", name);
            }
        }
        if (trimmed.Length > MaxRelativePath)
        {
            throw new ManagerException($"Payload path is too long \"{name}\"");
        }
        foreach (var component in components)
        {
            if (component.EndsWith('.') || component.EndsWith(' '))
            {
                throw Unsafe("unsafe Windows path", name);
            }
            if (component.Length > MaxComponentLength)
            {
                throw new ManagerException($"Payload path component is too long \"{name}\"");
            }
            foreach (var character in component)
            {
                if (character < 32 || "<>:\"|?*".Contains(character, StringComparison.Ordinal))
                {
                    throw Unsafe("unsafe Windows path", name);
                }
            }
            var dot = component.IndexOf('.', StringComparison.Ordinal);
            if (IsReservedWindowsName((dot >= 0 ? component[..dot] : component).ToUpperInvariant()))
            {
                throw Unsafe("reserved Windows path", name);
            }
        }
        return trimmed;
    }

    private static bool IsReservedWindowsName(string name)
    {
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$")
        {
            return true;
        }
        // COM1-9 and LPT1-9, including the superscript digits Windows also maps to devices.
        return name.Length == 4
            && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
            && ((name[3] >= '1' && name[3] <= '9') || name[3] is '¹' or '²' or '³');
    }

    private static ManagerException Unsafe(string kind, string name) => new($"The payload contains {kind} \"{name}\"");

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record Entry(ZipArchiveEntry Zip, string Path, bool Directory);
}

/// <summary>The payload is a different Metrolist version than the one this manager build is bound to.</summary>
public sealed class PayloadVersionMismatchException(string message) : ManagerException(message);
