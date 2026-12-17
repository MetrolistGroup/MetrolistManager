using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MetrolistManager.Core;

public sealed record ReleaseAsset(string Name, string Url, string Digest, long Size);

public interface IAssetDownloader
{
    Task DownloadAsync(ReleaseAsset asset, string destination, Action<long, long>? progress, CancellationToken cancellationToken);
}

/// <summary>Finds a stable release asset through the GitHub API and downloads it with size and SHA-256 checks.</summary>
public sealed class GitHubReleaseClient(HttpClient http, string userAgent, string apiBaseUrl = GitHubReleaseClient.DefaultApiBaseUrl)
    : IAssetDownloader
{
    public const string DefaultApiBaseUrl = "https://api.github.com";
    private const long MaxAssetSize = 8L << 30;
    private const int MaxReleaseResponse = 4 << 20;

    // HttpClient.Timeout stops at the headers under ResponseHeadersRead, so each call also bounds its body reads.
    private static readonly TimeSpan RequestDeadline = TimeSpan.FromMinutes(30);

    public static HttpClient CreateHttpClient() => new() { Timeout = RequestDeadline };

    /// <summary>Finds an uploaded asset on a published release. Only a nightly may be a prerelease.</summary>
    public async Task<ReleaseAsset> FindAssetAsync(string owner, string repository, string tag, string assetName, bool nightly,
        CancellationToken cancellationToken)
    {
        var url = $"{apiBaseUrl.TrimEnd('/')}/repos/{owner}/{repository}/releases/tags/{tag}";
        RequireHttpsUrl(url, "Invalid GitHub API URL");
        using var request = CreateRequest(url);
        using var deadline = StartDeadline(cancellationToken);
        GitHubRelease release;
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            RequireHttpsResponse(response, "Query GitHub release");
            await RequireSuccessAsync(response, "Query GitHub release", deadline.Token).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            release = await StrictJson.ReadAsync(body, MaxReleaseResponse, GitHubJsonContext.Default.GitHubRelease, "GitHub release",
                deadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            throw ManagerException.Wrap("Query GitHub release", error);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ManagerException("Query GitHub release: the request timed out", error);
        }
        if (release.TagName != tag || release.Draft || release.Prerelease != nightly)
        {
            throw new ManagerException(nightly
                ? $"Release \"{tag}\" is not a published nightly prerelease"
                : $"Release \"{tag}\" is not a published stable release");
        }
        foreach (var candidate in release.Assets ?? [])
        {
            if (candidate.Name != assetName)
            {
                continue;
            }
            if (candidate.State != "uploaded")
            {
                throw new ManagerException($"Release asset \"{assetName}\" is not ready");
            }
            if (candidate.Size <= 0 || candidate.Size > MaxAssetSize)
            {
                throw new ManagerException($"Release asset \"{assetName}\" has invalid size {candidate.Size}");
            }
            try
            {
                ParseDigest(candidate.Digest);
            }
            catch (ManagerException error)
            {
                throw ManagerException.Wrap($"Release asset \"{assetName}\"", error);
            }
            if (string.IsNullOrEmpty(candidate.BrowserDownloadUrl))
            {
                throw new ManagerException($"Release asset \"{assetName}\" has no download URL");
            }
            RequireHttpsUrl(candidate.BrowserDownloadUrl, $"Release asset \"{assetName}\"");
            return new ReleaseAsset(candidate.Name, candidate.BrowserDownloadUrl, candidate.Digest!, candidate.Size);
        }
        throw new ManagerException($"Release \"{tag}\" does not contain \"{assetName}\"");
    }

    public async Task DownloadAsync(ReleaseAsset asset, string destination, Action<long, long>? progress, CancellationToken cancellationToken)
    {
        var expectedDigest = ParseDigest(asset.Digest);
        if (asset.Size <= 0 || asset.Size > MaxAssetSize)
        {
            throw new ManagerException($"Invalid expected asset size {asset.Size}");
        }
        RequireHttpsUrl(asset.Url, "Download");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var partial = destination + ".part";
        File.Delete(partial);

        using var request = CreateRequest(asset.Url);
        using var deadline = StartDeadline(cancellationToken);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            RequireHttpsResponse(response, $"Download {asset.Name}");
            await RequireSuccessAsync(response, $"Download {asset.Name}", deadline.Token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } length && length != asset.Size)
            {
                throw new ManagerException($"The download size header is {length} bytes, expected {asset.Size}");
            }
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            await DownloadToPartialAsync(body, partial, asset, expectedDigest, progress, deadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException error)
        {
            File.Delete(partial);
            throw ManagerException.Wrap($"Download {asset.Name}", error);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            File.Delete(partial);
            throw new ManagerException($"Download {asset.Name}: the request timed out", error);
        }
        catch
        {
            File.Delete(partial);
            throw;
        }
        try
        {
            File.Move(partial, destination, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            File.Delete(partial);
            throw ManagerException.Wrap("Finish download", error);
        }
    }

    private static async Task DownloadToPartialAsync(Stream body, string partial, ReleaseAsset asset, string expectedDigest,
        Action<long, long>? progress, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;
        var lastReport = 0L;
        await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                written += read;
                if (written > asset.Size)
                {
                    break;
                }
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                var now = Environment.TickCount64;
                if (progress is not null && (lastReport == 0 || written == asset.Size || now - lastReport >= 100))
                {
                    progress(written, asset.Size);
                    lastReport = now;
                }
            }
            output.Flush(flushToDisk: true);
        }
        if (written != asset.Size)
        {
            throw new ManagerException($"Downloaded {written} bytes, expected {asset.Size}");
        }
        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != expectedDigest)
        {
            throw new ManagerException($"SHA-256 mismatch for {asset.Name}");
        }
    }

    private static CancellationTokenSource StartDeadline(CancellationToken cancellationToken)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestDeadline);
        return deadline;
    }

    private HttpRequestMessage CreateRequest(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2026-03-10");
        if (!string.IsNullOrEmpty(userAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }
        return request;
    }

    internal static string ParseDigest(string? value)
    {
        const string prefix = "sha256:";
        if (value is null || !value.StartsWith(prefix, StringComparison.Ordinal) || value.Length != prefix.Length + 64)
        {
            throw new ManagerException("Missing or invalid GitHub SHA-256 digest");
        }
        var digest = value[prefix.Length..];
        if (!digest.All(Uri.IsHexDigit))
        {
            throw new ManagerException("Invalid GitHub SHA-256 digest");
        }
        return digest.ToLowerInvariant();
    }

    private static void RequireHttpsUrl(string value, string context)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ManagerException($"{context}: invalid HTTPS URL \"{value}\"");
        }
    }

    private static void RequireHttpsResponse(HttpResponseMessage response, string context)
    {
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            throw new ManagerException($"{context}: the server redirected to an insecure URL");
        }
    }

    private static async Task RequireSuccessAsync(HttpResponseMessage response, string context, CancellationToken cancellationToken)
    {
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return;
        }
        var message = "";
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[4 << 10];
            var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            message = Encoding.UTF8.GetString(buffer, 0, read).Trim();
        }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
        }
        var status = $"{(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        throw new ManagerException(message.Length == 0
            ? $"{context}: GitHub returned {status}"
            : $"{context}: GitHub returned {status}: {message}");
    }
}
