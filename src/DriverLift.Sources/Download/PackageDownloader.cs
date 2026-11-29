using System.Net;
using System.Security.Cryptography;
using DriverLift.Core;
using DriverLift.Core.Drivers;

namespace DriverLift.Sources.Download;

/// <param name="TotalBytes">From the response's Content-Length, when the server sent one.</param>
public readonly record struct DownloadProgress(long Bytes, long? TotalBytes);

/// <summary>
/// Downloads driver packages: HTTPS only, allowlisted hosts only (also for redirects), a size limit, an idle and a
/// total timeout, and the file must hash to what the source said (SHA-256 always, SHA-1 when given). A file that
/// fails any check is deleted. It does not judge the content: signatures are checked after the download.
/// </summary>
public sealed class PackageDownloader : IDisposable
{
    /// <summary>
    /// WHY 1 GiB: catalog driver CABs seen so far are well under 100 MB; vendor GPU driver packages are under 1 GB. Anything larger is not a driver package.
    /// </summary>
    public const long DefaultMaxBytes = 1L << 30;

    private const int MaxRedirects = 3;

    /// <summary>WHY 1 MiB: often enough for a smooth bar, rare enough not to flood the UI thread.</summary>
    private const long ProgressStep = 1L << 20;

    private static readonly TimeSpan _defaultIdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _defaultTotalTimeout = TimeSpan.FromMinutes(30);

    private readonly HttpClient _http;
    private readonly IReadOnlySet<string> _allowedHosts;
    private readonly long _maxBytes;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeSpan _totalTimeout;

    public PackageDownloader(
        IReadOnlySet<string> allowedHosts,
        HttpMessageHandler? handler = null,
        long maxBytes = DefaultMaxBytes,
        TimeSpan? idleTimeout = null,
        TimeSpan? totalTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(allowedHosts);
        _allowedHosts = allowedHosts;

        // WHY no automatic redirects: every hop has to pass the same HTTPS + allowlist check (done below).
        handler ??= new SocketsHttpHandler { AllowAutoRedirect = false };
        _http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"{ProductInfo.Name}/{ProductInfo.Version}");
        _maxBytes = maxBytes;
        _idleTimeout = idleTimeout ?? _defaultIdleTimeout;
        _totalTimeout = totalTimeout ?? _defaultTotalTimeout;
    }

    /// <summary>
    /// Downloads into <paramref name="directory"/> (which must already be a folder only admins can change) as
    /// <see cref="PackageDownload.FileName"/> and returns the full path. One retry on a network error.
    /// </summary>
    /// <param name="progress">Bytes written so far, about every MiB and once at the end; starts again at 0 on a retry.</param>
    /// <exception cref="PackageDownloadException">Refused URL, HTTP error, too large, timeout or wrong hash.</exception>
    public async Task<string> DownloadAsync(PackageDownload download, string directory, CancellationToken cancellationToken, IProgress<DownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(download);
        ArgumentException.ThrowIfNullOrEmpty(directory);
        if (download.Sha256 is not { Length: 32 } || download.Sha1 is { Length: not 20 })
        {
            throw new PackageDownloadException($"No usable hash for {download.Url}: refusing to download it.");
        }

        if (download.FileName.Length == 0
            || download.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || download.FileName.Trim('.').Length == 0)
        {
            throw new PackageDownloadException($"Refusing the file name '{download.FileName}'.");
        }

        CheckUrl(download.Url);
        string path = Path.Combine(directory, download.FileName);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(download, path, progress, cancellationToken).ConfigureAwait(false);
                return path;
            }
            catch (Exception ex) when (ex is not PackageDownloadException && IsTransient(ex, cancellationToken))
            {
                File.Delete(path);
                if (attempt >= 2)
                {
                    throw new PackageDownloadException($"Download failed: {download.Url} ({ex.Message})", ex);
                }
            }
            catch
            {
                File.Delete(path);
                throw;
            }
        }
    }

    private async Task DownloadOnceAsync(PackageDownload download, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(_totalTimeout);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        idle.CancelAfter(_idleTimeout);

        using var response = await GetFollowingAllowedRedirectsAsync(download.Url, idle.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > _maxBytes)
        {
            throw new PackageDownloadException($"{download.Url} is larger than {_maxBytes} bytes: not a driver package.");
        }

        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        long written = 0, reported = 0;
        long? length = response.Content.Headers.ContentLength;

        // CreateNew: never write into a file that is already there (the folder is fresh for every run).
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var body = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false))
        {
            byte[] buffer = new byte[81920];
            while (true)
            {
                idle.CancelAfter(_idleTimeout);
                int read = await body.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    progress?.Report(new DownloadProgress(written, length));
                    break;
                }

                written += read;
                if (written > _maxBytes)
                {
                    throw new PackageDownloadException($"{download.Url} is larger than {_maxBytes} bytes: not a driver package.");
                }

                sha256.AppendData(buffer, 0, read);
                sha1.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), idle.Token).ConfigureAwait(false);
                if (written - reported >= ProgressStep)
                {
                    reported = written;
                    progress?.Report(new DownloadProgress(written, length));
                }
            }
        }

        if (!CryptographicOperations.FixedTimeEquals(sha256.GetHashAndReset(), download.Sha256))
        {
            throw new PackageDownloadException($"SHA-256 of {download.Url} does not match what the source published.");
        }

        if (download.Sha1 is { } expectedSha1 && !CryptographicOperations.FixedTimeEquals(sha1.GetHashAndReset(), expectedSha1))
        {
            throw new PackageDownloadException($"SHA-1 of {download.Url} does not match what the source published.");
        }
    }

    private async Task<HttpResponseMessage> GetFollowingAllowedRedirectsAsync(Uri url, CancellationToken cancellationToken)
    {
        for (int hop = 0; ; hop++)
        {
            var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return response;
            }

            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location && hop < MaxRedirects)
                {
                    url = new Uri(url, location);
                    CheckUrl(url);
                    continue;
                }

                throw new PackageDownloadException($"Download answered HTTP {(int)response.StatusCode}: {url}");
            }
        }
    }

    private void CheckUrl(Uri url)
    {
        if (!url.IsAbsoluteUri
            || url.Scheme != Uri.UriSchemeHttps
            || !url.IsDefaultPort
            || url.UserInfo.Length > 0
            || !_allowedHosts.Contains(url.Host))
        {
            throw new PackageDownloadException($"Refusing to download from a URL that is not allowed: {url}");
        }
    }

    private static bool IsTransient(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or HttpIOException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);

    public void Dispose() => _http.Dispose();
}

/// <summary>A package could not be downloaded or did not match its published hash. Nothing of it is kept.</summary>
public sealed class PackageDownloadException : Exception
{
    public PackageDownloadException()
    {
    }

    public PackageDownloadException(string message)
        : base(message)
    {
    }

    public PackageDownloadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
