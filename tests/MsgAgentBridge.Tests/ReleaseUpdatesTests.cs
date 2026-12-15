using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using Xunit;

namespace MsgAgentBridge.Tests;

/// <summary>仅模拟 GitHub HTTP 响应，使用真正的 Velopack 版本比较、下载和校验逻辑。</summary>
public sealed class ReleaseUpdatesTests : IDisposable
{
    private readonly DirectoryInfo cache = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("1.6.2", false, "win-x64", null)]
    [InlineData("1.6.3", false, "win-x64", null)]
    [InlineData("1.6.4", true, "win-x64", null)]
    [InlineData("1.6.4", false, "osx-arm64", null)]
    [InlineData("1.6.10", false, "win-x64", "1.6.10")]
    public async Task DownloadsOnlyNewStableReleaseForInstalledChannel(
        string version, bool preview, string channel, string? expected)
    {
        var http = new GithubFixture(version, preview, channel);
        Assert.Equal(expected, await Service(http).DownloadAsync(default));
        Assert.Equal(expected == null ? 0 : 1, http.Downloads);
        Assert.Equal(http.Downloads, cache.GetFiles("*.nupkg").Length);
    }

    [Fact]
    public async Task RejectsCorruptPackage()
    {
        var http = new GithubFixture("1.6.4", false, "win-x64", corrupt: true);
        await Assert.ThrowsAsync<Velopack.Exceptions.ChecksumFailedException>(() => Service(http).DownloadAsync(default));
        Assert.Equal(1, http.Downloads);
        Assert.Empty(cache.GetFiles("*.nupkg"));
    }

    [Fact]
    public async Task PrivateRepositoryUsesAuthenticatedAssetApi()
    {
        var http = new GithubFixture("1.6.4", false, "win-x64", authenticated: true);
        Assert.Equal("1.6.4", await Service(http, "test-only").DownloadAsync(default));
        Assert.Equal(1, http.Downloads);
    }

    private ReleaseUpdates Service(GithubFixture http, string? token = null)
    {
        var path = cache.FullName;
        var locator = new TestVelopackLocator("MsgAgentBridge", "1.6.3", path,
            path, path, Path.Combine(path, "Update.exe"), "win-x64");
        return new(new UpdateManager(ReleaseUpdates.Source(token, http), locator: locator));
    }

    public void Dispose() => cache.Delete(true);

    private sealed class GithubFixture(string version, bool preview, string channel,
        bool corrupt = false, bool authenticated = false)
        : IFileDownloader
    {
        private const string BaseUrl = "https://github.com/AtomUICommunity/MsgAgentBridge/releases/download/";
        private const string Api = "https://api.github.com/repos/AtomUICommunity/MsgAgentBridge/releases";
        private readonly string feed = $"releases.{channel}.json";
        private readonly string package = $"MsgAgentBridge-{version}-{channel}-full.nupkg";
        private readonly byte[] bytes = "mock package"u8.ToArray();
        internal int Downloads { get; private set; }

        public Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout)
        {
            if (authenticated) Assert.Contains("Bearer test-only", headers!.Values);
            if (url.Split('?')[0] == Api)
                return Task.FromResult(JsonSerializer.Serialize(new[] { new {
                    name = version, prerelease = preview, published_at = "2026-12-01T00:00:00Z",
                    assets = new[] { feed, package }.Select((name, index) => new {
                        name, url = $"{Api}/assets/{index}", browser_download_url = BaseUrl + name
                    })
                }}));
            Assert.Equal(authenticated ? Api + "/assets/0" : BaseUrl + feed, url);
            return Task.FromResult(JsonSerializer.Serialize(new { Assets = new[] { new {
                PackageId = "MsgAgentBridge", Version = version, Type = "Full", FileName = package,
                Size = bytes.Length, SHA256 = Convert.ToHexString(SHA256.HashData(bytes))
            }}}));
        }

        public async Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) =>
            Encoding.UTF8.GetBytes(await DownloadString(url, headers, timeout));

        public Task DownloadFile(string url, string targetFile, Action<int> progress,
            IDictionary<string, string>? headers, double timeout, CancellationToken cancelToken)
        {
            if (authenticated) Assert.Contains("Bearer test-only", headers!.Values);
            Assert.Equal(authenticated ? Api + "/assets/1" : BaseUrl + package, url);
            Downloads++;
            return File.WriteAllBytesAsync(targetFile, corrupt ? new byte[bytes.Length] : bytes, cancelToken);
        }
    }
}
