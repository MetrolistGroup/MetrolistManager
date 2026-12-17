using MetrolistManager.Core.Windows;

namespace MetrolistManager.Core;

public static class FileSystem
{
    /// <summary>Deletes a file or directory tree. A missing path is not an error, like Go's os.RemoveAll. Links are removed, never followed.</summary>
    public static void RemoveAll(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception error) when (IsMissing(error))
        {
            return;
        }
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(path);
            }
            else
            {
                File.Delete(path);
            }
            return;
        }
        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            ClearReadOnly(new FileInfo(path));
            File.Delete(path);
            return;
        }
        ClearReadOnlyTree(new DirectoryInfo(path));
        Directory.Delete(path, recursive: true);
    }

    /// <summary>Replaces <paramref name="destination"/> with <paramref name="source"/>, flushing the move to disk on Windows.</summary>
    public static void ReplaceFile(string source, string destination)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Move(source, destination, overwrite: true);
            return;
        }
        if (Native.MoveFileEx(source, destination, Native.MoveFileReplaceExisting | Native.MoveFileWriteThrough))
        {
            return;
        }
        throw Native.LastError($"Move \"{source}\" to \"{destination}\"");
    }

    /// <summary>Whether two paths name the same file, comparing volume and file IDs on Windows.</summary>
    public static bool SameFile(string left, string right)
    {
        if (OperatingSystem.IsWindows())
        {
            var leftId = TryFileId(left);
            var rightId = TryFileId(right);
            if (leftId is not null && rightId is not null)
            {
                return leftId == rightId;
            }
        }
        else if (File.Exists(left) && File.Exists(right))
        {
            return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);
        }
        return SamePathText(left, right);
    }

    /// <summary>Compares absolute paths case-insensitively, for paths that may not exist yet.</summary>
    public static bool SamePathText(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static bool IsMissing(Exception error) => error is FileNotFoundException or DirectoryNotFoundException;

    private static (uint Volume, ulong File)? TryFileId(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!Native.GetFileInformationByHandle(handle, out var information))
            {
                return null;
            }
            return (information.VolumeSerialNumber, ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Clears read-only flags so the tree can be deleted, without touching anything behind a link.</summary>
    private static void ClearReadOnlyTree(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                continue;
            }
            ClearReadOnly(entry);
            if (entry is DirectoryInfo child)
            {
                ClearReadOnlyTree(child);
            }
        }
        ClearReadOnly(directory);
    }

    private static void ClearReadOnly(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
        {
            entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
