using DriverLift.Core.Hardware;

namespace DriverLift.Core.Drivers;

public enum UpdateStatus
{
    /// <summary>A newer matching driver was found.</summary>
    UpdateAvailable,

    /// <summary>Matching drivers exist, but none is newer than the installed one.</summary>
    UpToDate,

    /// <summary>No source offered a driver for this device.</summary>
    NotFound,
}

public enum RejectReason
{
    /// <summary>None of the candidate's IDs equals one of the device's usable IDs.</summary>
    NoIdMatch,

    WrongArchitecture,

    /// <summary>The OS description wasn't recognized, or the package needs a newer Windows build.</summary>
    UnsupportedOs,

    /// <summary>Version not higher than the installed one.</summary>
    NotNewerVersion,

    /// <summary>Higher version but an older date than the installed driver.</summary>
    OlderDate,

    /// <summary>Matches a less specific ID than the installed driver (would replace an OEM/specific driver with a generic one).</summary>
    LessSpecificMatch,
}

/// <summary>A candidate that passed every rule.</summary>
/// <param name="MatchedId">The device ID the candidate matched on.</param>
/// <param name="MatchIndex">Position of <paramref name="MatchedId"/> in the device's IDs (hardware IDs, then compatible IDs). Lower is more specific.</param>
public sealed record DriverOffer(DriverCandidate Candidate, string MatchedId, int MatchIndex);

public sealed record RejectedCandidate(DriverCandidate Candidate, RejectReason Reason);

/// <summary>Outcome of checking one device against all candidates.</summary>
/// <param name="ManualOnly">Boot-critical class: shown, but never selected for automatic install.</param>
public sealed record DeviceUpdateCheck(
    Device Device,
    UpdateStatus Status,
    DriverOffer? Best,
    bool ManualOnly,
    IReadOnlyList<RejectedCandidate> Rejected);
