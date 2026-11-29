// SHA-1 here only mirrors the catalog's extra digest; SHA-256 is the required check.
#pragma warning disable CA5350

using System.Net;
using System.Security.Cryptography;
using DriverLift.Core.Drivers;
using DriverLift.Sources.Download;

namespace DriverLift.Sources.Tests.Download;

public sealed class PackageDownloaderTests : IDisposable
{
    private const string Host = "download.example.com";
    private static readonly byte[] _content = [.. Enumerable.Range(0, 200_000).Select(i => (byte)(i * 7))];
    private static readonly HashSet<string> _hosts = new([Host], StringComparer.OrdinalIgnoreCase);

    private readonly string _dir = Directory.CreateTempSubdirectory("driverlift-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PackageDownload Package(byte[]? sha256 = null, byte[]? sha1 = null, string url = $"https://{Host}/files/pkg.cab") =>
        new(new Uri(url), "pkg.cab", sha256 ?? SHA256.HashData(_content), sha1 ?? SHA1.HashData(_content));

    private static HttpResponseMessage Bytes(byte[] data) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    [Fact]
    public async Task Download_WritesTheFileWhenHashesMatch()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)));

        string path = await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);

        Assert.Equal(Path.Combine(_dir, "pkg.cab"), path);
        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_WrongSha256_DeletesTheFile()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)));
        var package = Package(sha256: SHA256.HashData([1, 2, 3]));

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(package, _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_WrongSha1_DeletesTheFile()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)));
        var package = Package(sha1: SHA1.HashData([1, 2, 3]));

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(package, _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Theory]
    [InlineData("http://download.example.com/files/pkg.cab")]
    [InlineData("https://other.example.com/files/pkg.cab")]
    [InlineData("https://download.example.com:8443/files/pkg.cab")]
    [InlineData("https://user@download.example.com/files/pkg.cab")]
    public async Task Download_NotAllowedUrl_SendsNothing(string url)
    {
        var handler = new FakeHandler(_ => Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(url: url), _dir, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Download_FollowsRedirectOnlyToAllowedHosts()
    {
        var allowed = new FakeHandler(uri => uri.AbsolutePath == "/files/pkg.cab"
            ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri($"https://{Host}/mirror/pkg.cab") } }
            : Bytes(_content));
        using (var downloader = new PackageDownloader(_hosts, allowed))
        {
            await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, allowed.Requests.Count);
        File.Delete(Path.Combine(_dir, "pkg.cab"));

        var elsewhere = new FakeHandler(uri => uri.Host == Host
            ? new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example.com/pkg.cab") } }
            : Bytes(_content));
        using (var downloader = new PackageDownloader(_hosts, elsewhere))
        {
            await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        }

        Assert.Single(elsewhere.Requests);
    }

    [Fact]
    public async Task Download_LargerThanTheLimit_Fails()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)), maxBytes: 1000);

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_HttpError_FailsWithoutAFile()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_NetworkErrorOnce_IsRetried()
    {
        int calls = 0;
        var handler = new FakeHandler(_ => Interlocked.Increment(ref calls) == 1 ? throw new HttpRequestException("reset") : Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);

        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a\\b.cab")]
    [InlineData("")]
    public async Task Download_BadFileName_IsRefused(string fileName)
    {
        var handler = new FakeHandler(_ => Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        await Assert.ThrowsAsync<PackageDownloadException>(() =>
            downloader.DownloadAsync(Package() with { FileName = fileName }, _dir, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }
}
