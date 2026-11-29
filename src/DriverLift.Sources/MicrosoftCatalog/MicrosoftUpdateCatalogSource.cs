using System.Collections.Concurrent;
using System.Globalization;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>
/// Microsoft Update Catalog (PLAN.md section 5, source #1). Searches by hardware ID, sorted newest first,
/// then reads the details page of the most promising updates for their supported hardware IDs and
/// architecture. Read-only: nothing is downloaded besides HTML pages.
/// </summary>
public sealed class MicrosoftUpdateCatalogSource : IDriverSource, IDisposable
{
    public const string SourceName = "Microsoft Update Catalog";

    /// <summary>Hardware IDs searched per device. The most specific ones are searched first.</summary>
    internal const int MaxQueriesPerDevice = 4;

    /// <summary>Details pages read per device. Each costs one request.</summary>
    internal const int MaxDetailsPerDevice = 6;

    private readonly CatalogClient _client;

    // Within one run, each unique query and update is fetched once even when many devices share it.
    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<CatalogSearchRow>>> _searches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, Task<CatalogUpdateDetails>> _details = new();

    /// <param name="log">Receives one line per request and per "busy" pause (for --verbose).</param>
    public MicrosoftUpdateCatalogSource(ResponseCache? cache = null, Action<string>? log = null)
        : this(new CatalogClient(cache: cache, log: log))
    {
    }

    internal MicrosoftUpdateCatalogSource(CatalogClient client)
    {
        _client = client;
    }

    public string Name => SourceName;

    public async Task<IReadOnlyList<DriverCandidate>> FindCandidatesAsync(Device device, TargetPlatform platform, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(platform);

        var rows = new Dictionary<Guid, (CatalogSearchRow Row, int? MinBuild)>();
        foreach (string query in QueryIds(device))
        {
            foreach (var row in await SearchAsync(query, cancellationToken).ConfigureAwait(false))
            {
                rows.TryAdd(row.UpdateId, (row, CatalogProducts.MinBuild(row.Products)));
            }
        }

        var selected = SelectForDetails(rows.Values, device, platform);
        var details = await Task.WhenAll(selected.Select(r => DetailsAsync(r.Row.UpdateId, cancellationToken))).ConfigureAwait(false);

        var candidates = new List<DriverCandidate>(details.Length);
        for (int i = 0; i < details.Length; i++)
        {
            if (ToCandidate(details[i], selected[i].Row, selected[i].MinBuild) is { } candidate)
            {
                candidates.Add(candidate);
            }
        }

        return candidates;
    }

    /// <summary>
    /// The catalog indexes the IDs as written in INF files, so the device's most specific ID (with REV)
    /// usually finds nothing and the next one does. IDs less specific than the one the installed driver
    /// matched are skipped: anything found only through them would be rejected as a less specific match.
    /// WHY no IDs with braces (<c>BTHENUM\{guid}...</c>, <c>VMBUS\{guid}</c>): the catalog search answers them
    /// with the same empty page it uses when rate-limiting, every time (checked 2026-11-29), so they can
    /// never find anything and would only trigger busy back-off.
    /// </summary>
    internal static IReadOnlyList<string> QueryIds(Device device)
    {
        var ids = DriverRanker.UsableIds(device);
        int limit = DriverRanker.InstalledMatchIndex(device) is { } installed ? installed + 1 : ids.Count;
        return ids
            .Take(limit)
            .Where(id => id.IndexOfAny(['{', '}']) < 0)
            .Take(MaxQueriesPerDevice)
            .ToList();
    }

    /// <summary>
    /// Picks which search rows are worth a details request. WHY pre-filter here when the ranker decides
    /// anyway: each row costs a request, and rows for another OS or with a version that isn't newer
    /// can't win. One not-newer row is still read so the ranker can tell "up to date" from "not found".
    /// </summary>
    internal static List<(CatalogSearchRow Row, int? MinBuild)> SelectForDetails(
        IEnumerable<(CatalogSearchRow Row, int? MinBuild)> rows, Device device, TargetPlatform platform)
    {
        var installed = DriverVersion.ParseOrNull(device.Driver?.Version);
        var fitting = rows
            .Where(r => r.MinBuild is { } b && b <= platform.Build)
            .Select(r => (r.Row, r.MinBuild, Version: DriverVersion.ParseOrNull(r.Row.Version)))
            .Where(r => r.Version is not null)
            .OrderByDescending(r => r.Version)
            .ThenByDescending(r => r.Row.LastUpdated)
            .ToList();

        var newer = fitting
            .Where(r => device.Driver is null || (installed is { } iv && r.Version > iv))
            .Take(MaxDetailsPerDevice)
            .Select(r => (r.Row, r.MinBuild))
            .ToList();

        return newer.Count > 0 ? newer : fitting.Take(1).Select(r => (r.Row, r.MinBuild)).ToList();
    }

    private Task<IReadOnlyList<CatalogSearchRow>> SearchAsync(string hardwareId, CancellationToken cancellationToken) =>
        _searches.GetOrAdd(hardwareId, id =>
            // Sorted by date, newest first: the search is fuzzy and capped at 1000 rows, so the first
            // page (25 rows) has to hold the newest packages.
            _client.GetAsync(
                $"Search.aspx?q={Uri.EscapeDataString(id)}&scol=DateComputed&sdir=desc",
                CatalogParser.ParseSearch,
                cancellationToken));

    private Task<CatalogUpdateDetails> DetailsAsync(Guid updateId, CancellationToken cancellationToken) =>
        _details.GetOrAdd(updateId, id =>
            _client.GetAsync(
                $"ScopedViewInline.aspx?updateid={id.ToString("D", CultureInfo.InvariantCulture)}",
                html => CatalogParser.ParseDetails(html, id),
                cancellationToken));

    private static DriverCandidate? ToCandidate(CatalogUpdateDetails details, CatalogSearchRow row, int? minBuild)
    {
        if (DriverVersion.ParseOrNull(details.Version) is not { } version)
        {
            return null;
        }

        return new DriverCandidate
        {
            Source = SourceName,
            Id = details.UpdateId.ToString("D", CultureInfo.InvariantCulture),
            Title = details.Title,
            Version = version,
            Date = details.Date,
            Provider = details.Provider,
            Manufacturer = details.Manufacturer,
            Class = details.DriverClass,
            Architectures = details.Architectures,
            MinOsBuild = minBuild,
            HardwareIds = details.HardwareIds,
            SizeBytes = row.SizeBytes,
        };
    }

    public void Dispose() => _client.Dispose();
}
