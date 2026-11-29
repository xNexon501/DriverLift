using System.Globalization;
using System.Text.Json;
using DriverLift.Core.Gpu;

namespace DriverLift.Sources.Gpu;

/// <summary>One AMD driver package from a branch manifest.</summary>
/// <param name="Skus">Supported GPUs as <c>DEV-REV</c> or <c>DEV-REV-SUBSYS-SUBVENDOR</c>, upper case hex.</param>
public sealed record AmdPackage(
    string Edition,
    string ExternalVersion,
    string InternalBuild,
    Uri FullBuild,
    long? SizeBytes,
    DateOnly Date,
    Uri? ReleaseNotes,
    IReadOnlySet<string> Skus);

/// <summary>
/// The manifests AMD Software itself reads to find driver updates (<c>drivers.amd.com/drivers/installer/json/</c>).
/// AMD doesn't document them; the format here is what AMD served on 2026-11-29 (recorded in tests/fixtures/amd).
/// Anything unexpected is a <see cref="SourceException"/>, never a guess.
/// </summary>
public static class AmdManifest
{
    public static readonly Uri IndexUri = new("https://drivers.amd.com/drivers/installer/json/version.json");

    /// <summary>
    /// Hosts AMD's manifests and installers are served from. The manifests name <c>www2.ati.com</c>, which redirects
    /// to the same path on <c>drivers.amd.com</c>.
    /// </summary>
    public static readonly IReadOnlySet<string> Hosts = new HashSet<string>(["drivers.amd.com", "www2.ati.com"], StringComparer.OrdinalIgnoreCase);

    public const int MaxResponseBytes = 256 * 1024;

    /// <summary>
    /// The consumer driver branches, newest GPUs first, per channel. WHY not the "AllAsics" / <c>_c</c> branch: it is a
    /// combined package that lists older GPUs too but carries the newest branch's build number, while those GPUs get
    /// the maintenance driver from it; comparing that number with what they run would always look like an update.
    /// The workstation (PRO) and Boot Camp branches are not offered.
    /// </summary>
    public static IReadOnlyList<string> Branches(GpuChannel channel) => channel switch
    {
        GpuChannel.Recommended => ["Consumer_Whql_Win10_productionASICs", "Consumer_Maintenance_Win10", "Consumer_Legacy_Win10"],
        GpuChannel.Optional => ["Consumer_beta_Win10_productionASICs", "Consumer_beta_Maintenance_Win10"],
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    private static readonly JsonDocumentOptions _jsonOptions = new() { MaxDepth = 16 };

    /// <summary>The manifest URL of each branch in <c>version.json</c> that is one of <see cref="Branches"/>.</summary>
    /// <exception cref="SourceException">Not the expected format, or a URL outside <see cref="Hosts"/>.</exception>
    public static IReadOnlyDictionary<string, Uri> ParseIndex(string json)
    {
        using var doc = Open(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SourceException("AMD version.json is not an object.");
        }

        var branches = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (string key in Branches(GpuChannel.Recommended).Concat(Branches(GpuChannel.Optional)))
        {
            if (root.TryGetProperty(key, out var branch))
            {
                branches[key] = Url(Text(branch, "url", "version.json"))
                    ?? throw new SourceException($"AMD version.json has an unexpected URL for {key}.");
            }
        }

        if (branches.Count == 0)
        {
            throw new SourceException("AMD version.json lists none of the known driver branches.");
        }

        return branches;
    }

    /// <summary>The packages in one branch manifest (AMD lists exactly one so far).</summary>
    /// <exception cref="SourceException">Not the expected format.</exception>
    public static IReadOnlyList<AmdPackage> ParseBranch(string json)
    {
        using var doc = Open(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
        {
            throw new SourceException("AMD branch manifest is not a non-empty array.");
        }

        var packages = new List<AmdPackage>();
        foreach (var item in root.EnumerateArray())
        {
            const string what = "AMD branch manifest";
            string internalBuild = Text(item, "internalbuildversion", what);
            if (AmdRelease.BuildVersion(internalBuild) is null)
            {
                throw new SourceException($"AMD branch manifest has an unexpected build '{internalBuild}'.");
            }

            if (!item.TryGetProperty("skus", out var skus) || skus.ValueKind != JsonValueKind.Array)
            {
                throw new SourceException("AMD branch manifest has no skus.");
            }

            var skuSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var sku in skus.EnumerateArray())
            {
                if (sku.ValueKind == JsonValueKind.String && sku.GetString() is { Length: > 0 } s)
                {
                    skuSet.Add(s.Trim());
                }
            }

            packages.Add(new AmdPackage(
                Text(item, "edition", what),
                Text(item, "externalbuildversion", what),
                internalBuild,
                Url(Text(item, "fullbuild", what)) ?? throw new SourceException("AMD branch manifest has an unexpected fullbuild URL."),
                SizeBytes(item),
                Date(Text(item, "releasedate", what)),
                item.TryGetProperty("releasenotes", out var notes) && notes.ValueKind == JsonValueKind.String
                    && Uri.TryCreate(notes.GetString(), UriKind.Absolute, out var notesUri) && notesUri.Scheme == Uri.UriSchemeHttps
                    && notesUri.Host.Equals("www.amd.com", StringComparison.OrdinalIgnoreCase)
                    ? notesUri
                    : null,
                skuSet));
        }

        return packages;
    }

    /// <summary>
    /// Whether <paramref name="package"/> lists the GPU: its <c>DEV-REV-SUBSYS-SUBVENDOR</c> or its <c>DEV-REV</c>.
    /// WHY the revision is required: AMD lists revisions one by one (the same device ID can be in two branches with
    /// different revisions), so a GPU without one can't be placed.
    /// </summary>
    public static bool Supports(AmdPackage package, PciDeviceId gpu)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(gpu);
        if (gpu.Vendor != GpuVendor.Amd || gpu.Revision is not { } rev)
        {
            return false;
        }

        string shortSku = string.Create(CultureInfo.InvariantCulture, $"{gpu.DeviceId:X4}-{rev:X2}");
        if (package.Skus.Contains(shortSku))
        {
            return true;
        }

        return gpu.SubsystemId is { } ss && gpu.SubsystemVendorId is { } sv
            && package.Skus.Contains(string.Create(CultureInfo.InvariantCulture, $"{shortSku}-{ss:X4}-{sv:X4}"));
    }

