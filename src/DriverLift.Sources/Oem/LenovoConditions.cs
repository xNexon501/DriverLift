using System.Globalization;
using System.Xml.Linq;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Sources.Oem;

/// <summary>
/// Evaluates the condition trees of a Lenovo package descriptor (<c>Dependencies</c>, and the conditions next to a
/// <c>_Driver</c> in <c>DetectInstall</c>): <c>And</c>, <c>Or</c>, <c>Not</c> over tests named with a leading underscore.
/// <para>
/// WHY three values: DriverLift evaluates only the tests it can answer from the scan without running anything
/// (<c>_OS</c>, <c>_WindowsBuildVersion</c>, <c>_CPUAddressWidth</c>, <c>_Bios</c>, <c>_PnPID</c>). Every other test
/// (<c>_ExternalDetection</c> runs a Lenovo EXE, <c>_RegistryKey</c>, <c>_Firmware</c>, ...) is unknown, and an
/// unknown never decides on its own: <c>And(true, unknown)</c> is unknown, <c>Or(false, unknown)</c> is unknown,
/// <c>Not(unknown)</c> is unknown (Kleene logic). A package is left out only when its conditions are false; the INF
/// still decides at install.
/// </para>
/// </summary>
internal sealed class LenovoConditions
{
    /// <summary>WHY a limit: a hostile descriptor could nest conditions deeply enough to exhaust the stack.</summary>
    private const int MaxDepth = 32;

    private readonly TargetPlatform _platform;
    private readonly string? _biosVersion;
    private readonly IReadOnlyCollection<string> _deviceIds;

    /// <param name="biosVersion">The SMBIOS BIOS version, e.g. "N32ET75W (1.51 )"; null when unknown.</param>
    /// <param name="deviceIds">The hardware IDs of the scanned devices.</param>
    public LenovoConditions(TargetPlatform platform, string? biosVersion, IReadOnlyCollection<string> deviceIds)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(deviceIds);
        _platform = platform;
        _biosVersion = biosVersion?.Trim() is { Length: > 0 } b ? b : null;
        _deviceIds = deviceIds;
    }

    /// <summary>True, false, or null for unknown.</summary>
    public bool? Evaluate(XElement condition) => Evaluate(condition, 0);

    /// <summary>
    /// All children of <paramref name="parent"/> combined with And (the form <c>Dependencies</c> and
    /// <c>DetectInstall</c> use for their top level). No children = true.
    /// </summary>
    public bool? EvaluateAll(XElement parent) => And(parent.Elements(), 0);

    private bool? Evaluate(XElement e, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        return e.Name.LocalName switch
        {
            "And" => And(e.Elements(), depth + 1),
            "Or" => Or(e.Elements(), depth + 1),
            "Not" => e.Elements().Count() == 1 ? !Evaluate(e.Elements().First(), depth + 1) : null,
            "_OS" => Any(e.Elements("OS").Select(o => Os((string)o))),
            "_WindowsBuildVersion" => Any(e.Elements("Version").Select(v => LenovoVersion.InRange((string)v, _platform.Build))),
            "_CPUAddressWidth" => Any(e.Elements("AddressWidth").Select(a => AddressWidth((string)a))),
            "_Bios" => Any(e.Elements("Level").Select(l => Bios((string)l))),
            "_PnPID" => PnpId((string)e),
            _ => null,
        };
    }

    private bool? And(IEnumerable<XElement> children, int depth)
    {
        bool unknown = false;
        foreach (var child in children)
        {
            switch (Evaluate(child, depth))
            {
                case false:
                    return false;
                case null:
                    unknown = true;
                    break;
            }
        }

        return unknown ? null : true;
    }

    private bool? Or(IEnumerable<XElement> children, int depth) => Any(children.Select(c => Evaluate(c, depth)));

    /// <summary>True when any value is true; else unknown when any is unknown; else false (also for none).</summary>
    private static bool? Any(IEnumerable<bool?> values)
    {
        bool unknown = false;
        foreach (bool? v in values)
        {
            if (v == true)
            {
                return true;
            }

            unknown |= v is null;
        }

        return unknown ? null : false;
    }

    /// <summary>
    /// "WIN10", "WIN10.*", "WIN10-PRO", "WIN11", ...: the Windows version is compared, the edition is not (a driver
    /// doesn't depend on it). Another Windows ("WIN7", "WIN8.1") is false; anything else is unknown.
    /// </summary>
    private bool? Os(string? value)
    {
        string v = value?.Trim().ToUpperInvariant() ?? "";
        if (!v.StartsWith("WIN", StringComparison.Ordinal))
        {
            return null;
        }

        int end = 3;
        while (end < v.Length && (char.IsAsciiDigit(v[end]) || (v[end] == '.' && end + 1 < v.Length && char.IsAsciiDigit(v[end + 1]))))
        {
            end++;
        }

        if (end == 3 || (end < v.Length && v[end] is not ('.' or '-')))
        {
            return null;
        }

        string running = _platform.Build >= WindowsVersion.FirstWindows11Build ? "11" : "10";
        return v[3..end] == running;
    }

    private bool? AddressWidth(string? value)
    {
        if (!int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int bits))
        {
            return null;
        }

        int ours = _platform.Architecture.ToUpperInvariant() switch
        {
            "AMD64" or "ARM64" => 64,
            "X86" => 32,
            _ => 0,
        };
        return ours == 0 ? null : bits == ours;
    }

    /// <summary>
    /// A BIOS level pattern: "*" or a prefix ending in "*" ("N32ET*") against the SMBIOS BIOS version, which on
    /// ThinkPads starts with the BIOS ID ("N32ET75W (1.51 )"). Any other form is unknown.
    /// </summary>
    private bool? Bios(string? value)
    {
        string level = value?.Trim() ?? "";
        if (level.Length == 0 || level.IndexOf('*', StringComparison.Ordinal) is int star && star != level.Length - 1)
        {
            return null;
        }

        string prefix = level[..^1];
        if (prefix.Length == 0)
        {
            return true;
        }

        if (_biosVersion is null || !prefix.All(char.IsAsciiLetterOrDigit))
        {
            return null;
        }

        return _biosVersion.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private bool? PnpId(string? value)
    {
        string id = value?.Trim() ?? "";
        if (id.Length == 0 || id.Contains('*', StringComparison.Ordinal))
        {
            return null;
        }

        return _deviceIds.Any(d => LenovoIds.Contains(d, id));
    }
}

