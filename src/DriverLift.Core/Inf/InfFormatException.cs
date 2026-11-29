namespace DriverLift.Core.Inf;

/// <summary>The file is not a well-formed INF (or breaks a safety limit).</summary>
public sealed class InfFormatException : Exception
{
    public InfFormatException()
    {
    }

    public InfFormatException(string message)
        : base(message)
    {
    }

    public InfFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
