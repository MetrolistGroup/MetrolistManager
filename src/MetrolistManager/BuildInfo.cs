using System.Reflection;
using MetrolistManager.Core;

namespace MetrolistManager;

/// <summary>The Metrolist Desktop release this manager installs, set at build time with -p:MetrolistVersion.</summary>
internal static class BuildInfo
{
    public static string Version { get; } =
        typeof(BuildInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "MetrolistVersion")?.Value ?? ReleaseTarget.DevelopmentVersion;
}
