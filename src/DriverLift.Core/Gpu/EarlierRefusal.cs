using DriverLift.Core.Hardware;
using DriverLift.Core.History;

namespace DriverLift.Core.Gpu;

/// <summary>
/// Finds an earlier attempt that showed a vendor release is not an update for a GPU as it is now. WHY: the check
/// compares only the vendor's release number, while the install also ranks the package's INF against the installed
/// driver (an OEM laptop driver matched on a more specific ID, or with a newer date, wins). The vendor's manifest has
/// no INF data, so only an attempt can tell; once it has, offering the same release again would only repeat a
/// gigabyte download that ends the same way.
/// </summary>
public static class EarlierRefusal
{
    /// <summary>
    /// The newest entry for <paramref name="device"/> from <paramref name="offer"/> (same
    /// <see cref="GpuDriverOffer.Name"/>) that kept the current driver, when the device still has the driver version
    /// that entry kept; otherwise null. A different installed driver (updated, rolled back, replaced by Windows) may
    /// rank differently, so it gets the offer again.
    /// </summary>
    public static HistoryEntry? Find(IReadOnlyList<HistoryEntry> entries, Device device, GpuDriverOffer offer)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(offer);

        if (device.Driver?.Version is not { } installed)
        {
            return null;
        }

        return entries.LastOrDefault(e =>
            e.Result == InstallResult.KeptCurrent
            && string.Equals(e.DeviceInstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(e.Source, offer.Name, StringComparison.Ordinal)
            && string.Equals(e.Old.Version, installed, StringComparison.Ordinal));
    }
}
