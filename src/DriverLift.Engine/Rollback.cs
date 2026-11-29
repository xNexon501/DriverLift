using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.History;
using DriverLift.Core.Inf;
using DriverLift.Windows;
using DriverLift.Windows.Trust;

namespace DriverLift.Engine;

/// <summary>A checked rollback, ready to install after the user confirms.</summary>
public sealed record RollbackPlan(HistoryEntry Entry, string InfPath, DriverVersion OldVersion);

/// <param name="InvalidRequest">The entry doesn't exist or can't be rolled back (as opposed to a backup that failed a check).</param>
public sealed record RollbackProblem(string Message, bool InvalidRequest);

public sealed record RollbackOutcome(HistoryEntry Entry, bool RebootRequired)
{
    public bool Succeeded => Entry.Result == InstallResult.RolledBack;
}

/// <summary>
/// Puts back the driver an update replaced, on that one device only. The only place an older version is installed
/// on purpose. Needs an elevated process and the <see cref="RunLock"/> held by the caller.
/// </summary>
public static class Rollback
{
    /// <summary>Which entries can be rolled back: ones that installed a driver over an older one.</summary>
    public static bool CanRollBack(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry is { Result: InstallResult.Installed or InstallResult.RebootRequired, Old.InfName: not null }
            && DriverVersion.ParseOrNull(entry.Old.Version) is not null;
    }

    public static RollbackPlan? Prepare(InstallHistory history, string id, out RollbackProblem? problem)
    {
        ArgumentNullException.ThrowIfNull(history);
        problem = null;
        var entry = history.Entries.FirstOrDefault(e => e.Id == id);
        if (entry is not { Result: InstallResult.Installed or InstallResult.RebootRequired })
        {
            problem = new RollbackProblem(entry is null ? $"no history entry '{id}'." : $"entry '{id}' did not install anything ({entry.Result}).", true);
            return null;
        }

        if (DriverVersion.ParseOrNull(entry.Old.Version) is not { } oldVersion || entry.Old.InfName is null)
        {
            problem = new RollbackProblem("the device had no driver before this update, so there is nothing to go back to.", true);
            return null;
        }

        var platform = TargetPlatform.FromSystemInfo(SystemInfoReader.Read())!;
        string? inf;
        try
        {
            inf = entry.BackupFolder is { } folder ? FindBackupInf(folder, oldVersion) : DriverBackup.DriverStoreInf(entry.Old.InfName);
        }
        catch (Exception ex) when (ex is IOException or InfFormatException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            problem = new RollbackProblem($"the old driver can't be found: {ex.Message}", false);
            return null;
        }

        if (inf is null)
        {
            problem = new RollbackProblem($"the backup of entry '{id}' has no INF with version {oldVersion}.", false);
            return null;
        }

        // The backup is in an admin-only folder, but it is checked like any package: its catalog must be validly
        // signed and cover the INF (the signer is whoever signed the old driver, often the vendor).
        if (Unsigned(inf, platform) is { } unsigned)
        {
            problem = new RollbackProblem($"the old driver failed its signature check: {unsigned}", false);
            return null;
        }

        return new RollbackPlan(entry, inf, oldVersion);
    }

    public static RollbackOutcome Run(RollbackPlan plan, HistoryFile history)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(history);
        var entry = plan.Entry;
        var attempt = DriverInstaller.InstallOnDevice(entry.DeviceInstanceId, plan.InfPath, plan.OldVersion);
        var after = DeviceScanner.Scan().FirstOrDefault(d => string.Equals(d.InstanceId, entry.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        bool active = DriverVersion.ParseOrNull(after?.Driver?.Version) == plan.OldVersion;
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
            Id = history.Current.NewId(DateTimeOffset.Now),
            Time = DateTimeOffset.Now,
            Old = entry.New,
            New = entry.Old,
            BackupFolder = null,
            Source = $"rollback of {entry.Id}",
            Result = result,
            Message = message,
            RestorePoint = null,
        };
        history.Add(rollback);
        return new RollbackOutcome(rollback, attempt.RebootRequired);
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
}
