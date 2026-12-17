using System.Globalization;

namespace MetrolistManager.Core;

/// <summary>Appends to %LOCALAPPDATA%\Metrolist\Manager\manager.log. Logging never fails an operation.</summary>
public static class ManagerLog
{
    private static readonly Lock Gate = new();
    private static StreamWriter? writer;

    /// <summary>The log directory, or null when Windows reports no local application data folder.</summary>
    public static string? DirectoryPath
    {
        get
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            return localAppData.Length == 0 ? null : Path.Combine(localAppData, "Metrolist", "Manager");
        }
    }

    public static void Open()
    {
        if (DirectoryPath is not { } directory)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(directory);
            var stream = new FileStream(Path.Combine(directory, "manager.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            lock (Gate)
            {
                writer = new StreamWriter(stream) { AutoFlush = true };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                writer?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.Now:yyyy/MM/dd HH:mm:ss} {message}"));
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>Closes the log so that purging user data can delete it.</summary>
    public static void Close()
    {
        lock (Gate)
        {
            var closing = writer;
            writer = null;
            try
            {
                closing?.Dispose();
            }
            catch (IOException)
            {
            }
        }
    }
}
