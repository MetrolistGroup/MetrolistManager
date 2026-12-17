using System.Net;
using System.Security.Cryptography;
using System.Text;
using MetrolistManager.Core;

namespace MetrolistManager.Tests;

public sealed class GitHubReleaseClientTests
{
    private const string Api = "https://api.example.test";

    [Fact]
    public async Task FindAsset_and_download_verify_the_published_digest()
    {
        var content = Encoding.UTF8.GetBytes("verified payload");
        using var http = new HttpClient(new StubHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/repos/MetrolistGroup/Metrolist/releases/tags/v14.0.1" => Json(Release(Digest(content), content.Length, "https://downloads.example.test/app.zip")),
            "/app.zip" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        var client = new GitHubReleaseClient(http, "test", Api);
        var asset = await client.FindAssetAsync("MetrolistGroup", "Metrolist", "v14.0.1", "app.zip", false, TestContext.Current.CancellationToken);

        using var temp = new TempDirectory();
        var destination = temp.Combine("app.zip");
        await client.DownloadAsync(asset, destination, null, TestContext.Current.CancellationToken);
        Assert.Equal(content, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("null", 10, "https://example.test/app.zip")]
    [InlineData("\"md5:abc\"", 10, "https://example.test/app.zip")]
    [InlineData("\"sha256:0000000000000000000000000000000000000000000000000000000000000000\"", 10, "http://example.test/app.zip")]
    [InlineData("\"sha256:0000000000000000000000000000000000000000000000000000000000000000\"", 0, "https://example.test/app.zip")]
    public async Task FindAsset_rejects_unverifiable_assets(string digest, long size, string url)
    {
        var release = $$"""{"tag_name":"v14.0.1","draft":false,"prerelease":false,"assets":[{"name":"app.zip","state":"uploaded","size":{{size}},"digest":{{digest}},"browser_download_url":"{{url}}"}]}""";
        using var http = new HttpClient(new StubHandler(_ => Json(release)));
        var client = new GitHubReleaseClient(http, "test", Api);
        await Assert.ThrowsAsync<ManagerException>(() =>
            client.FindAssetAsync("owner", "repo", "v14.0.1", "app.zip", false, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("v14.0.1", true, false, false)]
    [InlineData("nightly", false, true, false)]
    [InlineData("nightly", true, true, true)]
    public async Task FindAsset_matches_the_release_channel(string tag, bool prerelease, bool nightly, bool found)
    {
        var release = Release(Digest([1]), 1, "https://example.test/app.zip")
            .Replace("\"v14.0.1\"", $"\"{tag}\"", StringComparison.Ordinal)
            .Replace("\"prerelease\":false", $"\"prerelease\":{(prerelease ? "true" : "false")}", StringComparison.Ordinal);
        using var http = new HttpClient(new StubHandler(_ => Json(release)));
        var client = new GitHubReleaseClient(http, "test", Api);
        var find = () => client.FindAssetAsync("MetrolistGroup", "Metrolist", tag, "app.zip", nightly, TestContext.Current.CancellationToken);
        if (found)
        {
            Assert.Equal("app.zip", (await find()).Name);
        }
        else
        {
            await Assert.ThrowsAsync<ManagerException>(find);
        }
    }

    [Fact]
    public async Task Download_rejects_a_digest_mismatch_and_leaves_no_file()
    {
        using var http = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("bad"u8.ToArray()) }));
        var client = new GitHubReleaseClient(http, "test", Api);
        using var temp = new TempDirectory();
        var destination = temp.Combine("app.zip");
        await Assert.ThrowsAsync<ManagerException>(() => client.DownloadAsync(
            new ReleaseAsset("app.zip", "https://example.test/app.zip", "sha256:" + new string('0', 64), 3), destination, null,
            TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    [Fact]
    public async Task Download_rejects_a_redirect_to_http()
    {
        using var http = new HttpClient(new StubHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("bad"u8.ToArray()),
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://insecure.example.test/app.zip"),
        }));
        var client = new GitHubReleaseClient(http, "test", Api);
        using var temp = new TempDirectory();
        var error = await Assert.ThrowsAsync<ManagerException>(() => client.DownloadAsync(
            new ReleaseAsset("app.zip", "https://example.test/app.zip", Digest("bad"u8.ToArray()), 3), temp.Combine("app.zip"), null,
            TestContext.Current.CancellationToken));
        Assert.Contains("insecure", error.Message, StringComparison.Ordinal);
    }

    private static string Digest(byte[] content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));

    private static string Release(string digest, long size, string url) =>
        $$"""{"tag_name":"v14.0.1","draft":false,"prerelease":false,"assets":[{"name":"other.zip","state":"uploaded","size":1,"digest":null,"browser_download_url":""},{"name":"app.zip","state":"uploaded","size":{{size}},"digest":"{{digest}}","browser_download_url":"{{url}}"}]}""";

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = respond(request);
            response.RequestMessage ??= request;
            return Task.FromResult(response);
        }
    }
}
