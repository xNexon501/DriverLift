using System.Globalization;
using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.History;
using DriverLift.Core.Inf;
using DriverLift.Windows;
using DriverLift.Windows.Trust;

namespace DriverLift.Cli;

/// <summary><c>driverlift history</c> and <c>driverlift rollback &lt;id&gt;</c>.</summary>
internal static class HistoryCommands
{
    /// <summary>
    /// Opens the history file through <see cref="SecureDirectory.Ensure"/> (admin-only, not a link) and loads it.
    /// WHY checked: rollback installs whatever an entry points at, so the file must be one only admins could write.
    /// Prints the problem and returns null when the folder or the file can't be trusted or read.
    /// </summary>
    internal static InstallHistory? LoadHistory(out string path)
    {
        path = "";
        try
        {
            path = Path.Combine(SecureDirectory.Ensure("history").FullName, "history.json");
            return InstallHistory.Load(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: the install history can't be read: {ex.Message}");
            Console.Error.WriteLine("Nothing was changed. Move the file away (or delete it) to start a new history.");
            return null;
        }
    }

    public static int History(string[] options)
    {
        bool json = false;
        foreach (string option in options)
        {
            if (option != "--json")
            {
                Console.Error.WriteLine($"Unknown option: {option}. Run 'driverlift --help' for usage.");
                return 1;
            }

            json = true;
        }

        if (!UpdateCommand.IsElevated())
        {
            // The history lives in a folder only administrators can read (it sits next to the backups).
            Console.Error.WriteLine("Error: 'driverlift history' needs an administrator terminal (Run as administrator).");
            return 4;
        }

        if (LoadHistory(out _) is not { } history)
        {
            return 2;
        }

        if (json)
        {
            Console.WriteLine(history.Serialize());
            return 0;
        }

        if (history.Entries.Count == 0)
        {
            Console.WriteLine("No driver installs yet.");
            return 0;
        }

        foreach (var e in history.Entries)
        {
            string when = e.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            Console.WriteLine($"{e.Id}  {when}  {e.Result}  {e.DeviceName}: {e.Old.Version ?? "no driver"} -> {e.New.Version}");
            if (e.Message is not null)
            {
                Console.WriteLine($"     {e.Message}");
            }
        }

        return 0;
    }

    public static int Rollback(string[] options)
    {
        string? id = null;
        bool yes = false;
        foreach (string option in options)
        {
            if (option == "--yes")
            {
                yes = true;
            }
            else if (!option.StartsWith('-') && id is null)
            {
                id = option;
            }
            else
            {
                Console.Error.WriteLine($"Unknown option: {option}. Run 'driverlift --help' for usage.");
                return 1;
            }
        }

        if (id is null)
        {
            Console.Error.WriteLine("Usage: driverlift rollback <id> [--yes]. 'driverlift history' lists the IDs.");
            return 1;
        }

        if (!UpdateCommand.IsElevated())
        {
            Console.Error.WriteLine("Error: 'driverlift rollback' installs a driver and needs an administrator terminal (Run as administrator).");
            return 4;
        }

        using var runLock = RunLock.TryTake();
        if (runLock is null)
        {
            Console.Error.WriteLine(RunLock.HeldMessage);
            return 2;
        }

        if (LoadHistory(out string historyPath) is not { } history)
        {
            return 2;
        }

        var entry = history.Entries.FirstOrDefault(e => e.Id == id);
        if (entry is not { Result: InstallResult.Installed or InstallResult.RebootRequired })
        {
            Console.Error.WriteLine(entry is null ? $"Error: no history entry '{id}'." : $"Error: entry '{id}' did not install anything ({entry.Result}).");
            return 1;
        }

        if (DriverVersion.ParseOrNull(entry.Old.Version) is not { } oldVersion || entry.Old.InfName is null)
        {
            Console.Error.WriteLine("Error: the device had no driver before this update, so there is nothing to go back to.");
            return 1;
        }

        var platform = TargetPlatform.FromSystemInfo(SystemInfoReader.Read())!;
        string? inf;
        try
        {
            inf = entry.BackupFolder is { } folder ? FindBackupInf(folder, oldVersion) : DriverBackup.DriverStoreInf(entry.Old.InfName);
        }
        catch (Exception ex) when (ex is IOException or InfFormatException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: the old driver can't be found: {ex.Message}");
            return 2;
        }

        if (inf is null)
        {
            Console.Error.WriteLine($"Error: the backup of entry '{id}' has no INF with version {oldVersion}.");
            return 2;
        }

        // The backup is in an admin-only folder, but it is checked like any package: its catalog must be validly
        // signed and cover the INF (the signer is whoever signed the old driver, often the vendor).
        if (Unsigned(inf, platform) is { } problem)
        {
            Console.Error.WriteLine($"Error: the old driver failed its signature check: {problem}");
            return 2;
        }

        Console.WriteLine($"Roll back {entry.DeviceName}: {entry.New.Version} -> {entry.Old.Version} ({Path.GetFileName(inf)})");
        if (!yes && !Confirm())
        {
            Console.WriteLine("Nothing changed.");
            return 0;
        }

        var attempt = DriverInstaller.InstallOnDevice(entry.DeviceInstanceId, inf, oldVersion);
        var after = DeviceScanner.Scan().FirstOrDefault(d => string.Equals(d.InstanceId, entry.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        bool active = DriverVersion.ParseOrNull(after?.Driver?.Version) == oldVersion;
        var (result, message) = attempt.Outcome switch
        {
            InstallOutcome.Installed when active && !attempt.RebootRequired => (InstallResult.RolledBack, (string?)null),
            InstallOutcome.Installed when attempt.RebootRequired => (InstallResult.RolledBack, "restart Windows to finish"),
            InstallOutcome.Installed => (InstallResult.Failed, $"Windows reported success, but the device runs {after?.Driver?.Version ?? "no driver"}"),
            InstallOutcome.NoDevice => (InstallResult.Failed, "the device is not present"),
            _ => (InstallResult.Failed, attempt.Error),
        };

        var rollback = entry with
        {
            Id = history.NewId(DateTimeOffset.Now),
            Time = DateTimeOffset.Now,
            Old = entry.New,
            New = entry.Old,
            BackupFolder = null,
            Source = $"rollback of {entry.Id}",
            Result = result,
            Message = message,
            RestorePoint = null,
        };
        history.Add(rollback).Save(historyPath);

        Console.WriteLine(result == InstallResult.RolledBack
            ? $"Rolled back to {entry.Old.Version}." + (attempt.RebootRequired ? " Restart Windows to finish." : "")
            : $"Rollback FAILED: {message}");
        return result == InstallResult.RolledBack ? 0 : 3;
    }

    /// <summary>The INF in the backup folder whose DriverVer is the old version (exactly one).</summary>
    private static string? FindBackupInf(string folder, DriverVersion version)
    {
        if (DriverBackup.OpenEntry(folder) is not { } dir)
        {
            return null;
        }

        var matches = Directory.EnumerateFiles(dir.FullName, "*.inf")
            .Where(f => DriverInf.Load(f).DriverVersion == version)
            .ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string? Unsigned(string infPath, TargetPlatform platform)
    {
        var inf = PackageInf.Read(Path.GetFileName(infPath), DriverInf.Load(infPath), platform);
        if (inf.CatalogFile is null)
        {
            return "the INF names no catalog file";
        }

        string catalog = Path.Combine(Path.GetDirectoryName(infPath)!, inf.CatalogFile);
        var check = SignatureVerifier.VerifyCatalogMember(catalog, infPath);
        return check.IsTrusted ? null : check.Describe();
    }

    private static bool Confirm()
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("No terminal to ask in; run again with --yes.");
            return false;
        }

        Console.Write("Continue? [y/N] ");
        return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
    }
}
