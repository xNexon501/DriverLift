using DriverLift.Core.Settings;
using DriverLift.Windows;

namespace DriverLift.Engine;

/// <summary>
/// The settings on disk, shared by the app and the CLI, in an admin-only folder (<see cref="SecureDirectory"/>).
/// WHY not the user's profile: the storage option widens what an update installs, so a process without admin
/// rights must not be able to switch it on.
/// </summary>
public static class SettingsFile
{
    private const string FileName = "settings.json";

    /// <summary>
    /// The saved settings, or the defaults with <paramref name="error"/> set when the folder can't be opened
    /// (not elevated, or not a folder only admins can change) or the file can't be read.
    /// </summary>
    public static AppSettings Load(out string? error)
    {
        error = null;
        try
        {
            return AppSettings.Load(Path());
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return AppSettings.Default;
        }
    }

    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder can't be trusted or the process isn't elevated.</exception>
    public static void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Save(Path());
    }

    private static string Path() => System.IO.Path.Combine(SecureDirectory.Ensure("settings").FullName, FileName);
}
