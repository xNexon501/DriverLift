using System.Globalization;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Sources.Gpu;

namespace DriverLift.Sources.Oem;

/// <summary>
/// One Acer model's SCCM driver pack: a CAB with the drivers of the whole model, for one Windows version.
/// </summary>
/// <param name="Model">Acer's model name, e.g. "TravelMate P614-53".</param>
/// <param name="Release">The Windows release Acer made the pack for, e.g. "24H2".</param>
/// <param name="Md5">The catalog's MD5 of the CAB (16 bytes), the only hash Acer gives.</param>
/// <param name="FileName">The CAB's file name, e.g. "TMP614-53_Windows11_All.cab".</param>
public sealed record AcerPack(string Model, DateOnly Date, string Release, Uri Url, byte[] Md5, string FileName)
{
    /// <summary>
    /// Names this release of the pack in offers and history entries. WHY the date too: Acer keeps a pack's file name
    /// when it publishes a new one, so the name alone would make a new pack look like one refused earlier.
    /// </summary>
    public string Id => $"{FileName}@{Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
}

/// <summary>
/// Acer's catalog of SCCM driver packs (<c>AcerCatalog.xml</c>), which Acer made for the Driver Automation Tool
/// (MSEndpointMgr): per model one <c>SCCM</c> element per Windows version with the pack's URL, date and MD5. Read from
/// the file Acer served on 2026-12-04 (tests/fixtures/acer): 109 TravelMate models, Windows 11 packs only, all on
/// <c>global-download.acer.com</c>. The XML is unsigned and so are the packs; trust is HTTPS to Acer's host plus the MD5,
/// and nothing in a pack is ever run: only INFs covered by Microsoft's WHQL signature are installed from it.
/// <c>BIOS</c> elements are never used.
/// </summary>
public static class AcerCatalog
{
    public const string SourceName = "Acer";

    public const string Host = "global-download.acer.com";

    public static readonly IReadOnlySet<string> Hosts = new HashSet<string>([Host], StringComparer.OrdinalIgnoreCase);

    public static readonly Uri CatalogUri = new($"https://{Host}/supportfiles/files/support/sourcefile/msepm/AcerCatalog.xml");

    /// <summary>The catalog was 52 KB on 2026-12-04.</summary>
    public const int MaxCatalogBytes = 4 << 20;

    /// <summary>
    /// The newest pack for <paramref name="model"/> (Acer's model name = the SMBIOS product name, case ignored) on the
    /// platform's Windows version, or null when the catalog has none. Only x64: Acer's packs are x64. WHY the newest
    /// by date and not by release: a model lists a pack per Windows release (the TravelMate Spin P414RN-54 has a 23H2
    /// and a 24H2 one) and the later one replaces the earlier; whether an INF in it fits this Windows build is decided
    /// by the INF itself before anything is offered.
    /// </summary>
    /// <exception cref="SourceException">Not the expected format.</exception>
    public static AcerPack? FindPack(Stream catalogXml, string model, TargetPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(platform);
        var root = SafeXml.Load(catalogXml, MaxCatalogBytes, "The Acer catalog").Root;
        if (root?.Name != "ModelList")
        {
            throw new SourceException("The Acer catalog has an unexpected format.");
        }

        if (!string.Equals(platform.Architecture, "amd64", StringComparison.OrdinalIgnoreCase) || model.Trim() is not { Length: > 0 } name)
        {
            return null;
        }

        string os = platform.Build >= WindowsVersion.FirstWindows11Build ? "win11" : "win10";
        return root.Elements("Model")
            .Where(m => string.Equals(((string?)m.Attribute("name"))?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            .SelectMany(m => m.Elements("SCCM").Select(s => Pack(((string)m.Attribute("name")!).Trim(), s)))
            .Where(p => p is not null && string.Equals(p.Value.Os, os, StringComparison.OrdinalIgnoreCase))
            .Select(p => p!.Value.Pack)
            .OrderByDescending(p => p.Date)
            .ThenByDescending(p => p.Release, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>An entry with a date, a release, an MD5 and a CAB URL on Acer's host; else null (skipped, not guessed).</summary>
    private static (string Os, AcerPack Pack)? Pack(string model, System.Xml.Linq.XElement sccm)
    {
        string os = ((string?)sccm.Attribute("os"))?.Trim() ?? "";
        string release = ((string?)sccm.Attribute("version"))?.Trim() ?? "";
        string md5 = ((string?)sccm.Attribute("md5"))?.Trim() ?? "";
        if (!DateOnly.TryParseExact(((string?)sccm.Attribute("date"))?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || release.Length == 0 || !release.All(char.IsAsciiLetterOrDigit)
            || md5.Length != 32 || !md5.All(char.IsAsciiHexDigit)
            || PackUri(sccm.Value) is not { } uri)
        {
            return null;
        }

        return (os, new AcerPack(model, date, release, uri, Convert.FromHexString(md5), uri.Segments[^1]));
    }

    /// <summary>An HTTPS URL on <see cref="Host"/>, default port, no query, a plain path ending in <c>.cab</c>; else null.</summary>
    private static Uri? PackUri(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase) || uri.Query.Length > 0 || uri.Fragment.Length > 0
            || !uri.AbsolutePath.EndsWith(".cab", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts.All(p => p is not ("." or "..") && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            ? uri
            : null;
    }
}

/// <summary>Fetches Acer's catalog (<see cref="AcerCatalog"/>).</summary>
public static class AcerSource
{
    /// <summary>The newest driver pack for the model on this Windows version, or null when Acer lists none.</summary>
    /// <param name="handler">For tests; null = a real HTTPS connection.</param>
    /// <exception cref="SourceException">The catalog couldn't be fetched or read.</exception>
    public static Task<AcerPack?> FindPackAsync(string model, TargetPlatform platform, Action<string>? log, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(platform);
        return FindAsync();

        async Task<AcerPack?> FindAsync()
        {
            using var http = new VendorHttpClient(AcerCatalog.SourceName, AcerCatalog.Hosts, AcerCatalog.MaxCatalogBytes, handler, log: log);
            // WHY a 404 is an error here, not "no pack": the catalog is one fixed file for every model, so a missing
            // file means Acer moved it, which must show up as a failure.
            return await http.GetBytesAsync(
                AcerCatalog.CatalogUri,
                (_, body) => AcerCatalog.FindPack(new MemoryStream(body, writable: false), model, platform),
                ct).ConfigureAwait(false);
        }
    }
}
