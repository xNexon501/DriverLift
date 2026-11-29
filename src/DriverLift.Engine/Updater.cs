using System.Globalization;
using DriverLift.Core;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;
using DriverLift.Core.Inf;
using DriverLift.Sources;
using DriverLift.Sources.Download;
using DriverLift.Sources.MicrosoftCatalog;
using DriverLift.Sources.WindowsUpdate;
using DriverLift.Windows;
using DriverLift.Windows.Trust;

namespace DriverLift.Engine;

/// <summary>Progress of an update run.</summary>
public abstract record UpdateEvent;

public sealed record DownloadStarted(int Index, int Count, Device Device) : UpdateEvent;

public sealed record RestorePointStarted : UpdateEvent;

/// <summary>Windows kept an existing restore point (at most one per 24 hours); it is from before the run, so it covers it.</summary>
public sealed record RestorePointReused(RestorePointHandle Point) : UpdateEvent;

public sealed record RestorePointNotClosed : UpdateEvent;

public sealed record InstallStarted(int Index, int Count, Device Device, DriverVersion Version) : UpdateEvent;

/// <summary>A history entry was saved: one per planned item, whatever happened to it.</summary>
public sealed record EntryRecorded(HistoryEntry Entry) : UpdateEvent;

public sealed record WorkFolderNotDeleted(string Path, string Error) : UpdateEvent;

public enum UpdateStop
{
    Completed,

    /// <summary>No restore point could be created, so nothing was installed.</summary>
    NoRestorePoint,

    /// <summary>Cancelled between installs; the rest is recorded as not installed.</summary>
    Cancelled,
}

/// <param name="Entries">This run's history entries, in order.</param>
/// <param name="RestorePointResult">Set when <see cref="UpdateStop.NoRestorePoint"/>.</param>
public sealed record UpdateOutcome(
    IReadOnlyList<HistoryEntry> Entries,
    UpdateStop Stop,
    RestorePointResult? RestorePointResult = null,
    string? RestorePointError = null)
{
    public bool AllSucceeded => Entries.All(e => e.Result is InstallResult.Installed or InstallResult.RebootRequired or InstallResult.KeptCurrent);
}

/// <summary>
/// Downloads and verifies every planned package, creates one restore point, then installs one package at a time
/// (backup first, history entry after each). Needs an elevated process, <see cref="RestorePoint.InitializeComSecurity"/>
/// called before any COM use, and the <see cref="RunLock"/> held by the caller.
/// </summary>
public static class Updater
{
    /// <summary>A planned update after download and verification (or why it can't be installed).</summary>
    private sealed record Prepared(DeviceUpdateCheck Check, VerifiedPackage? Package, string Source, string? Error);

