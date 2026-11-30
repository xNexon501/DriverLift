using System.Diagnostics;
using DriverLift.Core.Drivers;
using DriverLift.Core.Gpu;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;
using DriverLift.Sources.Download;
using DriverLift.Sources.Gpu;
using DriverLift.Windows;
using DriverLift.Windows.Trust;

namespace DriverLift.Engine;

/// <summary>The vendor installer is running; it can't be stopped from here.</summary>
public sealed record GpuInstallStarted(Device Device, string Version) : UpdateEvent;

/// <summary>
/// Updates one GPU with its vendor's full installer: downloads it into an admin-only work folder, checks its signature
/// and version, begins a restore point, backs up the current display driver, runs the installer silently and records
/// the result. Needs an elevated process, <see cref="RestorePoint.InitializeComSecurity"/> called before any COM use,
/// and the <see cref="RunLock"/> held by the caller.
/// </summary>
public static class GpuUpdater
{
    /// <summary>
    /// WHY 60 minutes: a vendor package installs a driver, audio drivers and its control panel software; on a slow
    /// disk that takes a while. Past this the run stops waiting, but the installer is left running (see
    /// <see cref="InstallerProcess"/>).
    /// </summary>
    public static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(60);

    /// <summary>History message when the installer was still running at the timeout.</summary>
    public const string TimedOutReason = "the installer did not finish within 60 minutes and may still be running; check the GPU driver before running it again";

