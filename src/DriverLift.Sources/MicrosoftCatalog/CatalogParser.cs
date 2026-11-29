using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>One row of a catalog search result page.</summary>
internal sealed record CatalogSearchRow(
    Guid UpdateId,
    string Title,
    string Products,
    string Classification,
    DateOnly? LastUpdated,
    string Version,
    long? SizeBytes);

/// <summary>The driver part of a catalog update's details page.</summary>
internal sealed record CatalogUpdateDetails(
    Guid UpdateId,
    string Title,
    string Version,
    DateOnly Date,
    string? Provider,
    string? Manufacturer,
    string? DriverClass,
    IReadOnlyList<string> Architectures,
    IReadOnlyList<string> HardwareIds);

/// <summary>
/// Extracts data from catalog HTML by the page's stable element ids (PLAN.md section 5, Stage 2 decisions).
/// WHY no HTML library: the pages are machine-generated with fixed ids, and a few bounded regexes
/// (with match timeouts) are a smaller attack surface than a full HTML parser on untrusted input.
/// Anything unexpected throws <see cref="SourceException"/>: a silent partial parse could hide updates.
/// </summary>
internal static partial class CatalogParser
{
    private const int RegexTimeoutMs = 2000;

    /// <summary>
    /// WHY this exists: when the catalog is overloaded or rate-limits a client, it answers 200 OK with a
    /// search page whose results container is empty and that has no "no results" note. Seen 2026-11-29
    /// after a burst of about 400 requests: queries that had just returned 25 rows came back like this.
    /// It must never be read as "zero results", or every device would silently look up to date.
    /// </summary>
    public static bool IsBusyPage(string html) =>
        !html.Contains("id=\"ctl00_catalogBody_noResults\"", StringComparison.Ordinal)
        && EmptyResultsContainer().IsMatch(html);

    /// <summary>Empty when the page says there are no results.</summary>
    public static IReadOnlyList<CatalogSearchRow> ParseSearch(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (html.Contains("id=\"ctl00_catalogBody_noResults\"", StringComparison.Ordinal))
        {
            return [];
        }

        if (IsBusyPage(html))
        {
            throw new SourceException("Microsoft Update Catalog is busy or rate-limiting requests (empty result page). Try again later.");
        }

        if (!html.Contains("id=\"ctl00_catalogBody_updateMatches\"", StringComparison.Ordinal))
        {
            throw new SourceException("Microsoft Update Catalog returned an unexpected search page (no results table).");
        }

        var cells = new Dictionary<Guid, Dictionary<int, string>>();
        var order = new List<Guid>();
        foreach (Match m in SearchCell().Matches(html))
        {
            var id = Guid.Parse(m.Groups["id"].ValueSpan, CultureInfo.InvariantCulture);
            if (!cells.TryGetValue(id, out var row))
            {
                row = [];
                cells[id] = row;
                order.Add(id);
            }

            row[int.Parse(m.Groups["col"].ValueSpan, CultureInfo.InvariantCulture)] = m.Groups["v"].Value;
        }

        var rows = new List<CatalogSearchRow>(order.Count);
        foreach (var id in order)
        {
            var row = cells[id];
            if (!row.TryGetValue(1, out var title) || !row.TryGetValue(5, out var version))
            {
                throw new SourceException($"Microsoft Update Catalog search row {id} is missing its title or version.");
            }

            rows.Add(new CatalogSearchRow(
                id,
                Text(title),
                Text(row.GetValueOrDefault(2, "")),
                Text(row.GetValueOrDefault(3, "")),
                ParseDate(Text(row.GetValueOrDefault(4, ""))),
                Text(version),
                row.TryGetValue(6, out var size) && OriginalSize().Match(size) is { Success: true } s
                    && long.TryParse(s.Groups["v"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes)
                    ? bytes
                    : null));
        }

        if (rows.Count == 0)
        {
            throw new SourceException("Microsoft Update Catalog search page has a results table but no rows could be read.");
        }

        return rows;
    }

    public static CatalogUpdateDetails ParseDetails(string html, Guid updateId)
    {
        ArgumentNullException.ThrowIfNull(html);
        var spans = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in DetailSpan().Matches(html))
        {
            spans.TryAdd(m.Groups["k"].Value, Text(m.Groups["v"].Value));
        }

        string Required(string key) =>
            spans.TryGetValue(key, out var v) && v.Length > 0
                ? v
                : throw new SourceException($"Microsoft Update Catalog details for {updateId} have no '{key}'.");

        string? Optional(string key) => spans.TryGetValue(key, out var v) && v.Length > 0 && v != "n/a" ? v : null;

        if (spans.TryGetValue("UpdateID", out var pageId) && !string.Equals(pageId, updateId.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new SourceException($"Microsoft Update Catalog returned details for {pageId} instead of {updateId}.");
        }

        var date = ParseDate(Required("versionDate"))
            ?? throw new SourceException($"Microsoft Update Catalog details for {updateId} have an unreadable driver date.");

        var archMatch = ArchitectureBlock().Match(html);
        var architectures = archMatch.Success
            ? Text(archMatch.Groups["v"].Value)
                .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
                .Select(InfArchitecture)
                .OfType<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList()
            : [];

        int start = html.IndexOf("id=\"driverhwIDs\"", StringComparison.Ordinal);
        int end = start < 0 ? -1 : html.IndexOf("id=\"ScopedViewHandler_labelSupportedUpdateIDs\"", start, StringComparison.Ordinal);
        if (start < 0 || end < 0)
        {
            throw new SourceException($"Microsoft Update Catalog details for {updateId} have no hardware ID list.");
        }

        var hardwareIds = HardwareIdItem().Matches(html[start..end])
            .Select(m => Text(m.Groups["v"].Value))
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CatalogUpdateDetails(
            updateId,
            Required("titleText"),
            Required("version"),
            date,
            Optional("driverProvider"),
            Optional("manufacturer"),
            Optional("driverClass"),
            architectures,
            hardwareIds);
    }

    /// <summary>Catalog dates are US format, e.g. <c>4/13/2026</c>.</summary>
    internal static DateOnly? ParseDate(string text) =>
        DateOnly.TryParseExact(text, "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static string? InfArchitecture(string catalogArch) => catalogArch.ToUpperInvariant() switch
    {
        "AMD64" or "X64" => "amd64",
        "ARM64" => "arm64",
        "X86" => "x86",
        "ARM" => "arm",
        _ => null,
    };

    /// <summary>Strips tags, decodes entities and collapses whitespace.</summary>
    private static string Text(string html) =>
        Whitespace().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ").Trim();

    [GeneratedRegex(
        """id="(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})_C(?<col>[1-6])_R\d+">(?<v>.*?)</td>""",
        RegexOptions.Singleline | RegexOptions.CultureInvariant,
        RegexTimeoutMs)]
    private static partial Regex SearchCell();

    [GeneratedRegex("""<div id="tableContainer" class="resultsBackGround">\s*</div>""", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex EmptyResultsContainer();

    [GeneratedRegex("""_originalSize">\s*(?<v>\d+)\s*<""", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex OriginalSize();

    [GeneratedRegex("""<span id="ScopedViewHandler_(?<k>\w+)"[^>]*>(?<v>[^<]*)</span>""", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex DetailSpan();

    [GeneratedRegex("""id="archDiv">\s*<span[^>]*>[^<]*</span>(?<v>[^<]*)</div>""", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex ArchitectureBlock();

    [GeneratedRegex("""<div style="padding-bottom: 0.3em;">(?<v>[^<]*)</div>""", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex HardwareIdItem();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, RegexTimeoutMs)]
    private static partial Regex Whitespace();
}
