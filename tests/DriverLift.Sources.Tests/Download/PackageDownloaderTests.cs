// SHA-1 here only mirrors the catalog's extra digest; SHA-256 is the required check.
#pragma warning disable CA5350

using System.Net;
using System.Net.Http.Headers;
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

    [Fact]
    public async Task Download_WithoutAnyHash_IsRefusedUnlessSignerOnly()
    {
        var handler = new FakeHandler(_ => Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);
        var noHash = Package() with { Sha256 = null, Sha1 = null };

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(noHash, _dir, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);

        string path = await downloader.DownloadAsync(noHash with { SignerOnly = true }, _dir, TestContext.Current.CancellationToken);
        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_Sha512_IsChecked()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)));
        var sha512Only = Package() with { Sha256 = null, Sha1 = null, Sha512 = SHA512.HashData(_content) };

        await downloader.DownloadAsync(sha512Only, _dir, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(_dir, "pkg.cab"));

        await Assert.ThrowsAsync<PackageDownloadException>(() =>
            downloader.DownloadAsync(sha512Only with { Sha512 = SHA512.HashData([1, 2, 3]) }, _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_Md5_IsChecked()
    {
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)));
#pragma warning disable CA5351 // The test checks that a wrong MD5 is refused; MD5 is what Acer's catalog gives.
        var md5Only = Package() with { Sha256 = null, Sha1 = null, Md5 = MD5.HashData(_content) };

        await downloader.DownloadAsync(md5Only, _dir, TestContext.Current.CancellationToken);
        File.Delete(Path.Combine(_dir, "pkg.cab"));

        await Assert.ThrowsAsync<PackageDownloadException>(() =>
            downloader.DownloadAsync(md5Only with { Md5 = MD5.HashData([1, 2, 3]) }, _dir, TestContext.Current.CancellationToken));
#pragma warning restore CA5351
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
        await Assert.ThrowsAsync<PackageDownloadException>(() =>
            downloader.DownloadAsync(md5Only with { Md5 = new byte[15] }, _dir, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_SendsTheRefererOnEveryHop()
    {
        var handler = new RequestHandler(r => r.RequestUri!.AbsolutePath == "/files/pkg.cab"
            ? new HttpResponseMessage(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri($"https://{Host}/mirror/pkg.cab") } }
            : Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        await downloader.DownloadAsync(Package() with { Referer = new Uri("https://www.example.com/") }, _dir, TestContext.Current.CancellationToken);

        Assert.Equal(["https://www.example.com/", "https://www.example.com/"], handler.Seen.Select(s => s.Referer));
    }

    [Fact]
    public async Task Download_DroppedHalfway_ResumesWithARangeAndTheValidator()
    {
        var handler = new RequestHandler(r => r.Headers.Range is null
            ? Broken(_content, breakAfter: 120_000, etag: "\"v1\"")
            : Partial(_content, r.Headers.Range.Ranges.Single().From!.Value));
        using var downloader = new PackageDownloader(_hosts, handler);

        string path = await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);

        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.Seen.Count);
        Assert.Equal(("bytes=120000-", "\"v1\""), (handler.Seen[1].Range, handler.Seen[1].IfRange));
    }

    [Fact]
    public async Task Download_ServerSendsTheWholeFileOnResume_StartsOver()
    {
        // A changed file (If-Range no longer matches) comes back whole with 200; the partial bytes must not stay in front.
        var handler = new RequestHandler(r => r.Headers.Range is null ? Broken(_content, breakAfter: 120_000, etag: "\"v1\"") : Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        string path = await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);

        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Download_WithoutAValidator_RetriesWithoutARange()
    {
        int calls = 0;
        var handler = new RequestHandler(_ => Interlocked.Increment(ref calls) == 1 ? Broken(_content, breakAfter: 120_000, etag: null) : Bytes(_content));
        using var downloader = new PackageDownloader(_hosts, handler);

        string path = await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);

        Assert.Equal(_content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.Seen.Count);
        Assert.All(handler.Seen, s => Assert.Null(s.Range));
    }

    [Fact]
    public async Task Download_ResumeAnsweredWithAnotherRange_FailsWithoutAFile()
    {
        var handler = new RequestHandler(r => r.Headers.Range is null ? Broken(_content, breakAfter: 120_000, etag: "\"v1\"") : Partial(_content, 0));
        using var downloader = new PackageDownloader(_hosts, handler);

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_TwoErrorsWithoutProgress_Fail()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("reset"));
        using var downloader = new PackageDownloader(_hosts, handler);

        await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Download_NotEnoughFreeSpace_FailsBeforeWriting()
    {
        long free = _content.Length + 999;
        using var downloader = new PackageDownloader(_hosts, new FakeHandler(_ => Bytes(_content)), reserveBytes: 1000, freeSpace: _ => free);

        var ex = await Assert.ThrowsAsync<PackageDownloadException>(() => downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken));
        Assert.Contains("free disk space", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));

        free++;
        await downloader.DownloadAsync(Package(), _dir, TestContext.Current.CancellationToken);
    }

    /// <summary>200 with the full length announced, but the connection drops after <paramref name="breakAfter"/> bytes.</summary>
    private static HttpResponseMessage Broken(byte[] data, int breakAfter, string? etag)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new DroppingStream(data, breakAfter)) };
        response.Content.Headers.ContentLength = data.Length;
        if (etag is not null)
        {
            response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        }

        return response;
    }

    private static HttpResponseMessage Partial(byte[] data, long from)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(data[(int)from..]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, data.Length - 1, data.Length);
        return response;
    }

    /// <summary>Like <see cref="FakeHandler"/>, but answers from the whole request and records the headers that matter here.</summary>
    private sealed class RequestHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string? Range, string? IfRange, string? Referer)> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Seen.Add((request.Headers.Range?.ToString(), request.Headers.IfRange?.ToString(), request.Headers.Referrer?.ToString()));
            return Task.FromResult(respond(request));
        }
    }

    private sealed class DroppingStream(byte[] data, int breakAfter) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= breakAfter)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded, "connection dropped");
            }

            int n = Math.Min(count, Math.Min(breakAfter, data.Length) - _position);
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
