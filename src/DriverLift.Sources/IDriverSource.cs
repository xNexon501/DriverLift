using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Sources;

/// <summary>
/// An official driver source (Microsoft or the hardware vendor, never a third-party driver pack). Returns what it offers for a device; deciding whether
/// an offer is a safe update is <see cref="DriverRanker"/>'s job, not the source's.
/// </summary>
public interface IDriverSource
{
    string Name { get; }

    /// <exception cref="SourceException">The source is unreachable or its responses can't be parsed.</exception>
    Task<IReadOnlyList<DriverCandidate>> FindCandidatesAsync(Device device, TargetPlatform platform, CancellationToken cancellationToken);
}

/// <summary>A source failed: network error, unexpected response, or a format change on the source's side.</summary>
public class SourceException : Exception
{
    public SourceException()
    {
    }

    public SourceException(string message)
        : base(message)
    {
    }

    public SourceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The source's request budget for now is used up, or it asked to back off. The device was not checked; it says
/// nothing about whether an update exists.
/// </summary>
public sealed class SourceQuotaException : SourceException
{
    public SourceQuotaException()
    {
    }

    public SourceQuotaException(string message)
        : base(message)
    {
    }

    public SourceQuotaException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
