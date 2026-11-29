using System.Globalization;
using System.Text.Json;
using DriverLift.Core.Gpu;

namespace DriverLift.Sources.Gpu;

/// <summary>
/// NVIDIA's driver lookup by PCI device ID, the service the NVIDIA App uses. NVIDIA doesn't document it; the format
/// here is what it answered on 2026-11-29 (recorded in tests/fixtures/nvidia). Anything unexpected is a
/// <see cref="SourceException"/>, never a guess.
/// </summary>
public static class NvidiaLookup
{
    public const string LookupHost = "gfwsl.geforce.com";

    /// <summary>Where the standalone installers live (the lookup's <c>DownloadURLAdmin</c>).</summary>
    public const string DownloadHost = "us.download.nvidia.com";

    public const int MaxResponseBytes = 256 * 1024;

    private const string BasePath =
        "/nvidia_web_services/controller.gfeclientcontent.NG.php/com.nvidia.services.GFEClientContent_NG.getDispDrvrByDevid/";

    private static readonly JsonDocumentOptions _jsonOptions = new() { MaxDepth = 16 };

    /// <summary>
    /// The request for one GPU. The parameters are the smallest set the service answered correctly to (checked live
    /// 2026-11-29): device ID with vendor, Windows 10.0 and its build, 64-bit, English, laptop flag, DCH drivers, and
    /// for Studio drivers <c>upCRD</c>/<c>isCRD</c>.
    /// </summary>
    public static Uri RequestUri(PciDeviceId gpu, int osBuild, bool laptop, GpuChannel channel)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        if (gpu.Vendor != GpuVendor.Nvidia)
        {
            throw new ArgumentException("Not an NVIDIA device.", nameof(gpu));
        }

        if (channel is not (GpuChannel.GameReady or GpuChannel.Studio))
        {
            throw new ArgumentOutOfRangeException(nameof(channel));
        }

        string studio = channel == GpuChannel.Studio ? "1" : "0";
        var query = new Dictionary<string, object>
        {
            ["dIDa"] = new[] { string.Create(CultureInfo.InvariantCulture, $"{gpu.DeviceId:X4}_10DE") },
            ["osC"] = "10.0",
            ["osB"] = osBuild.ToString(CultureInfo.InvariantCulture),
            ["is6"] = "1",
            ["lg"] = "1033",
            ["iLp"] = laptop ? "1" : "0",
            ["dch"] = "1",
            ["upCRD"] = studio,
            ["isCRD"] = studio,
        };

        // WHY serialize and escape instead of building the string: the request is one JSON value in the URL path.
        string json = JsonSerializer.Serialize(query);
        return new Uri($"https://{LookupHost}{BasePath}{Uri.EscapeDataString(json)}");
    }

    /// <summary>
    /// The offered driver, or null when NVIDIA has none for this GPU and channel (unknown device, only a beta, or a
    /// Game Ready answer to a Studio request).
    /// </summary>
    /// <exception cref="SourceException">The answer isn't the format NVIDIA used when this was written.</exception>
    public static GpuDriverOffer? Parse(string json, GpuChannel channel)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaxResponseBytes)
        {
            throw new SourceException("NVIDIA lookup answer is too large.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json, _jsonOptions);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("criteria", out var criteria)
                || !criteria.TryGetProperty("overallState", out var state)
                || state.ValueKind != JsonValueKind.String)
            {
                throw new SourceException("NVIDIA lookup answer has no criteria.overallState.");
            }

            if (state.GetString() != "true")
            {
                return null;
            }

            if (!root.TryGetProperty("DriverAttributes", out var driver) || driver.ValueKind != JsonValueKind.Object)
            {
                throw new SourceException("NVIDIA lookup answer has no DriverAttributes.");
            }

            // WHY IsWHQL is not a filter: the Studio answer (2026-11-29) says IsWHQL 0 for a file named
            // "...-nsd-dch-whql.exe", so the flag is not reliable. Windows itself refuses kernel drivers Microsoft
            // didn't sign, and the installer's NVIDIA signature is checked after the download.
            bool studio = Number(driver, "IsCRD") == 1;
            if (studio != (channel == GpuChannel.Studio) || Number(driver, "IsBeta") != 0)
            {
                return null;
            }

            string version = Text(driver, "Version");
            if (!NvidiaVersion.TryParse(version, out _))
            {
                throw new SourceException($"NVIDIA lookup answer has an unexpected version '{version}'.");
            }

            var url = HttpsUrl(Text(driver, "DownloadURLAdmin"), DownloadHost)
                ?? throw new SourceException("NVIDIA lookup answer has no usable DownloadURLAdmin.");

            return new GpuDriverOffer
            {
                Vendor = GpuVendor.Nvidia,
                Channel = channel,
                Title = Text(driver, "Name"),
                Version = version,
                Date = Date(Text(driver, "ReleaseDateTime")),
                DownloadUrl = url,
                ReleaseNotesUrl = driver.TryGetProperty("DetailsURL", out var details) && details.ValueKind == JsonValueKind.String
                    ? HttpsUrl(details.GetString(), "www.nvidia.com")
                    : null,
                IsWhql = Number(driver, "IsWHQL") == 1,
            };
        }
        catch (JsonException ex)
        {
            throw new SourceException("NVIDIA lookup answer is not valid JSON.", ex);
        }
    }

    private static int Number(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n)
            ? n
            : throw new SourceException($"NVIDIA lookup answer has no number {name}.");

    private static string Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } s
            ? s
            : throw new SourceException($"NVIDIA lookup answer has no {name}.");

    /// <summary><c>2026-11-24T00:00:00+0000</c>: only the date part is used.</summary>
    private static DateOnly Date(string text) =>
        text.Length >= 10 && DateOnly.TryParseExact(text.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : throw new SourceException($"NVIDIA lookup answer has an unexpected date '{text}'.");

    private static Uri? HttpsUrl(string? text, string host) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.IsDefaultPort
        && uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            ? uri
            : null;
}