    /// <exception cref="OperationCanceledException">Cancelled while downloading; nothing was installed.</exception>
    public static async Task<UpdateOutcome> RunAsync(
        IReadOnlyList<DeviceUpdateCheck> plan,
        TargetPlatform platform,
        HistoryFile history,
        bool skipRestorePoint,
        IProgress<UpdateEvent>? progress,
        Action<string>? log,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(history);
        var run = SecureDirectory.CreateUnique("work");
        try
        {
            var prepared = await PrepareAsync(plan, platform, run.FullName, progress, log, ct).ConfigureAwait(false);
            return Install(prepared, history, skipRestorePoint, progress, ct);
        }
        finally
        {
            // The installed packages are in the DriverStore now; the downloads are no longer needed.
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

    private static async Task<List<Prepared>> PrepareAsync(
        IReadOnlyList<DeviceUpdateCheck> plan, TargetPlatform platform, string runDir, IProgress<UpdateEvent>? progress, Action<string>? log, CancellationToken ct)
    {
        using var catalog = new MicrosoftUpdateCatalogSource(ResponseCache.Default("microsoft-catalog"), CatalogQuota.Default(), log);
        using var downloader = new PackageDownloader(MicrosoftUpdateCatalogSource.DownloadHosts);
        var downloads = new List<(DeviceUpdateCheck Check, DriverOffer Offer, string? Cab, string Source, string? Error)>();
        for (int i = 0; i < plan.Count; i++)
        {
            var item = plan[i];
            progress?.Report(new DownloadStarted(i, plan.Count, item.Device));
            string dir = Directory.CreateDirectory(Path.Combine(runDir, (i + 1).ToString(CultureInfo.InvariantCulture))).FullName;
            try
            {
                var (offer, updateId) = await CatalogPackageAsync(catalog, item, platform, ct).ConfigureAwait(false);
                string source = $"{MicrosoftUpdateCatalogSource.SourceName} {updateId}";
                var download = await catalog.GetDownloadAsync(updateId, ct).ConfigureAwait(false);
                string cab = await downloader.DownloadAsync(download, dir, ct).ConfigureAwait(false);
                downloads.Add((item, offer, cab, source, null));
            }
            catch (Exception ex) when (ex is SourceException or PackageDownloadException or IOException)
            {
                downloads.Add((item, item.Best!, null, item.Best!.Candidate.Source, ex.Message));
            }
        }

        // WHY a fresh scan: the package must still fit the device as it is now, not as it was at check time.
        var now = DeviceScanner.Scan().ToDictionary(d => d.InstanceId, StringComparer.OrdinalIgnoreCase);
        var prepared = new List<Prepared>();
        foreach (var (item, offer, cab, source, error) in downloads)
        {
            if (cab is null)
            {
                prepared.Add(new Prepared(item, null, source, error));
                continue;
            }

            if (!now.TryGetValue(item.Device.InstanceId, out var device))
            {
                prepared.Add(new Prepared(item, null, source, "the device is no longer present"));
                continue;
            }

            try
            {
                string packageDir = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(cab)!, "package")).FullName;
                var package = PackageVerifier.Verify(cab, packageDir, device, offer, platform, ExpectedSigner.MicrosoftWhql);
                prepared.Add(UpdatePlanner.SharedIdError(device, package.Offer.MatchedId, now.Values) is { } shared
                    ? new Prepared(item, null, source, shared)
                    : new Prepared(item with { Device = device }, package, source, null));
            }
            catch (Exception ex) when (ex is PackageVerificationException or InfFormatException or IOException)
            {
                prepared.Add(new Prepared(item, null, source, ex.Message));
            }
        }

        return prepared;
    }

    /// <summary>
    /// The catalog update to download for an offer. A Windows Update offer has no download URL (WUA leaves it out
    /// for drivers), so the same driver is looked up in the catalog by its hardware ID and exact version, and the
    /// catalog's package is ranked again against the device.
    /// </summary>
    private static async Task<(DriverOffer Offer, Guid UpdateId)> CatalogPackageAsync(
        MicrosoftUpdateCatalogSource catalog, DeviceUpdateCheck item, TargetPlatform platform, CancellationToken ct)
    {
        var offer = item.Best!;
        if (offer.Candidate.Source == MicrosoftUpdateCatalogSource.SourceName)
        {
            return (offer, Guid.Parse(offer.Candidate.Id));
        }

        if (offer.Candidate.Source != WindowsUpdateSource.SourceName)
        {
            throw new SourceException($"Downloads from {offer.Candidate.Source} are not supported yet.");
        }

        var exact = await catalog.FindExactAsync(offer.MatchedId, offer.Candidate.Version, platform, ct).ConfigureAwait(false)
            ?? throw new SourceException($"The Windows Update driver {offer.Candidate.Version} is not in the Microsoft Update Catalog, so DriverLift can't download it.");
        var recheck = DriverRanker.Check(item.Device, platform, [exact]).Best
            ?? throw new SourceException("The catalog package for this Windows Update driver is not an update for the device.");
        return (recheck, Guid.Parse(exact.Id));
    }

