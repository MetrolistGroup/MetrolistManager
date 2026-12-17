using System.Runtime.Versioning;
using System.Security.Principal;

namespace MetrolistManager.Core.Windows;

/// <summary>One manager operation per user at a time, across sessions.</summary>
[SupportedOSPlatform("windows")]
public sealed class ManagerLock : IDisposable
{
    private readonly Mutex mutex;

    private ManagerLock(Mutex mutex) => this.mutex = mutex;

    public static ManagerLock Acquire()
    {
        string sid;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            sid = identity.User?.Value ?? throw new ManagerException("Read the current user SID: the token has no user");
        }
        Mutex mutex;
        bool created;
        try
        {
            mutex = new Mutex(initiallyOwned: false, $@"Global\MetrolistManager-{sid}", out created);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            throw ManagerException.Wrap("Create the manager lock", error);
        }
        if (!created)
        {
            mutex.Dispose();
            throw new ManagerException("Another Metrolist Manager operation is already running");
        }
        return new ManagerLock(mutex);
    }

    public void Dispose() => mutex.Dispose();
}