    public static GpuDriverOffer ToOffer(AmdPackage package, GpuChannel channel)
    {
        ArgumentNullException.ThrowIfNull(package);
        return new GpuDriverOffer
        {
            Vendor = GpuVendor.Amd,
            Channel = channel,
            Title = $"{package.Edition} {package.ExternalVersion}",
            Version = package.ExternalVersion,
            InternalBuild = package.InternalBuild,
            Date = package.Date,
            DownloadUrl = package.FullBuild,
            SizeBytes = package.SizeBytes,
            ReleaseNotesUrl = package.ReleaseNotes,
            IsWhql = channel == GpuChannel.Recommended,
        };
    }

    private static JsonDocument Open(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxResponseBytes)
        {
            throw new SourceException("AMD manifest is too large.");
        }

        try
        {
            return JsonDocument.Parse(json, _jsonOptions);
        }
        catch (JsonException ex)
        {
            throw new SourceException("AMD manifest is not valid JSON.", ex);
        }
    }

    private static string Text(JsonElement obj, string name, string what) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s
            ? s.Trim()
            : throw new SourceException($"{what} has no {name}.");

    private static Uri? Url(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && Hosts.Contains(uri.Host)
            ? uri
            : null;

    /// <summary><c>fullbuildfilesize</c> is in MiB: "955.97..." for an installer of 1 002 407 496 bytes.</summary>
    private static long? SizeBytes(JsonElement item) =>
        item.TryGetProperty("fullbuildfilesize", out var size) && size.ValueKind == JsonValueKind.String
        && double.TryParse(size.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double mib)
        && mib is > 0 and < 1_000_000
            ? (long)(mib * 1024 * 1024)
            : null;

    /// <summary><c>11/18/2026</c> (month first).</summary>
    private static DateOnly Date(string text) =>
        DateOnly.TryParseExact(text, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new SourceException($"AMD branch manifest has an unexpected date '{text}'.");
}
