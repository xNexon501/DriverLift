using System.Text.RegularExpressions;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>
/// Maps Microsoft Update Catalog product names ("Windows 11 Client, version 24H2 and later, Servicing Drivers")
/// to the lowest Windows build they cover. A product that isn't recognized maps to nothing, and a candidate
/// with no recognized product is never offered: an unknown product could mean an unsupported OS.
/// </summary>
internal static partial class CatalogProducts
{
    private static readonly Dictionary<string, int> _windows10 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1507"] = 10240,
        ["1511"] = 10586,
        ["1607"] = 14393,
        ["1703"] = 15063,
        ["1709"] = 16299,
        ["1803"] = 17134,
        ["1809"] = 17763,
        ["1903"] = 18362,
        ["1909"] = 18363,
        ["2004"] = 19041,
        ["20H2"] = 19042,
        ["21H1"] = 19043,
        ["21H2"] = 19044,
        ["22H2"] = 19045,
    };

    // WHY no 26H1: it is a separate Windows 11 platform release (build 28000) for new hardware only, so
    // "26H1 and later" doesn't follow build order. Unknown means dropped, which is the safe side.
    private static readonly Dictionary<string, int> _windows11 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["21H2"] = 22000,
        ["22H2"] = 22621,
        ["23H2"] = 22631,
        ["24H2"] = 26100,
        ["25H2"] = 26200,
    };

    /// <summary>"Vibranium" is the 2004 (19041) servicing branch; 20H2-22H2 are updates of it.</summary>
    private const int VibraniumBuild = 19041;

    /// <summary>Lowest build covered by any recognized product in the (comma-joined) product list, or null.</summary>
    public static int? MinBuild(string products)
    {
        ArgumentNullException.ThrowIfNull(products);
        int? min = null;
        foreach (Match m in ProductPattern().Matches(products))
        {
            int? build = Map(m.Groups["os"].Value, m.Groups["ver"].Value);
            if (build is { } b && (min is null || b < min))
            {
                min = b;
            }
        }

        return min;
    }

    private static int? Map(string os, string version)
    {
        if (version.Equals("Vibranium", StringComparison.OrdinalIgnoreCase))
        {
            return os.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) ? VibraniumBuild : null;
        }

        // "Windows - Client, version 21H2" is how the catalog names the first Windows 11 release.
        var table = os.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) ? _windows10 : _windows11;
        return table.TryGetValue(version, out int build) ? build : null;
    }

    [GeneratedRegex(
        @"(?<os>Windows 11 Client(?: S)?|Windows - Client(?: S)?|Windows 10(?: S)?),\s+(?:version\s+(?<ver>\w+)|(?<ver>Vibranium))\s+and later",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex ProductPattern();
}
