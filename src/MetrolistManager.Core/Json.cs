using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MetrolistManager.Core;

/// <summary>install-manifest.json at the root of the portable ZIP.</summary>
public sealed class InstallManifest
{
    public int Schema { get; init; }
    public string? AppId { get; init; }
    public string? Version { get; init; }
    public string? Platform { get; init; }
    public string? Architecture { get; init; }
    public string? Launcher { get; init; }
}

/// <summary>manager\install.json. Metrolist Desktop's updater reads schema, appId and version.</summary>
public sealed class InstallMarker
{
    public int Schema { get; init; }
    public string? AppId { get; init; }
    public string? InstallationId { get; init; }
    public string? Version { get; set; }
    public bool DesktopShortcut { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    WriteIndented = true)]
[JsonSerializable(typeof(InstallManifest))]
[JsonSerializable(typeof(InstallMarker))]
internal sealed partial class StrictJsonContext : JsonSerializerContext;

internal sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; init; }

    [JsonPropertyName("draft")]
    public bool Draft { get; init; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; init; }

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAsset>? Assets { get; init; }
}

internal sealed class GitHubReleaseAsset
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("state")]
    public string? State { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("digest")]
    public string? Digest { get; init; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; init; }
}

[JsonSerializable(typeof(GitHubRelease))]
internal sealed partial class GitHubJsonContext : JsonSerializerContext;

internal static class StrictJson
{
    /// <summary>Reads a small JSON document, rejecting oversized input, unknown fields and trailing data.</summary>
    public static T Read<T>(Stream stream, int maxBytes, JsonTypeInfo<T> type, string description) =>
        Decode(ReadLimited(stream, maxBytes, description), type, description);

    /// <inheritdoc cref="Read{T}"/>
    public static async Task<T> ReadAsync<T>(Stream stream, int maxBytes, JsonTypeInfo<T> type, string description,
        CancellationToken cancellationToken) =>
        Decode(await ReadLimitedAsync(stream, maxBytes, description, cancellationToken).ConfigureAwait(false), type, description);

    private static byte[] ReadLimited(Stream stream, int maxBytes, string description)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            AppendLimited(buffer, chunk, read, maxBytes, description);
        }
        return buffer.ToArray();
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int maxBytes, string description, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            AppendLimited(buffer, chunk, read, maxBytes, description);
        }
        return buffer.ToArray();
    }

    private static void AppendLimited(MemoryStream buffer, byte[] chunk, int count, int maxBytes, string description)
    {
        buffer.Write(chunk, 0, count);
        if (buffer.Length > maxBytes)
        {
            throw new ManagerException($"The {description} is too large");
        }
    }

    private static T Decode<T>(byte[] data, JsonTypeInfo<T> type, string description)
    {
        try
        {
            return JsonSerializer.Deserialize(data, type) ?? throw new ManagerException($"Decode {description}: document is null");
        }
        catch (JsonException error)
        {
            throw ManagerException.Wrap($"Decode {description}", error);
        }
    }
}
