using System.Globalization;

namespace DriverLift.Core.Drivers;

/// <summary>
/// A driver version <c>w.x.y.z</c> as in the INF <c>DriverVer</c> directive. Each part is 0-65535
/// (Windows packs the version into a 64-bit value, 16 bits per part). Missing parts count as 0.
/// </summary>
public readonly record struct DriverVersion(ushort Major, ushort Minor, ushort Build, ushort Revision)
    : IComparable<DriverVersion>
{
    public static bool TryParse(string? text, out DriverVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] parts = text.Trim().Split('.');
        if (parts.Length > 4)
        {
            return false;
        }

        Span<ushort> values = stackalloc ushort[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!ushort.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
            {
                return false;
            }
        }

        version = new DriverVersion(values[0], values[1], values[2], values[3]);
        return true;
    }

    public static DriverVersion? ParseOrNull(string? text) => TryParse(text, out var v) ? v : null;

    public int CompareTo(DriverVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c == 0)
        {
            c = Minor.CompareTo(other.Minor);
        }

        if (c == 0)
        {
            c = Build.CompareTo(other.Build);
        }

        return c != 0 ? c : Revision.CompareTo(other.Revision);
    }

    public static bool operator <(DriverVersion left, DriverVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(DriverVersion left, DriverVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(DriverVersion left, DriverVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(DriverVersion left, DriverVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Build}.{Revision}");
}
