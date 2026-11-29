using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.DriverPackages;

/// <summary>Which offers an update run installs, and in which order.</summary>
public static class InstallPlan
{
    /// <summary>
    /// The offers to install. Without <paramref name="deviceIds"/>: every update except "manual only" (storage
    /// controllers), unless <paramref name="includeManualOnly"/>. With it: exactly those devices (by instance ID),
    /// manual-only ones included, since the user named them. <paramref name="unknownIds"/> lists the named devices
    /// that have no update.
    /// </summary>
    public static IReadOnlyList<DeviceUpdateCheck> Select(
        IEnumerable<DeviceUpdateCheck> checks,
        IReadOnlyCollection<string>? deviceIds,
        out IReadOnlyList<string> unknownIds,
        bool includeManualOnly = false)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var updates = checks.Where(c => c is { Status: UpdateStatus.UpdateAvailable, Best: not null }).ToList();
        if (deviceIds is null)
        {
            unknownIds = [];
            return Order(updates.Where(c => includeManualOnly || !c.ManualOnly));
        }

        var wanted = new HashSet<string>(deviceIds, StringComparer.OrdinalIgnoreCase);
        var selected = updates.Where(c => wanted.Contains(c.Device.InstanceId)).ToList();
        unknownIds = [.. deviceIds.Where(id => !selected.Any(c => string.Equals(c.Device.InstanceId, id, StringComparison.OrdinalIgnoreCase)))];
        return Order(selected);
    }

    /// <summary>
    /// The other present devices that list <paramref name="matchedId"/> among their hardware or compatible IDs.
    /// WHY: the PnP update call installs on every present device that matches the ID, and Windows offers no way to
    /// install a driver from a package onto one device only. Any device listed here would get the new driver too,
    /// without a backup or a history entry, so a package with a shared ID is not installed at all.
    /// </summary>
    public static IReadOnlyList<Device> SharingId(Device device, string matchedId, IEnumerable<Device> present)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrEmpty(matchedId);
        ArgumentNullException.ThrowIfNull(present);
        return [.. present.Where(d =>
            !string.Equals(d.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase)
            && (d.HardwareIds.Contains(matchedId, StringComparer.OrdinalIgnoreCase)
                || d.CompatibleIds.Contains(matchedId, StringComparer.OrdinalIgnoreCase)))];
    }

    /// <summary>
    /// Install order: chipset and system devices first (others may depend on them), then storage, then everything
    /// else, then display, network last (the connection may drop while its driver is replaced, and with it any
    /// download still to come). Ties by device name, so a run is reproducible.
    /// </summary>
    public static int Stage(string? className) => className?.ToUpperInvariant() switch
    {
        "SYSTEM" => 0,
        "SCSIADAPTER" or "HDC" => 1,
        "DISPLAY" => 3,
        "NET" => 4,
        _ => 2,
    };

    /// <summary>
    /// Whether a driver of this class may only be installed once every download of the run has finished. WHY:
    /// replacing a network adapter's driver drops the connection, and with it any download still running.
    /// </summary>
    public static bool WaitsForAllDownloads(string? className) => Stage(className) == 4;

    private static List<DeviceUpdateCheck> Order(IEnumerable<DeviceUpdateCheck> checks) =>
        [.. checks
            .OrderBy(c => Stage(c.Device.ClassName))
            .ThenBy(c => c.Device.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Device.InstanceId, StringComparer.OrdinalIgnoreCase)];
}
