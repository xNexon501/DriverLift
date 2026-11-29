using DriverLift.Windows;

namespace DriverLift.Engine;

/// <summary>
/// The machine-wide lock every run that installs drivers or writes the history takes (update, rollback, from the
/// CLI or the app). WHY: two runs would install at the same time, double the catalog request rate, and each would
/// save its own copy of the history over the other's.
/// </summary>
public static class RunLock
{
    /// <summary>
    /// An exclusively opened lock file in the admin-only work folder, or null when another run holds it.
    /// A lock file and not a Mutex: a Mutex must be released by the thread that took it, and a run continues on
    /// other threads after each await.
    /// </summary>
    public static FileStream? TryTake()
    {
        string path = Path.Combine(SecureDirectory.Ensure("work").FullName, "update.lock");
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            return null;
        }
    }
}