    private static UpdateOutcome Install(List<Prepared> prepared, HistoryFile history, bool skipRestorePoint, IProgress<UpdateEvent>? progress, CancellationToken ct)
    {
        var thisRun = new List<HistoryEntry>();

        void Record(HistoryEntry entry)
        {
            history.Add(entry);
            thisRun.Add(entry);
            progress?.Report(new EntryRecorded(entry));
        }

        var ready = prepared.Where(p => p.Package is not null).ToList();
        foreach (var p in prepared.Where(p => p.Package is null))
        {
            Record(Entry(history, p.Check.Device, p.Check.Best!, p.Source, null, InstallResult.Failed, p.Error, null));
        }

        void RecordNotInstalled(IEnumerable<Prepared> items, string reason, RestorePointHandle? point)
        {
            foreach (var p in items)
            {
                Record(Entry(history, p.Check.Device, p.Package!.Offer, p.Source, null, InstallResult.Failed, reason, point));
            }
        }

        if (ct.IsCancellationRequested)
        {
            RecordNotInstalled(ready, "cancelled, not installed", null);
            return new UpdateOutcome(thisRun, UpdateStop.Cancelled);
        }

        RestorePointHandle? restorePoint = null;
        if (ready.Count > 0 && !skipRestorePoint)
        {
            progress?.Report(new RestorePointStarted());
            var (result, handle, error) = RestorePoint.Begin($"{ProductInfo.Name}: driver updates");
            if (result == RestorePointResult.Reused)
            {
                // WHY go on: the reused point is from before this run, so it still undoes these installs.
                progress?.Report(new RestorePointReused(handle!));
            }
            else if (result != RestorePointResult.Created)
            {
                RecordNotInstalled(ready, "no restore point", null);
                return new UpdateOutcome(thisRun, UpdateStop.NoRestorePoint, result, error);
            }

            restorePoint = handle;
        }

        try
        {
            for (int i = 0; i < ready.Count; i++)
            {
                // WHY here and not inside an install: a PnP install can't be stopped halfway, so cancelling takes
                // effect between packages.
                if (ct.IsCancellationRequested)
                {
                    RecordNotInstalled(ready.Skip(i), "cancelled, not installed", restorePoint);
                    return new UpdateOutcome(thisRun, UpdateStop.Cancelled);
                }

                InstallOne(ready[i], i, ready.Count);
            }
        }
        finally
        {
            // WHY finally: a point this run began must be closed even when something above throws, or System
            // Restore keeps it open and may drop it.
            if (restorePoint is { CreatedHere: true } && !RestorePoint.End(restorePoint))
            {
                progress?.Report(new RestorePointNotClosed());
            }
        }

        return new UpdateOutcome(thisRun, UpdateStop.Completed);

        void InstallOne(Prepared p, int index, int count)
        {
            var device = p.Check.Device;
            var package = p.Package!;
            progress?.Report(new InstallStarted(index, count, device, package.Offer.Candidate.Version));
            string entryId = history.Current.NewId(DateTimeOffset.Now);
            string? backup;
            try
            {
                backup = DriverBackup.Backup(device, entryId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // WHY skip: without a backup there would be no way back for this device.
                Record(Entry(history, device, package.Offer, p.Source, null, InstallResult.Failed, $"backup failed, not installed: {ex.Message}", restorePoint));
                return;
            }

            var attempt = DriverInstaller.Update(package.Offer.MatchedId, package.InfPath);
            var after = DeviceScanner.Scan().FirstOrDefault(d => string.Equals(d.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase));
            bool active = DriverVersion.ParseOrNull(after?.Driver?.Version) == package.Offer.Candidate.Version;
            var (result, message) = attempt.Outcome switch
            {
                InstallOutcome.Installed when active && !attempt.RebootRequired => (InstallResult.Installed, (string?)null),
                InstallOutcome.Installed when attempt.RebootRequired => (InstallResult.RebootRequired, "restart Windows to finish"),
                InstallOutcome.Installed => (InstallResult.Failed, $"Windows reported success, but the device still runs {after?.Driver?.Version ?? "no driver"}"),
                InstallOutcome.NotBetter => (InstallResult.KeptCurrent, "Windows ranked the new driver as not better and kept the current one"),
                InstallOutcome.NoDevice => (InstallResult.Failed, "the device is no longer present"),
                _ => (InstallResult.Failed, attempt.Error),
            };
            Record(Entry(history, device, package.Offer, p.Source, backup, result, message, restorePoint, entryId));
        }
    }

    private static HistoryEntry Entry(
        HistoryFile history,
        Device device,
        DriverOffer offer,
        string source,
        string? backup,
        InstallResult result,
        string? message,
        RestorePointHandle? restorePoint,
        string? id = null) => new(
        id ?? history.Current.NewId(DateTimeOffset.Now),
        DateTimeOffset.Now,
        device.InstanceId,
        device.DisplayName,
        offer.MatchedId,
        new HistoryDriver(device.Driver?.Version, device.Driver?.Date, device.Driver?.Provider, device.Driver?.InfPath),
        new HistoryDriver(offer.Candidate.Version.ToString(), offer.Candidate.Date, offer.Candidate.Provider, null),
        backup,
        source,
        result,
        message,
        restorePoint?.SequenceNumber);
}
