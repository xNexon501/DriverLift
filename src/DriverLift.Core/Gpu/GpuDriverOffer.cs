namespace DriverLift.Core.Gpu;

public enum GpuChannel
{
    /// <summary>NVIDIA Game Ready driver.</summary>
    GameReady,

    /// <summary>NVIDIA Studio driver.</summary>
    Studio,

    /// <summary>AMD WHQL driver ("Recommended" on AMD's website).</summary>
    Recommended,

    /// <summary>AMD preview driver ("Optional" on AMD's website), not WHQL.</summary>
    Optional,
}

/// <summary>
/// A full graphics driver package (the vendor's own installer) that a vendor offers for one GPU. Nothing is downloaded
/// to build it; the installer's signature is checked after the download.
/// </summary>
public sealed record GpuDriverOffer
{
    public required GpuVendor Vendor { get; init; }

    public required GpuChannel Channel { get; init; }

    /// <summary>The vendor's name for the package, e.g. "GeForce Game Ready Driver".</summary>
    public required string Title { get; init; }

    /// <summary>The version as the vendor shows it, e.g. <c>621.40</c> or <c>26.11.2</c>.</summary>
    public required string Version { get; init; }

    /// <summary>AMD only: the internal build, see <see cref="AmdRelease"/>. It decides whether the offer is newer.</summary>
    public string? InternalBuild { get; init; }

    public required DateOnly Date { get; init; }

    public required Uri DownloadUrl { get; init; }

    /// <summary>Approximate size of the installer in bytes, when the vendor says.</summary>
    public long? SizeBytes { get; init; }

    public Uri? ReleaseNotesUrl { get; init; }

    public bool IsWhql { get; init; }

    /// <summary>Title with the version, e.g. "AMD Software: Adrenalin Edition 26.11.2"; also the source of its history entries.</summary>
    public string Name => Title.Contains(Version, StringComparison.Ordinal) ? Title : $"{Title} {Version}";
}
