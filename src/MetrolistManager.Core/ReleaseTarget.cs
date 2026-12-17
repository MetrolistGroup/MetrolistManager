using System.Runtime.InteropServices;

namespace MetrolistManager.Core;

public enum TargetArchitecture
{
    X64,
    Arm64,
}

public static class TargetArchitectures
{
    /// <summary>The architecture this manager was built for. Self-contained builds always run as their build RID.</summary>
    public static TargetArchitecture Current => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => TargetArchitecture.X64,
        Architecture.Arm64 => TargetArchitecture.Arm64,
        var other => throw new PlatformNotSupportedException($"Metrolist Manager does not support {other}"),
    };

    /// <summary>The value Metrolist writes to install-manifest.json.</summary>
    public static string ManifestName(this TargetArchitecture architecture) => architecture switch
    {
        TargetArchitecture.X64 => "x86_64",
        TargetArchitecture.Arm64 => "aarch64",
        _ => throw new ArgumentOutOfRangeException(nameof(architecture)),
    };

    public static TargetArchitecture Parse(string value) => value.ToLowerInvariant() switch
    {
        "x64" or "x86_64" or "amd64" => TargetArchitecture.X64,
        "arm64" or "aarch64" => TargetArchitecture.Arm64,
        _ => throw new ManagerException($"Unsupported architecture \"{value}\""),
    };
}

/// <summary>
/// The Metrolist release a manager build installs. The release workflow binds the version at build time. A version with
/// build metadata, such as 14.1.0+abc1234, is a nightly, which the "nightly" prerelease publishes under a fixed tag.
/// </summary>
public sealed record ReleaseTarget(string Version, TargetArchitecture Architecture)
{
    public const string DevelopmentVersion = "0.0.0-dev";
    public const string RepositoryOwner = "MetrolistGroup";
    public const string RepositoryName = "Metrolist";
    public const string NightlyTag = "nightly";

    public bool IsNightly => Version.Contains('+', StringComparison.Ordinal);

    public string ReleaseTag => IsNightly ? NightlyTag : "v" + Version;

    /// <summary>The portable ZIP for this architecture. Scoop and older managers depend on these names.</summary>
    public string DesktopAssetName => Architecture switch
    {
        TargetArchitecture.X64 => "Metrolist-Desktop-windows.zip",
        TargetArchitecture.Arm64 => $"metrolist-desktop-windows-arm64-{Version}.zip",
        _ => throw new InvalidOperationException(),
    };

    public void Validate()
    {
        if (Version == DevelopmentVersion)
        {
            throw new ManagerException("This development build is not bound to a Metrolist release");
        }
        try
        {
            AppVersion.Validate(Version);
        }
        catch (ManagerException error)
        {
            throw new ManagerException($"Invalid target version \"{Version}\"", error);
        }
        if (!AppVersion.IsStable(Version))
        {
            throw new ManagerException("GitHub releases require a stable target version");
        }
        if (IsNightly && Architecture != TargetArchitecture.X64)
        {
            throw new ManagerException("Nightlies publish only a Windows x64 package");
        }
    }
}
