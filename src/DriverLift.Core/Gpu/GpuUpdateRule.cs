using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.Gpu;

public enum GpuUpdateState
{
    /// <summary>The GPU runs no driver from its vendor (none at all, or Windows' basic display driver).</summary>
    NoVendorDriver,

    UpdateAvailable,

    UpToDate,

    /// <summary>The installed and the offered version can't be compared. Never offered as an update.</summary>
    Unknown,

    /// <summary>
    /// Newer by the vendor's release number, but an earlier attempt showed its driver is not an update for the GPU's
    /// current driver (see <see cref="EarlierRefusal"/>). Not offered again.
    /// </summary>
    NotAnUpdateForThisCard,
}

/// <summary>Whether a vendor package is an update for a GPU. Never a downgrade: an offer that isn't newer is not one.</summary>
public static class GpuUpdateRule
{
    /// <param name="amdReleaseVersion">AMD only: the <c>ReleaseVersion</c> value of the GPU's driver key, null when absent.</param>
    public static GpuUpdateState Evaluate(GpuDriverOffer offer, Device device, string? amdReleaseVersion)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(device);

        var driver = device.Driver;
        if (driver is null || !IsVendorDriver(offer.Vendor, driver.Provider))
        {
            return GpuUpdateState.NoVendorDriver;
        }

        int? order = offer.Vendor switch
        {
            GpuVendor.Nvidia => CompareNvidia(offer, driver),
            GpuVendor.Amd => CompareAmd(offer, amdReleaseVersion),
            _ => null,
        };

        return order switch
        {
            null => GpuUpdateState.Unknown,
            <= 0 => GpuUpdateState.UpToDate,

            // A higher version with an older date than the installed driver is the same trap as for INF drivers
            // (a re-release of an old branch): not offered.
            _ when driver.Date is { } installedDate && offer.Date < installedDate => GpuUpdateState.UpToDate,
            _ => GpuUpdateState.UpdateAvailable,
        };
    }

    /// <summary>
    /// WHY by provider name: Windows' own fallback (Microsoft Basic Display Adapter, provider "Microsoft") also binds to
    /// the GPU's PCI ID, and comparing its version with a vendor release would be meaningless.
    /// </summary>
    private static bool IsVendorDriver(GpuVendor vendor, string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
        {
            return false;
        }

        string name = vendor switch
        {
            GpuVendor.Nvidia => "NVIDIA",
            GpuVendor.Amd => "Advanced Micro Devices",
            GpuVendor.Intel => "Intel",
            _ => throw new ArgumentOutOfRangeException(nameof(vendor)),
        };

        return provider.Contains(name, StringComparison.OrdinalIgnoreCase)
            || (vendor == GpuVendor.Amd && provider.Trim().Equals("AMD", StringComparison.OrdinalIgnoreCase));
    }

    private static int? CompareNvidia(GpuDriverOffer offer, InstalledDriver driver) =>
        NvidiaVersion.TryParse(offer.Version, out var offered)
        && DriverVersion.TryParse(driver.Version, out var installedVersion)
        && NvidiaVersion.FromDriverVersion(installedVersion) is { } installed
            ? offered.CompareTo(installed)
            : null;

    private static int? CompareAmd(GpuDriverOffer offer, string? amdReleaseVersion) =>
        AmdRelease.BuildVersion(offer.InternalBuild) is { } offered && AmdRelease.BuildVersion(amdReleaseVersion) is { } installed
            ? offered.CompareTo(installed)
            : null;
}
