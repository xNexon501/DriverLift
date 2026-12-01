using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Core.DriverPackages;

/// <summary>The INF to install from a verified package, and the offer as the INF itself describes it.</summary>
public sealed record PackageChoice(PackageInf Inf, DriverOffer Offer);

/// <summary>
/// Decides, from the package's own INFs, whether a downloaded package may be installed on a device. The source only
/// proposed it; this re-runs every rule on what the signed INF says, against the device as scanned right before the
/// install. Signatures and catalog membership are checked separately (Windows project); this is pure logic.
/// </summary>
public static class PackageCheck
{
    /// <summary>
    /// The one INF that lists <paramref name="offer"/>'s matched ID for this platform, has the offered version, names
    /// a catalog that is in the package, lists only files that are in the package, and still passes the ranker as an
    /// update on the same ID. Null with a reason otherwise.
    /// </summary>
    /// <param name="packageFiles">Every file of the extracted package, relative to its folder.</param>
    public static PackageChoice? Choose(
        IReadOnlyList<PackageInf> infs,
        IReadOnlyCollection<string> packageFiles,
        Device device,
        DriverOffer offer,
        TargetPlatform platform,
        out string? reason)
    {
        ArgumentNullException.ThrowIfNull(infs);
        ArgumentNullException.ThrowIfNull(packageFiles);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(platform);

        var files = new HashSet<string>(packageFiles.Select(f => f.Replace('/', '\\')), StringComparer.OrdinalIgnoreCase);
        var listing = infs.Where(i => i.HardwareIds.Contains(offer.MatchedId, StringComparer.OrdinalIgnoreCase)).ToList();
        if (listing.Count == 0)
        {
            reason = $"no INF in the package lists {offer.MatchedId} for this system";
            return null;
        }

        if (listing.Count > 1)
        {
            // WHY refuse instead of picking one: Windows would rank them itself, and guessing which one it takes
            // could install something other than what was checked.
            reason = $"{listing.Count} INFs in the package list {offer.MatchedId}";
            return null;
        }

        var inf = listing[0];
        reason = Problem(inf, files, device, offer, platform, out var recheck);
        return reason is null ? new PackageChoice(inf, recheck!) : null;
    }

    /// <summary>
    /// For a vendor package that comes without a per-device offer (a GPU vendor's installer holds one display INF for
    /// hundreds of cards): the one INF that the ranker accepts as an update for the device, described by the INF
    /// itself, with the same package rules as <see cref="Choose"/>. Null with a reason otherwise.
    /// </summary>
    /// <param name="template">Source, ID and title for the offer; version, date, provider and IDs come from the INF.</param>
    /// <param name="notAnUpdate">
    /// True when the package has nothing for the device as it is now (no INF lists it, or the ranker rejects every INF
    /// that does); false when null comes from a problem with the package itself.
    /// </param>
    public static PackageChoice? ChooseUpdate(
        IReadOnlyList<PackageInf> infs,
        IReadOnlyCollection<string> packageFiles,
        Device device,
        DriverCandidate template,
        TargetPlatform platform,
        out string? reason,
        out bool notAnUpdate)
    {
        ArgumentNullException.ThrowIfNull(infs);
        ArgumentNullException.ThrowIfNull(packageFiles);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(platform);

        notAnUpdate = false;
        var updates = new List<(PackageInf Inf, DriverOffer Offer)>();
        RejectedCandidate? rejected = null;
        foreach (var inf in infs.Where(i => i.Inf.HasValidSignature))
        {
            if (inf.AsCandidate(template, platform) is not { } candidate)
            {
                continue;
            }

            var check = DriverRanker.Check(device, platform, [candidate]);
            if (check.Best is { } best)
            {
                updates.Add((inf, best));
            }
            else if (check.Rejected.FirstOrDefault(r => r.Reason != RejectReason.NoIdMatch) is { } why)
            {
                rejected ??= why;
            }
        }

        if (updates.Count == 0)
        {
            reason = rejected is null
                ? "no INF in the package lists this device for this system"
                : $"the package's driver {rejected.Candidate.Version} is not an update for this device ({rejected.Reason})";
            notAnUpdate = true;
            return null;
        }

        if (updates.Count > 1)
        {
            // WHY refuse: same as in Choose, Windows would pick between them by its own ranking.
            reason = $"{updates.Count} INFs in the package are an update for this device";
            return null;
        }

        var (chosen, offer) = updates[0];
        var files = new HashSet<string>(packageFiles.Select(f => f.Replace('/', '\\')), StringComparer.OrdinalIgnoreCase);
        reason = Problem(chosen, files, device, offer, platform, out var recheck);
        return reason is null ? new PackageChoice(chosen, recheck!) : null;
    }

    private static string? Problem(PackageInf inf, HashSet<string> files, Device device, DriverOffer offer, TargetPlatform platform, out DriverOffer? recheck)
    {
        recheck = null;
        if (!inf.Inf.HasValidSignature)
        {
            return $"{inf.RelativePath} is not a Windows NT INF";
        }

        if (inf.Inf.DriverVersion != offer.Candidate.Version)
        {
            return $"{inf.RelativePath} has version {inf.Inf.DriverVersion?.ToString() ?? "none"}, the source offered {offer.Candidate.Version}";
        }

        if (inf.CatalogFile is null)
        {
            return $"{inf.RelativePath} names no catalog file, so it can't be signed";
        }

        if (!files.Contains(inf.CatalogFile))
        {
            return $"catalog {inf.CatalogFile} named by {inf.RelativePath} is not in the package";
        }

        if (inf.SourceFiles.FirstOrDefault(f => !files.Contains(f)) is { } missing)
        {
            return $"{missing} listed by {inf.RelativePath} is not in the package";
        }

        if (inf.AsCandidate(offer.Candidate, platform) is not { } candidate)
        {
            return $"{inf.RelativePath} has no readable DriverVer";
        }

        var check = DriverRanker.Check(device, platform, [candidate]);
        if (check.Best is not { } best)
        {
            var why = check.Rejected.Count > 0 ? check.Rejected[0].Reason.ToString() : check.Status.ToString();
            return $"{inf.RelativePath} is not an update for this device any more ({why})";
        }

        if (!string.Equals(best.MatchedId, offer.MatchedId, StringComparison.OrdinalIgnoreCase))
        {
            return $"{inf.RelativePath} matches the device on {best.MatchedId}, not on {offer.MatchedId} as checked";
        }

        recheck = best;
        return null;
    }
}
