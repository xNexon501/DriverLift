using System.Net;
using DriverLift.Core;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>
/// HTTP access to the Microsoft Update Catalog: HTTPS only, one allowlisted host, no redirects,
/// bounded response size, timeouts, at most <see cref="MaxConcurrentRequests"/> requests at a time.
/// </summary>
internal sealed class CatalogClient : IDisposable
{
    public const string Host = "www.catalog.update.microsoft.com";
    public const int MaxConcurrentRequests = 4;

    /// <summary>Search and details pages are 40-150 KB; anything much larger is not a catalog page.</summary>
    public const int MaxResponseBytes = 4 * 1024 * 1024;

    public static readonly Uri BaseUri = new($"https://{Host}/");

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    private readonly ResponseCache? _cache;
    private readonly SemaphoreSlim _gate = new(MaxConcurrentRequests);

    public CatalogClient(HttpMessageHandler? handler = null, ResponseCache? cache = null)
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
    }

    /// <summary>
    /// Fetches <paramref name="relativeUrl"/> (or takes it from the cache) and parses it. The response is
    /// cached only after <paramref name="parse"/> succeeded, so a broken page is never served again.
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

        string html = await FetchAsync(uri, cancellationToken).ConfigureAwait(false);
        T result = parse(html);
        _cache?.Set(key, html);
        return result;
    }

    private async Task<string> FetchAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // One retry: the catalog sometimes stalls on a single request (seen during research).
            for (int attempt = 1; ; attempt++)
            {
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

    private static bool IsTransient(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested);

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
