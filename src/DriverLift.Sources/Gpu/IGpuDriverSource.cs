using DriverLift.Core.Gpu;

namespace DriverLift.Sources.Gpu;

/// <summary>
/// A GPU vendor's own driver package source. Unlike <see cref="IDriverSource"/> it offers the vendor's full installer
/// (driver plus control panel software), not an INF package. Whether the offer is an update is
/// <see cref="GpuUpdateRule"/>'s job, not the source's.
/// </summary>
public interface IGpuDriverSource
{
    GpuVendor Vendor { get; }

    /// <summary>The newest package for <paramref name="gpu"/> on <paramref name="channel"/>, or null when the vendor has none.</summary>
    /// <exception cref="SourceException">The vendor is unreachable or its answer can't be read.</exception>
    /// <exception cref="ArgumentException">The GPU is from another vendor, or the channel isn't one of this vendor's.</exception>
    Task<GpuDriverOffer?> FindOfferAsync(PciDeviceId gpu, GpuChannel channel, CancellationToken cancellationToken);
}
