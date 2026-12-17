using System.Globalization;

namespace MetrolistManager.Core;

public enum ManagerCommand
{
    Install,
    Update,
    Repair,
    Uninstall,
    UninstallWorker,
}

/// <summary>
/// Command-line options. The syntax matches Go's flag package, which the Go manager used, because WinGet, Apps and
/// Features and Metrolist Desktop's updater all pass these arguments.
/// </summary>
public sealed record ManagerOptions
{
    public ManagerCommand Command { get; init; } = ManagerCommand.Install;
    public bool Silent { get; init; }
    public string InstallRoot { get; init; } = "";
    public bool RootSet { get; init; }
    public bool DesktopShortcut { get; init; }
    public bool DesktopSet { get; init; }
    public bool Launch { get; init; } = true;
    public uint RunningPid { get; init; }
    public uint ParentPid { get; init; }
    public string InstallationId { get; init; } = "";
    public bool Force { get; init; }
    public bool AllowDowngrade { get; init; }
    public bool PurgeData { get; init; }

    /// <summary>Set after startup when a registered installation exists.</summary>
    public bool Installed { get; init; }

    private static readonly Dictionary<string, ManagerCommand> Commands = new(StringComparer.Ordinal)
    {
        ["install"] = ManagerCommand.Install,
        ["update"] = ManagerCommand.Update,
        ["repair"] = ManagerCommand.Repair,
        ["uninstall"] = ManagerCommand.Uninstall,
        ["uninstall-worker"] = ManagerCommand.UninstallWorker,
    };

    private static readonly HashSet<string> BooleanFlags =
        ["silent", "desktop-shortcut", "launch", "force", "allow-downgrade", "purge-data"];

    private static readonly HashSet<string> ValueFlags = ["install-dir", "pid", "parent-pid", "installation-id"];

    private static readonly Dictionary<ManagerCommand, HashSet<string>> AllowedFlags = new()
    {
        [ManagerCommand.Install] = ["silent", "install-dir", "desktop-shortcut", "launch", "force", "allow-downgrade"],
        [ManagerCommand.Update] = ["silent", "pid", "desktop-shortcut", "launch", "force", "allow-downgrade"],
        [ManagerCommand.Repair] = ["silent", "desktop-shortcut", "launch", "force", "allow-downgrade"],
        [ManagerCommand.Uninstall] = ["silent", "purge-data", "force"],
        [ManagerCommand.UninstallWorker] = ["silent", "install-dir", "parent-pid", "installation-id"],
    };

    /// <summary>
    /// Parses <paramref name="arguments"/>. On failure, <paramref name="options"/> still reports whether --silent was
    /// requested, so the error is not shown in a window to an unattended caller.
    /// </summary>
    public static bool TryParse(IReadOnlyList<string> arguments, out ManagerOptions options, out string? error)
    {
        var silentRequested = arguments.Any(argument => argument is "--silent" or "--silent=true");
        options = new ManagerOptions { Silent = silentRequested };
        error = Parse(arguments, ref options);
        if (error is not null && silentRequested)
        {
            options = options with { Silent = true };
        }
        return error is null;
    }

    private static string? Parse(IReadOnlyList<string> arguments, ref ManagerOptions options)
    {
        var index = 0;
        var command = ManagerCommand.Install;
        if (arguments.Count > 0 && !arguments[0].StartsWith('-'))
        {
            if (!Commands.TryGetValue(arguments[0], out command))
            {
                return $"Unknown command \"{arguments[0]}\"";
            }
            index = 1;
        }
        // Go's flag package resets each boolean to its default before parsing.
        options = options with { Command = command, Silent = false };
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            if (argument.Length < 2 || argument[0] != '-')
            {
                break;
            }
            if (argument == "--")
            {
                index++;
                break;
            }
            var name = argument[(argument[1] == '-' ? 2 : 1)..];
            if (name.Length == 0 || name[0] == '-' || name[0] == '=')
            {
                return $"Bad flag syntax: {argument}";
            }
            string? value = null;
            var equals = name.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                value = name[(equals + 1)..];
                name = name[..equals];
            }
            if (BooleanFlags.Contains(name))
            {
                bool flag = true;
                if (value is not null && !TryParseBoolean(value, out flag))
                {
                    return $"Invalid boolean value \"{value}\" for --{name}";
                }
                options = SetBoolean(options, name, flag);
            }
            else if (ValueFlags.Contains(name))
            {
                if (value is null)
                {
                    if (index + 1 >= arguments.Count)
                    {
                        return $"Flag needs an argument: --{name}";
                    }
                    value = arguments[++index];
                }
                var failure = SetValue(ref options, name, value);
                if (failure is not null)
                {
                    return failure;
                }
            }
            else
            {
                return $"Flag provided but not defined: --{name}";
            }
            visited.Add(name);
        }
        if (index < arguments.Count)
        {
            return "Unexpected positional arguments";
        }
        foreach (var name in visited)
        {
            if (!AllowedFlags[command].Contains(name))
            {
                return $"--{name} is not valid for {Commands.First(pair => pair.Value == command).Key}";
            }
        }
        options = options with { RootSet = visited.Contains("install-dir"), DesktopSet = visited.Contains("desktop-shortcut") };
        return null;
    }

    private static ManagerOptions SetBoolean(ManagerOptions options, string name, bool value) => name switch
    {
        "silent" => options with { Silent = value },
        "desktop-shortcut" => options with { DesktopShortcut = value },
        "launch" => options with { Launch = value },
        "force" => options with { Force = value },
        "allow-downgrade" => options with { AllowDowngrade = value },
        "purge-data" => options with { PurgeData = value },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static string? SetValue(ref ManagerOptions options, string name, string value)
    {
        switch (name)
        {
            case "install-dir":
                options = options with { InstallRoot = value };
                return null;
            case "installation-id":
                options = options with { InstallationId = value };
                return null;
            case "pid" or "parent-pid":
                if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    return $"Invalid value \"{value}\" for --{name}";
                }
                if (number > uint.MaxValue)
                {
                    return "Process ID is out of range";
                }
                options = name == "pid" ? options with { RunningPid = (uint)number } : options with { ParentPid = (uint)number };
                return null;
            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        switch (value)
        {
            case "1" or "t" or "T" or "true" or "TRUE" or "True":
                result = true;
                return true;
            case "0" or "f" or "F" or "false" or "FALSE" or "False":
                result = false;
                return true;
            default:
                result = false;
                return false;
        }
    }
}
