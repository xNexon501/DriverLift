namespace DriverLift.Core.Drivers;

/// <summary>
/// A driver package some source offers, described by the source's own metadata (Stage 2 does not
/// download it). Stage 3 re-validates the real INF before installing.
/// </summary>
public sealed record DriverCandidate
{
    /// <summary>Source name, e.g. "Microsoft Update Catalog".</summary>
    public required string Source { get; init; }

    /// <summary>Source-specific ID (the catalog update GUID).</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    public required DriverVersion Version { get; init; }

    public required DateOnly Date { get; init; }

    public string? Provider { get; init; }

    public string? Manufacturer { get; init; }

    /// <summary>Driver class as the source names it, e.g. "Networking".</summary>
    public string? Class { get; init; }

    /// <summary>INF architecture names (<c>amd64</c>, <c>arm64</c>, ...). Empty means unknown.</summary>
    public IReadOnlyList<string> Architectures { get; init; } = [];

    /// <summary>
    /// Lowest Windows build the package targets. Null when the source's OS description wasn't recognized:
    /// such a candidate is never offered.
    /// </summary>
    public int? MinOsBuild { get; init; }

    /// <summary>Hardware/compatible IDs the package supports.</summary>
    public IReadOnlyList<string> HardwareIds { get; init; } = [];

    /// <summary>Approximate download size in bytes, when known.</summary>
    public long? SizeBytes { get; init; }
}
