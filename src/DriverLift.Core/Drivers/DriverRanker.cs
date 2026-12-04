using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Core.Drivers;

/// <summary>
/// Decides whether any candidate is a safe update for a device. A candidate must match one of the device's
/// IDs at least as specifically as the installed driver, fit the architecture and OS build, and be newer
/// (never a downgrade); each rejection keeps its <see cref="RejectReason"/>. Pure logic: no I/O, no network.
/// </summary>
public static class DriverRanker
{
    /// <summary>
    /// Storage controller classes (SCSIAdapter, HDC). A bad driver here can make Windows unbootable,
    /// so they are never auto-installed.
    /// </summary>
    public static readonly IReadOnlySet<Guid> BootCriticalClasses = new HashSet<Guid>
    {
        new("4d36e97b-e325-11ce-bfc1-08002be10318"), // SCSIAdapter
        new("4d36e96a-e325-11ce-bfc1-08002be10318"), // HDC
    };

    public static DeviceUpdateCheck Check(Device device, TargetPlatform platform, IEnumerable<DriverCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(candidates);

        var usableIds = UsableIds(device);
        int? installedIndex = InstalledMatchIndex(device);
        var installedVersion = DriverVersion.ParseOrNull(device.Driver?.Version);
        var installedDate = device.Driver?.Date;
        bool hasDriver = device.Driver is not null;

        var offers = new List<DriverOffer>();
        var rejected = new List<RejectedCandidate>();
        bool anyMatched = false;

        foreach (var candidate in candidates)
        {
            var (reason, offer) = Evaluate(candidate);
            if (reason is { } r)
            {
                rejected.Add(new RejectedCandidate(candidate, r));
            }
            else
            {
                offers.Add(offer!);
            }
        }

        var best = offers
            .OrderByDescending(o => o.Candidate.Version)
            .ThenByDescending(o => o.Candidate.Date)
            .ThenBy(o => o.MatchIndex)
            .ThenBy(o => TiePriority(o.Candidate))
            .FirstOrDefault();

        var status = best is not null ? UpdateStatus.UpdateAvailable
            : anyMatched ? UpdateStatus.UpToDate
            : UpdateStatus.NotFound;
        bool manualOnly = device.ClassGuid is { } cls && BootCriticalClasses.Contains(cls);
        return new DeviceUpdateCheck(device, status, best, manualOnly, rejected);

        (RejectReason?, DriverOffer?) Evaluate(DriverCandidate c)
        {
            int index = BestMatchIndex(usableIds, c.HardwareIds);
            if (index < 0)
            {
                return (RejectReason.NoIdMatch, null);
            }

            if (!c.Architectures.Contains(platform.Architecture, StringComparer.OrdinalIgnoreCase))
            {
                return (RejectReason.WrongArchitecture, null);
            }

            if (c.MinOsBuild is not { } minBuild || platform.Build < minBuild)
            {
                return (RejectReason.UnsupportedOs, null);
            }

            // From here on the candidate fits the device and OS: if nothing is newer, the device is up to date.
            anyMatched = true;

            if (installedIndex is { } current && index > current)
            {
                return (RejectReason.LessSpecificMatch, null);
            }

            if (hasDriver)
            {
                // WHY reject an unparsable installed version: "newer" can't be proven, and never
                // downgrading matters more than offering an update.
                if (installedVersion is not { } iv || c.Version <= iv)
                {
                    return (RejectReason.NotNewerVersion, null);
                }

                if (installedDate is { } id && c.Date < id)
                {
                    return (RejectReason.OlderDate, null);
                }
            }

            return (null, new DriverOffer(c, usableIds[index], index));
        }
    }

    /// <summary>
    /// Among offers equal in version, date and match: the PC maker's package first (made for this model), then the
    /// Microsoft Update Catalog, then Windows Update. WHY the catalog before Windows Update: Windows Update gives no
    /// download link for drivers, so its offer is fetched from the catalog anyway, at the cost of one more lookup from
    /// the catalog's small per-run budget. A maker's offer is the one with a download of its own.
    /// </summary>
    private static int TiePriority(DriverCandidate candidate) =>
        candidate.Download is not null ? 0
        : candidate.Source == DriverCandidate.WindowsUpdateSourceName ? 2
        : 1;

    /// <summary>
    /// Hardware IDs, then compatible IDs, most specific first. All compatible IDs only when the device has
    /// no working driver: a compatible-ID driver is a generic fallback, never an upgrade over a real one.
    /// WHY compatible IDs down to the installed match: many vendor INFs (Intel chipset and ME, AMD) list
    /// the plain <c>PCI\VEN_x&amp;DEV_y</c>, which Windows reports as a compatible ID. Without it, a newer
    /// version of the very driver that is installed could never match.
    /// </summary>
    public static IReadOnlyList<string> UsableIds(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var ids = new List<string>(device.HardwareIds);
        if (device.Driver is null || device.ProblemCode == ProblemCodes.FailedInstall)
        {
            ids.AddRange(device.CompatibleIds);
        }
        else if (InstalledMatchIndex(device) is { } installed && installed >= device.HardwareIds.Count)
        {
            ids.AddRange(device.CompatibleIds.Take(installed - device.HardwareIds.Count + 1));
        }

        return ids;
    }

    /// <summary>Position of the installed driver's matching ID among all device IDs, or null when unknown.</summary>
    public static int? InstalledMatchIndex(Device device)
    {
        if (device.Driver?.MatchingDeviceId is not { } matched)
        {
            return null;
        }

        int i = IndexOf(device.HardwareIds, matched);
        if (i >= 0)
        {
            return i;
        }

        i = IndexOf(device.CompatibleIds, matched);
        return i >= 0 ? device.HardwareIds.Count + i : null;
    }

    private static int BestMatchIndex(IReadOnlyList<string> deviceIds, IReadOnlyList<string> candidateIds)
    {
        var set = new HashSet<string>(candidateIds, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < deviceIds.Count; i++)
        {
            if (set.Contains(deviceIds[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