/// <summary>Lenovo's version expressions: "X" (exactly), "X^" (X or newer), "^X" (up to X), "X^Y" (from X to Y).</summary>
internal static class LenovoVersion
{
    /// <summary>
    /// The lowest version the expression allows, as text; null for "^X" (no lower bound) or an empty value.
    /// WHY the lower bound is the package's driver version: in <c>DetectInstall</c> the expression says which installed
    /// versions count as "this package is installed", so its lower bound is the version the package brings.
    /// </summary>
    public static string? LowerBound(string? expression)
    {
        string e = expression?.Trim() ?? "";
        int caret = e.IndexOf('^', StringComparison.Ordinal);
        string low = (caret < 0 ? e : e[..caret]).Trim();
        return low.Length == 0 ? null : low;
    }

    /// <summary>Whether <paramref name="value"/> fits a whole-number expression ("18362^"); null when it isn't one.</summary>
    public static bool? InRange(string? expression, int value)
    {
        string e = expression?.Trim() ?? "";
        int caret = e.IndexOf('^', StringComparison.Ordinal);
        string low = caret < 0 ? e : e[..caret];
        string high = caret < 0 ? e : e[(caret + 1)..];
        if (high.Contains('^', StringComparison.Ordinal) || (low.Length == 0 && high.Length == 0))
        {
            return null;
        }

        int? lo = low.Length == 0 ? null : Number(low);
        int? hi = high.Length == 0 ? null : Number(high);
        if ((low.Length > 0 && lo is null) || (high.Length > 0 && hi is null))
        {
            return null;
        }

        return (lo is null || value >= lo) && (hi is null || value <= hi);
    }

    private static int? Number(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;
}

/// <summary>How Lenovo descriptors name devices.</summary>
internal static class LenovoIds
{
    /// <summary>
    /// Whether <paramref name="fragment"/> appears in <paramref name="hardwareId"/> as whole segments: it starts at the
    /// start or after a <c>\</c> or <c>&amp;</c>, and ends at the end or before a <c>&amp;</c>. Lenovo lists some devices
    /// by a part of the ID: Realtek audio as <c>VEN_10EC&amp;DEV_0287</c>, which is part of
    /// <c>HDAUDIO\FUNC_01&amp;VEN_10EC&amp;DEV_0287&amp;SUBSYS_17AA22C0&amp;REV_1003</c>. WHY whole segments:
    /// <c>DEV_0287</c> must not match <c>DEV_02870</c>.
    /// </summary>
    public static bool Contains(string hardwareId, string fragment)
    {
        if (fragment.Length == 0)
        {
            return false;
        }

        for (int at = hardwareId.IndexOf(fragment, StringComparison.OrdinalIgnoreCase); at >= 0;
            at = hardwareId.IndexOf(fragment, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            int end = at + fragment.Length;
            bool startOk = at == 0 || hardwareId[at - 1] is '\\' or '&';
            bool endOk = end == hardwareId.Length || hardwareId[end] == '&';
            if (startOk && endOk)
            {
                return true;
            }
        }

        return false;
    }
}
