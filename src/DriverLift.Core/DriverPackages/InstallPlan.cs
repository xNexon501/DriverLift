using DriverLift.Core.Drivers;

namespace DriverLift.Core.DriverPackages;

/// <summary>Which offers an update run installs, and in which order.</summary>
public static class InstallPlan
{
    /// <summary>
    /// The offers to install. Without <paramref name="deviceIds"/>: every update except "manual only" (storage
    /// controllers). With it: exactly those devices (by instance ID), manual-only ones included, since the user
    /// named them. <paramref name="unknownIds"/> lists the named devices that have no update.
    /// </summary>
    public static IReadOnlyList<DeviceUpdateCheck> Select(
        IEnumerable<DeviceUpdateCheck> checks,
        IReadOnlyCollection<string>? deviceIds,
        out IReadOnlyList<string> unknownIds)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var updates = checks.Where(c => c is { Status: UpdateStatus.UpdateAvailable, Best: not null }).ToList();
        if (deviceIds is null)
        {
            unknownIds = [];
            return Order(updates.Where(c => !c.ManualOnly));
        }

        var wanted = new HashSet<string>(deviceIds, StringComparer.OrdinalIgnoreCase);
        var selected = updates.Where(c => wanted.Contains(c.Device.InstanceId)).ToList();
        unknownIds = [.. deviceIds.Where(id => !selected.Any(c => string.Equals(c.Device.InstanceId, id, StringComparison.OrdinalIgnoreCase)))];
        return Order(selected);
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

    private static List<DeviceUpdateCheck> Order(IEnumerable<DeviceUpdateCheck> checks) =>
        [.. checks
            .OrderBy(c => Stage(c.Device.ClassName))
            .ThenBy(c => c.Device.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Device.InstanceId, StringComparer.OrdinalIgnoreCase)];
}
