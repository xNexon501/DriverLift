namespace DriverLift.Cli;

/// <summary>
/// Runs the handler on the reporting thread, in order. WHY not <see cref="Progress{T}"/>: it posts each report to the
/// thread pool, so console lines could come out of order or after the command has already printed its result.
/// </summary>
internal sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
