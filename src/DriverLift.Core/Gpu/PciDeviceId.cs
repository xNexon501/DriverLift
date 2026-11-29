using System.Globalization;

namespace DriverLift.Core.Gpu;

public enum GpuVendor
{
    Nvidia,
    Amd,
    Intel,
}

/// <summary>
/// The PCI IDs of a device, read from its most specific hardware ID
/// (<c>PCI\VEN_vvvv&amp;DEV_dddd&amp;SUBSYS_ssssvvvv&amp;REV_rr</c>).
/// </summary>
/// <param name="SubsystemId">First four digits of <c>SUBSYS_</c> (the board's own ID).</param>
/// <param name="SubsystemVendorId">Last four digits of <c>SUBSYS_</c> (the board maker, e.g. 1028 = Dell).</param>
public sealed record PciDeviceId(ushort VendorId, ushort DeviceId, ushort? SubsystemId, ushort? SubsystemVendorId, byte? Revision)
{
    private const string Prefix = @"PCI\";

    public GpuVendor? Vendor => VendorId switch
    {
        0x10DE => GpuVendor.Nvidia,
        0x1002 => GpuVendor.Amd,
        0x8086 => GpuVendor.Intel,
        _ => null,
    };

    /// <summary>
    /// The first ID in <paramref name="hardwareIds"/> (most specific first, as Windows lists them) that is a plain PCI
    /// ID. Null when there is none.
    /// </summary>
    public static PciDeviceId? FromHardwareIds(IEnumerable<string> hardwareIds)
    {
        ArgumentNullException.ThrowIfNull(hardwareIds);
        foreach (string id in hardwareIds)
        {
            if (TryParse(id, out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>
    /// Parses <c>PCI\VEN_xxxx&amp;DEV_xxxx</c> with optional <c>&amp;SUBSYS_xxxxxxxx</c> and <c>&amp;REV_xx</c>, in that
    /// order. IDs with other parts (<c>&amp;CC_</c> class codes) are refused: they say nothing more about the board.
    /// </summary>
    public static bool TryParse(string? hardwareId, out PciDeviceId id)
    {
        id = null!;
        if (hardwareId is null || !hardwareId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = hardwareId[Prefix.Length..].Split('&');
        if (parts.Length is < 2 or > 4
            || !TryHex(parts[0], "VEN_", 4, out uint ven)
            || !TryHex(parts[1], "DEV_", 4, out uint dev))
        {
            return false;
        }

        uint? subsys = null;
        uint? rev = null;
        for (int i = 2; i < parts.Length; i++)
        {
            if (subsys is null && rev is null && TryHex(parts[i], "SUBSYS_", 8, out uint s))
            {
                subsys = s;
            }
            else if (rev is null && TryHex(parts[i], "REV_", 2, out uint r))
            {
                rev = r;
            }
            else
            {
                return false;
            }
        }

        id = new PciDeviceId(
            (ushort)ven,
            (ushort)dev,
            subsys is { } sub ? (ushort)(sub >> 16) : null,
            subsys is { } subv ? (ushort)(subv & 0xFFFF) : null,
            rev is { } rv ? (byte)rv : null);
        return true;
    }

    private static bool TryHex(string part, string name, int digits, out uint value)
    {
        value = 0;
        return part.Length == name.Length + digits
            && part.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(part.AsSpan(name.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}
