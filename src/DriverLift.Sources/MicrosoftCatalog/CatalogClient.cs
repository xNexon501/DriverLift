using System.Net;
using DriverLift.Core;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>
/// HTTP access to the Microsoft Update Catalog: HTTPS only, one allowlisted host, no redirects,
/// bounded response size, timeouts, and a polite request rate (the catalog rate-limits bursts).
/// </summary>
internal sealed class CatalogClient : IDisposable
{
    public const string Host = "www.catalog.update.microsoft.com";
    /// <summary>
    /// Strictly one request in flight. WHY: at 2 concurrent requests 500 ms apart more than half of the
    /// searches on the dev PC came back "busy" even after 5 tries, while single sequential requests at the
    /// same pacing succeeded 39 of 40 times (2026-11-29). The limit sits below 2 concurrent requests.
    /// </summary>
    public const int MaxConcurrentRequests = 1;

    /// <summary>Search and details pages are 40-150 KB; anything much larger is not a catalog page.</summary>
    public const int MaxResponseBytes = 4 * 1024 * 1024;

    public static readonly Uri BaseUri = new($"https://{Host}/");

    /// <summary>
    /// Minimum gap between request starts. WHY: about 400 requests in 10 seconds got this PC rate-limited
    /// (2026-11-29), with the catalog answering "busy" pages for every query for minutes.
    /// </summary>
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Waits before retrying the same request after a "busy" page. WHY per request and short: the empty
    /// page also comes back at random for single requests while the next one works (seen 2026-11-29, also
    /// with curl on fresh connections). A global pause stalled the whole check for minutes.
    /// </summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultBusyBackoff =
        [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly ResponseCache? _cache;
    private readonly SemaphoreSlim _gate = new(MaxConcurrentRequests);
    private readonly TimeSpan _minInterval;
    private readonly IReadOnlyList<TimeSpan> _busyBackoff;
    private readonly Action<string>? _log;
    private readonly Lock _paceLock = new();
    private DateTime _nextStartUtc = DateTime.MinValue;

    public CatalogClient(
        HttpMessageHandler? handler = null,
        ResponseCache? cache = null,
        TimeSpan? minInterval = null,
        IReadOnlyList<TimeSpan>? busyBackoff = null,
        Action<string>? log = null)
    {
        // WHY no redirects: a redirect could leave the allowlisted host; the catalog doesn't redirect
        // normal pages, so any 3xx is treated as an error.
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = _timeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };

        // A plain product token: no machine, user or contact details (no telemetry, PLAN.md section 2).
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"{ProductInfo.Name}/{ProductInfo.Version}");
        _cache = cache;
        _minInterval = minInterval ?? DefaultMinInterval;
        _busyBackoff = busyBackoff ?? DefaultBusyBackoff;
        _log = log;
    }

    /// <summary>
    /// Fetches <paramref name="relativeUrl"/> (or takes it from the cache) and parses it. The response is
    /// cached only after <paramref name="parse"/> succeeded, so a broken or "busy" page is never served again.
    /// </summary>
    public async Task<T> GetAsync<T>(string relativeUrl, Func<string, T> parse, CancellationToken cancellationToken)
    {
        var uri = new Uri(BaseUri, relativeUrl);
        if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
        {
            throw new SourceException($"Refusing a non-allowlisted URL: {uri}");
        }

        string key = uri.AbsoluteUri;
        if (_cache is not null && _cache.TryGet(key, out string cached))
        {
            try
            {
                return parse(cached);
            }
            catch (SourceException)
            {
                // A stale or damaged entry: fetch a fresh copy below.
            }
        }

        for (int attempt = 0; ; attempt++)
        {
            string html = await FetchAsync(uri, cancellationToken).ConfigureAwait(false);
            if (CatalogParser.IsBusyPage(html) && attempt < _busyBackoff.Count)
            {
                var pause = _busyBackoff[attempt];
                _log?.Invoke($"busy page, retrying in {pause.TotalSeconds:0} s: {uri}");
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
                continue;
            }

            T result = parse(html);
            _cache?.Set(key, html);
            return result;
        }
    }

    private async Task<string> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // One retry: the catalog sometimes stalls on a single request (seen during research).
            for (int attempt = 1; ; attempt++)
            {
                await PaceAsync(cancellationToken).ConfigureAwait(false);
                _log?.Invoke($"GET {uri}");
                try
                {
                    using var response = await _http.GetAsync(uri, cancellationToken).ConfigureAwait(false);
                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        throw new SourceException($"Microsoft Update Catalog answered {(int)response.StatusCode} for {uri}");
                    }

                    return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < 2 && IsTransient(ex, cancellationToken))
                {
                    // retry
                }
                catch (Exception ex) when (IsTransient(ex, cancellationToken))
                {
                    throw new SourceException($"Microsoft Update Catalog request failed: {uri} ({ex.Message})", ex);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Spaces request starts at least <see cref="_minInterval"/> apart, across all callers.</summary>
    private async Task PaceAsync(CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_paceLock)
        {
            var now = DateTime.UtcNow;
            var start = now > _nextStartUtc ? now : _nextStartUtc;
            _nextStartUtc = start + _minInterval;
            wait = start - now;
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
