using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;

namespace DriverLift.Engine;

public sealed record SkippedUpdate(DeviceUpdateCheck Check, string Reason);

/// <param name="Items">What will be installed, in install order.</param>
/// <param name="Skipped">Selected, but refused before the run (shown to the user before they confirm).</param>
/// <param name="UnknownIds">Named devices that have no update.</param>
/// <param name="ManualOnlyAvailable">Updates for "manual only" devices (storage controllers) found by the check.</param>
public sealed record UpdatePlan(
    IReadOnlyList<DeviceUpdateCheck> Items,
    IReadOnlyList<SkippedUpdate> Skipped,
    IReadOnlyList<string> UnknownIds,
    int ManualOnlyAvailable);

public static class UpdatePlanner
{
    /// <summary>
    /// The install plan from a check. Without <paramref name="deviceIds"/>: every update except manual-only ones.
    /// With it: exactly those devices. Offers whose matched ID another present device shares are moved to
    /// <see cref="UpdatePlan.Skipped"/>.
    /// </summary>
    public static UpdatePlan Plan(CheckRun check, IEnumerable<Device> present, IReadOnlyCollection<string>? deviceIds)
    {
        ArgumentNullException.ThrowIfNull(check);
        var presentList = present.ToList();
        var selected = InstallPlan.Select(check.Results.Select(r => r.Check).OfType<DeviceUpdateCheck>(), deviceIds, out var unknown);

        // WHY before the prompt: the user should see what will be left out before confirming. The fresh scan right
        // before the install checks it again.
        var items = new List<DeviceUpdateCheck>();
        var skipped = new List<SkippedUpdate>();
        foreach (var item in selected)
        {
            if (SharedIdError(item.Device, item.Best!.MatchedId, presentList) is { } shared)
            {
                skipped.Add(new SkippedUpdate(item, shared));
            }
            else
            {
                items.Add(item);
            }
        }

        int manualOnly = check.Results.Count(r => r.Check is { Status: UpdateStatus.UpdateAvailable, ManualOnly: true });
        return new UpdatePlan(items, skipped, unknown, manualOnly);
    }

    /// <summary>Why a package with this matched ID can't be installed on the device, or null when no other device shares it.</summary>
    public static string? SharedIdError(Device device, string matchedId, IEnumerable<Device> present)
    {
        int count = InstallPlan.SharingId(device, matchedId, present).Count;
        return count == 0
            ? null
            : $"{count} other device(s) share the ID {matchedId} and Windows would replace their driver too, without a backup, so it is not installed";
    }
}
