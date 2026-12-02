using DriverLift.Core.Drivers;

namespace DriverLift.Core.Gpu;

/// <summary>
/// Turns the ranking of Microsoft Update Catalog packages for an Intel GPU into the GPU tab's offer and state. WHY the
/// catalog: Intel documents no source DriverLift may read, and the catalog carries Intel's WHQL graphics drivers as
/// current as Intel's own download pages (checked 2026-12-02). The ranking of the Drivers list decides, so the rules
/// stay the same: never a downgrade, never a less specific match than the installed driver.
/// </summary>
public static class IntelCatalogOffer
{
    /// <summary>
    /// The offer and its state, or null when the catalog has no package that fits the GPU at all (wrong IDs, another
    /// architecture or a newer Windows).
    /// </summary>
    public static (GpuDriverOffer Offer, GpuUpdateState State)? From(DeviceUpdateCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (check.Best is { } best)
        {
            var offer = ToOffer(best.Candidate, best);

            // WHY the GPU rule on top of the ranking: it keeps a driver from another provider (a laptop maker's own
            // package) and tells an install on Windows' basic display driver from an update.
            return (offer, GpuUpdateRule.Evaluate(offer, check.Device, amdReleaseVersion: null));
        }

        // The newest package the ranking refused against the installed driver, to say what the catalog has.
        var newest = check.Rejected
            .Where(r => r.Reason is RejectReason.NotNewerVersion or RejectReason.OlderDate or RejectReason.LessSpecificMatch)
            .OrderByDescending(r => r.Candidate.Version)
            .ThenByDescending(r => r.Candidate.Date)
            .FirstOrDefault();
        if (newest is null)
        {
            return null;
        }

        var shown = ToOffer(newest.Candidate, package: null);

        // WHY "newer" as well: the ranking checks the match before the version, so an older generic package is refused
        // as a less specific match too; for that one the card is simply up to date.
        bool newer = DriverVersion.ParseOrNull(check.Device.Driver?.Version) is { } installed && newest.Candidate.Version > installed;
        var state = GpuUpdateRule.Evaluate(shown, check.Device, amdReleaseVersion: null) switch
        {
            GpuUpdateState.NoVendorDriver => GpuUpdateState.NoVendorDriver,
            _ when newest.Reason == RejectReason.LessSpecificMatch && newer => GpuUpdateState.CardSpecificDriver,
            _ => GpuUpdateState.UpToDate,
        };
        return (shown, state);
    }

    /// <param name="package">The package to install; null for one that is only shown.</param>
    private static GpuDriverOffer ToOffer(DriverCandidate candidate, DriverOffer? package) => new()
    {
        Vendor = GpuVendor.Intel,
        Channel = GpuChannel.Whql,
        Title = candidate.Title,
        Version = candidate.Version.ToString(),
        Date = candidate.Date,
        Package = package,
        SizeBytes = candidate.SizeBytes,
        IsWhql = true,
    };
}
