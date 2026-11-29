using System.Text.RegularExpressions;
using DriverLift.Core.Drivers;

namespace DriverLift.Sources;

/// <summary>
/// Reads the driver version from a Microsoft update title. Windows Update Agent has no version property
/// (checked 2026-11-29), and older Microsoft Update Catalog entries show "n/a" in their version field, but
/// the titles of both end with the version in one of two forms:
/// "Intel Corporation - Bluetooth - 22.30.0.4" or "Intel net Driver Update (24.30.1.1)".
/// </summary>
internal static partial class UpdateTitle
{
    /// <summary>Null when the title doesn't end with a version.</summary>
    public static DriverVersion? Version(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        try
        {
            var m = TitleVersion().Match(title);
            return m.Success ? DriverVersion.ParseOrNull(m.Groups["v"].Value) : null;
        }
        catch (RegexMatchTimeoutException)
        {
            // Treated like a title without a version: the entry is skipped, the check goes on.
            return null;
        }
    }

    [GeneratedRegex("""(?:\s-\s|\()(?<v>\d+(?:\.\d+){1,3})\)?\s*$""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TitleVersion();
}
