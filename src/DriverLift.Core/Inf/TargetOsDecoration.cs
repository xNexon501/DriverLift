using System.Globalization;

namespace DriverLift.Core.Inf;

/// <summary>
/// A TargetOSVersion decoration from the INF [Manufacturer] section:
/// <c>NT[Architecture][.[OSMajorVersion][.[OSMinorVersion][.[ProductType][.[SuiteMask][.[BuildNumber]]]]]]</c>,
/// e.g. <c>NTamd64.10.0...19041</c>.
/// </summary>
public sealed record TargetOsDecoration(
    string Text,
    string? Architecture,
    int? MajorVersion,
    int? MinorVersion,
    int? ProductType,
    uint? SuiteMask,
    int? BuildNumber)
{
    public static TargetOsDecoration? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string s = text.Trim();
        if (!s.StartsWith("NT", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] parts = s[2..].Split('.');
        if (parts.Length > 6)
        {
            return null;
        }

        string? arch = parts[0].Length > 0 ? parts[0].ToLowerInvariant() : null;
        if (arch is not (null or "x86" or "amd64" or "arm64" or "arm" or "ia64"))
        {
            return null;
        }

        if (!TryInt(parts, 1, out int? major) || !TryInt(parts, 2, out int? minor)
            || !TryInt(parts, 3, out int? productType) || !TryInt(parts, 5, out int? build))
        {
            return null;
        }

        uint? suite = null;
        if (parts.Length > 4 && parts[4].Length > 0)
        {
            if (!TryUInt(parts[4], out uint mask))
            {
                return null;
            }

            suite = mask;
        }

        return new TargetOsDecoration(s, arch, major, minor, productType, suite, build);
    }

    /// <summary>
    /// Whether Windows on <paramref name="platform"/> may use the models section with this decoration
    /// (Microsoft Learn, "INF Manufacturer Section").
    /// </summary>
    public bool AppliesTo(TargetPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);

        // WHY: since Server 2003 SP1 a non-x86 models section must name its architecture; an
        // architecture-less decoration only applies to x86.
        string arch = Architecture ?? "x86";
        if (!string.Equals(arch, platform.Architecture, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (MajorVersion is { } major)
        {
            int cmp = (major, MinorVersion ?? 0).CompareTo((platform.MajorVersion, platform.MinorVersion));
            if (cmp > 0)
            {
                return false;
            }

            // The build number is a minimum, and only checked when major.minor match exactly.
            if (cmp == 0 && BuildNumber is { } build && platform.Build < build)
            {
                return false;
            }
        }

        if (ProductType is { } type && type != platform.ProductType)
        {
            return false;
        }

        // WHY: we don't read the OS suite mask, and every suite bit names a server/embedded edition that a
        // Windows 10/11 client lacks. Treating such a section as not applicable never over-matches.
        return SuiteMask is null or 0;
    }

    /// <summary>
    /// Order among applicable decorations: Windows picks the highest OS version not above the running one,
    /// then the closest product type/suite match.
    /// </summary>
    internal (int Major, int Minor, int Build, int ProductType) Specificity =>
        (MajorVersion ?? 0, MinorVersion ?? 0, BuildNumber ?? 0, ProductType is null ? 0 : 1);

    private static bool TryInt(string[] parts, int index, out int? value)
    {
        value = null;
        if (index >= parts.Length || parts[index].Length == 0)
        {
            return true;
        }

        if (!TryUInt(parts[index], out uint v) || v > int.MaxValue)
        {
            return false;
        }

        value = (int)v;
        return true;
    }

    private static bool TryUInt(string s, out uint value) =>
        s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(s.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value)
            : uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
}