    public static async Task<UpdateOutcome> RunAsync(GpuCheck check, HistoryFile history, UpdateOptions options, IProgress<UpdateEvent>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(options);
        if (!check.HasUpdate || check.Channel is not { } channel)
        {
            throw new ArgumentException("The check offers no update.", nameof(check));
        }

        var offer = check.Offer!;
        var device = check.Gpu.Device;
        var run = SecureDirectory.CreateUnique("work");
        var entries = new List<HistoryEntry>();
        bool keepFolder = false;

        UpdateOutcome Finish(Device on, InstallResult result, string? message, RestorePointHandle? point, UpdateStop stop = UpdateStop.Completed, string? backup = null, string? id = null, Device? after = null, RestorePointStep? step = null)
        {
            var entry = Entry(history, on, offer, result, message, point, backup, id, after);
            history.Add(entry);
            entries.Add(entry);
            progress?.Report(new EntryRecorded(0, entry));
            return new UpdateOutcome(entries, stop, step?.Result, step?.Error);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var firstVerified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var restore = RunRestorePoint.BeginAsync(options, "graphics driver update", firstVerified.Task, progress, stop.Token);
        try
        {
            string installer;
            try
            {
                progress?.Report(new DownloadStarted(0, 1, device));
                using var downloader = GpuInstallerDownload.CreateDownloader(offer.Vendor);
                var bytes = progress is null ? null : new Updater.InlineProgress<DownloadProgress>(p => progress.Report(new DownloadProgressed(0, p)));
                installer = await downloader.DownloadAsync(GpuInstallerDownload.For(offer), run.FullName, ct, bytes).ConfigureAwait(false);
                progress?.Report(new DownloadFinished(0));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Finish(device, InstallResult.Failed, Updater.CancelledReason, null, UpdateStop.Cancelled);
            }
            catch (Exception ex)
            {
                return Finish(device, InstallResult.Failed, ex is OperationCanceledException ? "the download timed out" : ex.Message, null);
            }

            progress?.Report(new VerifyStarted(0));

            // WHY hold the file open (others may read, nobody may write or delete) from the check until the installer
            // has finished: the file that runs is the file that was checked.
            using var pin = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (Verify(installer, offer, check.Gpu, channel) is { } problem)
                {
                    return Finish(problem.Device, InstallResult.Failed, problem.Message, null);
                }

                device = Fresh(check.Gpu)?.Device ?? device;
            }
            catch (Exception ex)
            {
                // WHY every exception: like the driver updater, a failed check ends in a history entry, not a crash.
                return Finish(device, InstallResult.Failed, ex.Message, null);
            }

            firstVerified.TrySetResult();

            RestorePointStep step;
            try
            {
                step = await restore.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return Finish(device, InstallResult.Failed, Updater.CancelledReason, null, UpdateStop.Cancelled);
            }

            if (step.Stop is { } stopped)
            {
                return stopped == UpdateStop.Cancelled
                    ? Finish(device, InstallResult.Failed, Updater.CancelledReason, null, UpdateStop.Cancelled)
                    : Finish(device, InstallResult.Failed, Updater.NoRestorePointReason, null, UpdateStop.NoRestorePoint, step: step);
            }

            var point = step.Handle;
            if (ct.IsCancellationRequested)
            {
                return Finish(device, InstallResult.Failed, Updater.CancelledReason, point, UpdateStop.Cancelled);
            }

            // WHY held until the installer has finished: it keeps the folder AMD unpacks into from being swapped.
            AmdInstallerFolder? amdFolder = null;
            if (offer.Vendor == GpuVendor.Amd)
            {
                try
                {
                    amdFolder = AmdInstallerFolder.Secure();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Finish(device, InstallResult.Failed, $"not installed: {ex.Message}", point);
                }
            }

            using var holdAmdFolder = amdFolder;

            string entryId = history.Current.NewId(DateTimeOffset.Now);
            string? backup;
            try
            {
                backup = DriverBackup.Backup(device, entryId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return Finish(device, InstallResult.Failed, $"backup failed, not installed: {ex.Message}", point);
            }

            progress?.Report(new GpuInstallStarted(device, offer.Version));
            InstallerRun ran;
            try
            {
                string temp = Directory.CreateDirectory(Path.Combine(run.FullName, "temp")).FullName;
                ran = await InstallerProcess.RunAsync(installer, GpuInstaller.Arguments(offer.Vendor), temp, InstallTimeout).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // WHY every exception, with the backup in the entry: the installer may have started (or been blocked
                // by security software); either way the run must end in a history entry that keeps the way back.
                return Finish(device, InstallResult.Failed, $"the installer could not be run: {ex.Message}", point, backup: backup, id: entryId);
            }

            Device? after;
            try
            {
                after = Fresh(check.Gpu)?.Device;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                keepFolder = ran.TimedOut;
                return Finish(device, InstallResult.Failed, $"the graphics card could not be checked after the install: {ex.Message}", point, backup: backup, id: entryId);
            }

            if (ran.TimedOut)
            {
                // WHY keep the folder: the installer may still be using it.
                keepFolder = true;
                return Finish(device, InstallResult.Failed, TimedOutReason, point, backup: backup, id: entryId, after: after);
            }

            var report = GpuInstaller.Interpret(offer.Vendor, ran.ExitCode!.Value);
            var decided = GpuInstaller.Decide(
                report,
                DriverVersion.ParseOrNull(device.Driver?.Version),
                DriverVersion.ParseOrNull(after?.Driver?.Version),
                after is not null && DeviceRestart.Needed(after));
            var result = decided.Status switch
            {
                GpuInstallStatus.Installed => InstallResult.Installed,
                GpuInstallStatus.RebootRequired => InstallResult.RebootRequired,
                _ => InstallResult.Failed,
            };
            string? message = decided.Status == GpuInstallStatus.RebootRequired ? decided.Message ?? "restart Windows to finish" : decided.Message;
            return Finish(device, result, message, point, backup: backup, id: entryId, after: after);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if (!await RunRestorePoint.EndAsync(restore).ConfigureAwait(false))
            {
                progress?.Report(new RestorePointNotClosed());
            }

            if (!keepFolder)
            {
                try
                {
                    Directory.Delete(run.FullName, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    progress?.Report(new WorkFolderNotDeleted(run.FullName, ex.Message));
                }
            }
        }
    }

    private sealed record VerifyProblem(string Message, Device Device);

    /// <summary>Null when the installer may run on the GPU as it is now; otherwise why not.</summary>
    private static VerifyProblem? Verify(string installer, GpuDriverOffer offer, GpuDevice gpu, GpuChannel channel)
    {
        var signature = SignatureVerifier.VerifyFile(installer);
        if (!signature.IsTrusted)
        {
            return new($"the installer's signature is {signature.Describe()}", gpu.Device);
        }

        var signer = offer.Vendor == GpuVendor.Nvidia ? ExpectedSigner.Nvidia : ExpectedSigner.Amd;
        if (signer.Mismatch(signature.Chain) is { } mismatch)
        {
            return new($"the installer is not signed by {offer.Vendor}: {mismatch}", gpu.Device);
        }

        string? fileVersion = FileVersionInfo.GetVersionInfo(installer).FileVersion;
        if (GpuInstaller.InstallerVersionMatches(offer.Vendor, fileVersion, offer.Version) is false)
        {
            return new($"the installer is version {fileVersion ?? "(none)"}, not the offered {offer.Version}", gpu.Device);
        }

        // WHY again: the driver may have changed since the check (another tool, Windows Update), and the offer must
        // still be an update for the GPU as it is now.
        if (Fresh(gpu) is not { } now)
        {
            return new("the graphics card is no longer present", gpu.Device);
        }

        var state = GpuChecker.Evaluate(now, channel, offer).State;
        return state == GpuUpdateState.UpdateAvailable
            ? null
            : new($"the package is no longer an update for the graphics card ({state})", now.Device);
    }

    /// <summary>The GPU as a fresh scan sees it, or null when it is gone.</summary>
    private static GpuDevice? Fresh(GpuDevice gpu) =>
        GpuDevices.Find(DeviceScanner.Scan()).FirstOrDefault(g => string.Equals(g.Device.InstanceId, gpu.Device.InstanceId, StringComparison.OrdinalIgnoreCase));

    /// <param name="after">The device after the install; its driver is the entry's new driver when it changed.</param>
    private static HistoryEntry Entry(
        HistoryFile history,
        Device device,
        GpuDriverOffer offer,
        InstallResult result,
        string? message,
        RestorePointHandle? point,
        string? backup,
        string? id,
        Device? after)
    {
        var old = device.Driver;

        // WHY the device's own version when it changed: rollback compares the device's driver with the entry's new
        // version, and Windows knows the driver by its 4-part version, not by the vendor's release name. A driver
        // that becomes active only after the restart has no version yet (rollback then accepts any newer driver);
        // the vendor's release stays in the entry's source either way.
        var newDriver = after?.Driver is { } now && now.Version != old?.Version
            ? new HistoryDriver(now.Version, now.Date, now.Provider, now.InfPath)
            : result == InstallResult.RebootRequired
                ? new HistoryDriver(null, null, null, null)
                : new HistoryDriver(offer.Version, offer.Date, null, null);
        return new HistoryEntry(
            id ?? history.Current.NewId(DateTimeOffset.Now),
            DateTimeOffset.Now,
            device.InstanceId,
            device.DisplayName,
            device.HardwareIds.Count > 0 ? device.HardwareIds[0] : device.InstanceId,
            new HistoryDriver(old?.Version, old?.Date, old?.Provider, old?.InfPath),
            newDriver,
            backup,
            offer.Title.Contains(offer.Version, StringComparison.Ordinal) ? offer.Title : $"{offer.Title} {offer.Version}",
            result,
            message,
            point?.SequenceNumber);
    }
}
