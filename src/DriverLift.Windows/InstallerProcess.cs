using System.Diagnostics;

namespace DriverLift.Windows;

/// <summary>How a vendor installer run ended.</summary>
/// <param name="ExitCode">Null when it was still running at the timeout.</param>
public sealed record InstallerRun(int? ExitCode, TimeSpan Duration)
{
    public bool TimedOut => ExitCode is null;
}

/// <summary>Runs a verified vendor installer (an elevated child process) and waits for it.</summary>
public static class InstallerProcess
{
    /// <summary>
    /// Starts <paramref name="exePath"/> with <paramref name="arguments"/> and waits up to <paramref name="timeout"/>.
    /// <para>
    /// WHY <c>ArgumentList</c> and no shell: every argument reaches the installer as one argument, quoted by .NET,
    /// and nothing in a path can become a command. WHY <c>TEMP</c>/<c>TMP</c> point at <paramref name="tempDirectory"/>:
    /// installers write temporary files there and may run them with our (elevated) rights; the user's own temp folder
    /// is writable by every process of that user, so a non-elevated process could swap a file in between.
    /// <paramref name="tempDirectory"/> must be admin-only. (Seen in a VM: NVIDIA writes its logs and temp files there
    /// but unpacks itself into a random folder under <c>C:\Windows\Temp</c>, which standard users can't list.)
    /// </para>
    /// <para>
    /// WHY no kill at the timeout and no cancellation: an installer stopped halfway can leave the GPU without a
    /// working driver. The caller reports a timeout and leaves the process running.
    /// </para>
    /// </summary>
    public static async Task<InstallerRun> RunAsync(string exePath, IReadOnlyList<string> arguments, string tempDirectory, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        using var process = Start(exePath, arguments, tempDirectory);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            return new InstallerRun(null, clock.Elapsed);
        }

        return new InstallerRun(process.ExitCode, clock.Elapsed);
    }

    /// <summary>
    /// <see cref="RunAsync"/>, waiting on the calling thread, for a vendor EXE that only unpacks into a throwaway folder.
    /// Same rules (no shell, <c>TEMP</c> redirected), except that at the timeout the process and its children are
    /// killed. WHY: stopping an unpacker halfway harms nothing, while one left running elevated would keep writing into
    /// a work folder that is about to be deleted, and outlive DriverLift.
    /// </summary>
    public static InstallerRun RunUnpacker(string exePath, IReadOnlyList<string> arguments, string tempDirectory, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        using var process = Start(exePath, arguments, tempDirectory);
        if (process.WaitForExit(timeout))
        {
            return new InstallerRun(process.ExitCode, clock.Elapsed);
        }

        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
            // Already gone, or a child couldn't be stopped: the caller reports the timeout either way.
        }

        return new InstallerRun(null, clock.Elapsed);
    }

    private static Process Start(string exePath, IReadOnlyList<string> arguments, string tempDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentException.ThrowIfNullOrEmpty(tempDirectory);
        if (!Path.IsPathFullyQualified(exePath) || !Path.IsPathFullyQualified(tempDirectory))
        {
            throw new ArgumentException("The installer and its temp folder need full paths.");
        }

        var start = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            CreateNoWindow = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["TEMP"] = tempDirectory;
        start.Environment["TMP"] = tempDirectory;
        return Process.Start(start) ?? throw new InvalidOperationException($"{exePath} did not start.");
    }
}
