using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace MetrolistManager.Core.Windows;

/// <summary>Writes .lnk files through the shell's IShellLinkW, using source-generated COM so trimming keeps it working.</summary>
[SupportedOSPlatform("windows")]
public static partial class Shortcut
{
    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly StrategyBasedComWrappers ComWrappers = new();

    public static void Create(string path, string target, string workingDirectory)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Exception? failure = null;
        // Shell link objects want a single-threaded apartment, which UI-less and thread-pool callers do not have.
        var thread = new Thread(() =>
        {
            try
            {
                Save(path, target, workingDirectory);
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw ManagerException.Wrap($"Create shortcut \"{path}\"", failure);
        }
    }

    private static void Save(string path, string target, string workingDirectory)
    {
        var shellLinkInterface = typeof(IShellLinkW).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(ShellLinkClass, 0, ClassContextInProcessServer, shellLinkInterface, out var pointer));
        try
        {
            var link = (IShellLinkW)ComWrappers.GetOrCreateObjectForComInstance(pointer, CreateObjectFlags.None);
            link.SetPath(target);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription("Metrolist Desktop");
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }

    private const uint ClassContextInProcessServer = 0x1;

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint classContext, in Guid interfaceId, out nint instance);

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(nint file, int length, nint findData, uint flags);
        void GetIDList(out nint idList);
        void SetIDList(nint idList);
        void GetDescription(nint name, int length);
        void SetDescription(string name);
        void GetWorkingDirectory(nint directory, int length);
        void SetWorkingDirectory(string directory);
        void GetArguments(nint arguments, int length);
        void SetArguments(string arguments);
        void GetHotkey(out ushort hotkey);
        void SetHotkey(ushort hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation(nint iconPath, int length, out int iconIndex);
        void SetIconLocation(string iconPath, int iconIndex);
        void SetRelativePath(string relativePath, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath(string file);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        void Load(string fileName, uint mode);
        void Save(string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted(string fileName);
        void GetCurFile(out nint fileName);
    }
}
