using MetrolistManager.Core.Windows;

namespace MetrolistManager.Core;

public static class FileSystem
{
    /// <summary>Deletes a file or directory tree. A missing path is not an error, like Go's os.RemoveAll.</summary>
    public static void RemoveAll(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists)
        {
            ClearReadOnly(info);
            info.Delete();
            return;
        }
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            return;
        }
        if (directory.LinkTarget is not null)
        {
            directory.Delete();
            return;
        }
        foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = 0,
            IgnoreInaccessible = false,
        }))
        {
            ClearReadOnly(entry);
        }
        ClearReadOnly(directory);
        directory.Delete(recursive: true);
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

    private static void ClearReadOnly(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
        {
            entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
