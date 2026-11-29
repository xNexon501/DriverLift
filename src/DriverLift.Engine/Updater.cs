using System.Globalization;
using DriverLift.Core;
using DriverLift.Core.DriverPackages;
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

/// <summary>Progress of an update run. <c>Index</c> is the item's position in the plan.</summary>
public abstract record UpdateEvent;

public sealed record DownloadStarted(int Index, int Count, Device Device) : UpdateEvent;

public sealed record DownloadProgressed(int Index, DownloadProgress Progress) : UpdateEvent;

/// <summary>The package is downloaded and its hash matched; it waits for its turn to be verified and installed.</summary>
public sealed record DownloadFinished(int Index) : UpdateEvent;

public sealed record VerifyStarted(int Index) : UpdateEvent;

/// <summary>A network driver waits for the other downloads, since its install drops the connection.</summary>
public sealed record WaitingForDownloads(int Index) : UpdateEvent;

public sealed record RestorePointStarted : UpdateEvent;

/// <summary>The user agreed, and System Restore is being turned on for the system drive.</summary>
public sealed record RestorePointTurningOn : UpdateEvent;

/// <summary>System Restore is off; the caller is asked once the first package has passed verification.</summary>
public sealed record RestorePointOff(bool ByPolicy) : UpdateEvent;

/// <summary>The user chose to install without a restore point.</summary>
public sealed record RestorePointSkipped : UpdateEvent;

/// <summary>Windows kept an existing restore point (at most one per 24 hours); it is from before the run, so it covers it.</summary>
public sealed record RestorePointReused(RestorePointHandle Point) : UpdateEvent;

public sealed record RestorePointReady(RestorePointHandle Point) : UpdateEvent;

public sealed record RestorePointNotClosed : UpdateEvent;

public sealed record InstallStarted(int Index, int Count, Device Device, DriverVersion Version) : UpdateEvent;

/// <summary>A history entry was saved: one per planned item, whatever happened to it.</summary>
public sealed record EntryRecorded(int Index, HistoryEntry Entry) : UpdateEvent;

public sealed record WorkFolderNotDeleted(string Path, string Error) : UpdateEvent;

public enum UpdateStop
{
    Completed,

    /// <summary>No restore point could be created, so nothing was installed.</summary>
    NoRestorePoint,

    /// <summary>Cancelled (by the user, or in the restore point question); the rest is recorded as not installed.</summary>
    Cancelled,
}

/// <summary>What the user chose when System Restore is off.</summary>
public enum RestorePointChoice
{
    TurnOn,
    ContinueWithout,
    Cancel,
}

/// <param name="SkipRestorePoint">Install without a restore point, without asking.</param>
/// <param name="AskWhenRestoreOff">
/// Asked when System Restore is off; the argument is true when a policy turned it off (then <see cref="RestorePointChoice.TurnOn"/>
/// is not an option and counts as cancel). The token is cancelled when the run no longer needs the answer. Null: the
/// run stops with <see cref="UpdateStop.NoRestorePoint"/>.
/// </param>
public sealed record UpdateOptions(
    bool SkipRestorePoint = false,
    Func<bool, CancellationToken, Task<RestorePointChoice>>? AskWhenRestoreOff = null,
    int MaxParallelDownloads = 3);

/// <param name="Entries">This run's history entries, in plan order.</param>
/// <param name="RestorePointResult">Set when <see cref="UpdateStop.NoRestorePoint"/>.</param>
public sealed record UpdateOutcome(
    IReadOnlyList<HistoryEntry> Entries,
    UpdateStop Stop,
    RestorePointResult? RestorePointResult = null,
    string? RestorePointError = null)
{
    public bool AllSucceeded => Entries.All(e => e.Result is InstallResult.Installed or InstallResult.RebootRequired or InstallResult.KeptCurrent);

    public bool RebootRequired => Entries.Any(e => e.Result == InstallResult.RebootRequired);
}

/// <summary>
/// Runs an update: begins one restore point and downloads the packages in parallel, then, in plan order, verifies
/// and installs one package at a time (backup first, history entry after each), each as soon as its download is
/// done. Needs an elevated process, <see cref="RestorePoint.InitializeComSecurity"/> called before any COM use, and
/// the <see cref="RunLock"/> held by the caller.
/// </summary>
public static class Updater
{
    /// <summary>History message of an item a cancelled run did not install.</summary>
    public const string CancelledReason = "cancelled, not installed";

    /// <summary>History message of an item not installed because no restore point could be created.</summary>
    public const string NoRestorePointReason = "no restore point";

    /// <summary>WHY retries: turning System Restore on returns before protection is fully on.</summary>
    private const int RetriesAfterTurningOn = 5;

    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(3);

    /// <summary>A downloaded package whose hash matched, not verified yet.</summary>
    private sealed record Fetched(DriverOffer Offer, string Cab, string Source);

    private sealed record Lookup(DriverOffer Offer, Guid UpdateId, string Source);

    /// <param name="Stop">Set when the run must not install anything.</param>
    private sealed record RestorePointStep(RestorePointHandle? Handle, UpdateStop? Stop = null, RestorePointResult? Result = null, string? Error = null);

    public static async Task<UpdateOutcome> RunAsync(
        IReadOnlyList<DeviceUpdateCheck> plan,
        TargetPlatform platform,
        HistoryFile history,
        UpdateOptions options,
        IProgress<UpdateEvent>? progress,
        Action<string>? log,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(options);
        var run = SecureDirectory.CreateUnique("work");

        // WHY a linked source: when the installs end early (or throw), the downloads and a pending restore point
        // question must stop too.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var catalog = new MicrosoftUpdateCatalogSource(ResponseCache.Default("microsoft-catalog"), CatalogQuota.Default(), log);
        using var downloader = new PackageDownloader(MicrosoftUpdateCatalogSource.DownloadHosts);
        DownloadRun<Fetched>? downloads = null;
        Task<RestorePointStep>? restore = null;
        try
        {
            // WHY begun first: it can take a while, and it must exist before the first install; the downloads run
            // meanwhile.
            var firstVerified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            restore = plan.Count == 0 ? Task.FromResult(new RestorePointStep(null)) : RestorePointAsync(options, firstVerified.Task, progress, stop.Token);
            downloads = ParallelDownloads.Start(
                plan,
                options.MaxParallelDownloads,
                (item, _, token) => LookupAsync(catalog, item, platform, token),
                (item, index, found, token) => DownloadAsync(catalog, downloader, item, index, plan.Count, found, run.FullName, progress, token),
                stop.Token);
            return await InstallAsync(plan, platform, downloads, restore, firstVerified, history, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);

            // WHY wait: downloads may still be writing into the work folder, and a restore point this run began has
            // to be closed once nothing more gets installed.
            if (downloads is not null)
            {
                await downloads.Completion.ConfigureAwait(false);
            }

            if (restore is not null)
            {
                await ((Task)restore).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if (restore.IsCompletedSuccessfully && restore.Result.Handle is { CreatedHere: true } point && !RestorePoint.End(point))
                {
                    progress?.Report(new RestorePointNotClosed());
                }
            }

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

    private static async Task<Lookup> LookupAsync(MicrosoftUpdateCatalogSource catalog, DeviceUpdateCheck item, TargetPlatform platform, CancellationToken ct)
    {
        var (offer, updateId) = await CatalogPackageAsync(catalog, item, platform, ct).ConfigureAwait(false);
        return new Lookup(offer, updateId, $"{MicrosoftUpdateCatalogSource.SourceName} {updateId}");
    }

    private static async Task<Fetched> DownloadAsync(
        MicrosoftUpdateCatalogSource catalog,
        PackageDownloader downloader,
        DeviceUpdateCheck item,
        int index,
        int count,
        Lookup found,
        string runDir,
        IProgress<UpdateEvent>? progress,
        CancellationToken ct)
    {
        progress?.Report(new DownloadStarted(index, count, item.Device));
        string dir = Directory.CreateDirectory(Path.Combine(runDir, (index + 1).ToString(CultureInfo.InvariantCulture))).FullName;

        // WHY the dialog here and not in the lookup: its URLs are short-lived, so it is fetched right before the
        // file. It counts against the catalog budget like the lookup; the catalog client paces and limits requests
        // across threads, so dialogs of parallel downloads share that budget safely.
        var download = await catalog.GetDownloadAsync(found.UpdateId, ct).ConfigureAwait(false);
        var bytes = progress is null ? null : new InlineProgress<DownloadProgress>(p => progress.Report(new DownloadProgressed(index, p)));
        string cab = await downloader.DownloadAsync(download, dir, ct, bytes).ConfigureAwait(false);
        progress?.Report(new DownloadFinished(index));
        return new Fetched(found.Offer, cab, found.Source);
    }

    private static async Task<UpdateOutcome> InstallAsync(
        IReadOnlyList<DeviceUpdateCheck> plan,
        TargetPlatform platform,
        DownloadRun<Fetched> downloads,
        Task<RestorePointStep> restore,
        TaskCompletionSource firstVerified,
        HistoryFile history,
        IProgress<UpdateEvent>? progress,
        CancellationToken ct)
    {
        var thisRun = new List<HistoryEntry>();

        void Record(int index, HistoryEntry entry)
        {
            history.Add(entry);
            thisRun.Add(entry);
            progress?.Report(new EntryRecorded(index, entry));
        }

        UpdateOutcome StopHere(int from, UpdateStop stop, string reason, RestorePointHandle? point, RestorePointStep? step = null)
        {
            for (int i = from; i < plan.Count; i++)
            {
                var item = plan[i];

                // WHY the download's own error first: a package that already failed (bad hash, not in the catalog)
                // must say so, not "cancelled".
                string message = downloads.Items[i] is { IsFaulted: true } failed ? FailureMessage(failed.Exception!.InnerException!) : reason;
                Record(i, Entry(history, item.Device, item.Best!, item.Best!.Candidate.Source, null, InstallResult.Failed, message, point));
            }

            return new UpdateOutcome(thisRun, stop, step?.Result, step?.Error);
        }

        UpdateOutcome RestoreStop(int from, RestorePointStep step) => step.Stop == UpdateStop.Cancelled
            ? StopHere(from, UpdateStop.Cancelled, CancelledReason, null)
            : StopHere(from, UpdateStop.NoRestorePoint, NoRestorePointReason, null, step);

        RestorePointHandle? point = null;
        bool restoreReady = false;
        for (int i = 0; i < plan.Count; i++)
        {
            var item = plan[i];
            Fetched fetched;
            try
            {
                // WHY watch the restore point while waiting: if it fails, the run stops now, not after a download.
                var itemTask = downloads.Items[i];
                if (!restoreReady && !restore.IsCompleted)
                {
                    await Task.WhenAny(itemTask, restore).WaitAsync(ct).ConfigureAwait(false);
                }

                if (!restoreReady && restore.IsCompleted)
                {
                    var step = await restore.ConfigureAwait(false);
                    if (step.Stop is not null)
                    {
                        return RestoreStop(i, step);
                    }

                    (point, restoreReady) = (step.Handle, true);
                }

                fetched = await itemTask.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return StopHere(i, UpdateStop.Cancelled, CancelledReason, point);
            }
            catch (Exception ex)
            {
                // WHY every exception: drivers may already be installed by now, so one item's failure must not end
                // the run halfway; it gets its own history entry and the rest go on.
                Record(i, Entry(history, item.Device, item.Best!, item.Best!.Candidate.Source, null, InstallResult.Failed, FailureMessage(ex), point));
                continue;
            }

            // WHY here and not inside an install: a PnP install can't be stopped halfway, so cancelling takes effect
            // between packages.
            if (ct.IsCancellationRequested)
            {
                return StopHere(i, UpdateStop.Cancelled, CancelledReason, point);
            }

            progress?.Report(new VerifyStarted(i));
            if (Verify(i, item, fetched) is not { } ready)
            {
                continue;
            }

            firstVerified.TrySetResult();

            try
            {
                if (!restoreReady)
                {
                    var step = await restore.WaitAsync(ct).ConfigureAwait(false);
                    if (step.Stop is not null)
                    {
                        return RestoreStop(i, step);
                    }

                    (point, restoreReady) = (step.Handle, true);
                }

                if (InstallPlan.WaitsForAllDownloads(item.Device.ClassName) && !downloads.Completion.IsCompleted)
                {
                    progress?.Report(new WaitingForDownloads(i));
                    await downloads.Completion.WaitAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return StopHere(i, UpdateStop.Cancelled, CancelledReason, point);
            }

            // WHY again: verifying a big package takes seconds, and Stop promises that only an install already
            // running finishes.
            if (ct.IsCancellationRequested)
            {
                return StopHere(i, UpdateStop.Cancelled, CancelledReason, point);
            }

            InstallOne(i, ready.Check, ready.Package, ready.Source);
        }

        return new UpdateOutcome(thisRun, UpdateStop.Completed);

        // An OperationCanceledException here is a timeout inside the lookup or download, not the user.
        static string FailureMessage(Exception ex) => ex is OperationCanceledException ? "the download timed out" : ex.Message;

        // A verified package for the device as it is now, or null after recording why not.
        (DeviceUpdateCheck Check, VerifiedPackage Package, string Source)? Verify(int index, DeviceUpdateCheck item, Fetched fetched)
        {
            void Fail(string message) => Record(index, Entry(history, item.Device, fetched.Offer, fetched.Source, null, InstallResult.Failed, message, point));

            try
            {
                // WHY a fresh scan: the package must still fit the device as it is now, not as it was at check time
                // (an earlier install in this run may have changed it, too).
                var now = DeviceScanner.Scan().ToDictionary(d => d.InstanceId, StringComparer.OrdinalIgnoreCase);
                if (!now.TryGetValue(item.Device.InstanceId, out var device))
                {
                    Fail("the device is no longer present");
                    return null;
                }

                string packageDir = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(fetched.Cab)!, "package")).FullName;
                var package = PackageVerifier.Verify(fetched.Cab, packageDir, device, fetched.Offer, platform, ExpectedSigner.MicrosoftWhql);
                if (UpdatePlanner.SharedIdError(device, package.Offer.MatchedId, now.Values) is { } shared)
                {
                    Fail(shared);
                    return null;
                }

                return (item with { Device = device }, package, fetched.Source);
            }
            catch (Exception ex)
            {
                // WHY every exception: same as for the downloads, one bad package must not end the run halfway.
                Fail(ex.Message);
                return null;
            }
        }

        void InstallOne(int index, DeviceUpdateCheck check, VerifiedPackage package, string source)
        {
            var device = check.Device;
            progress?.Report(new InstallStarted(index, plan.Count, device, package.Offer.Candidate.Version));
            string entryId = history.Current.NewId(DateTimeOffset.Now);
            string? backup;
            try
            {
                backup = DriverBackup.Backup(device, entryId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // WHY skip: without a backup there would be no way back for this device.
                Record(index, Entry(history, device, package.Offer, source, null, InstallResult.Failed, $"backup failed, not installed: {ex.Message}", point));
                return;
            }

            var attempt = DriverInstaller.Update(package.Offer.MatchedId, package.InfPath);
            Device? after;
            try
            {
                after = DeviceScanner.Scan().FirstOrDefault(d => string.Equals(d.InstanceId, device.InstanceId, StringComparison.OrdinalIgnoreCase));
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // WHY keep the backup in the entry: Windows may have installed the driver, and the way back must stay.
                Record(index, Entry(history, device, package.Offer, source, backup, InstallResult.Failed, $"the device could not be checked after the install: {ex.Message}", point, entryId));
                return;
            }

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
            Record(index, Entry(history, device, package.Offer, source, backup, result, message, point, entryId));
        }
    }

    /// <summary>
    /// Begins the run's restore point. When System Restore is off, asks the caller; with the user's consent turns it
    /// on and tries again. Never throws for System Restore errors: they end up in the returned step.
    /// </summary>
    private static async Task<RestorePointStep> RestorePointAsync(UpdateOptions options, Task firstVerified, IProgress<UpdateEvent>? progress, CancellationToken ct)
    {
        if (options.SkipRestorePoint)
        {
            return new RestorePointStep(null);
        }

        progress?.Report(new RestorePointStarted());

        // WHY no cancellation token for Begin: once it has started, the run must learn whether it created a point,
        // so that the point gets closed.
        var (result, handle, error) = await Task.Run(BeginRun, CancellationToken.None).ConfigureAwait(false);
        if (result is (RestorePointResult.Disabled or RestorePointResult.DisabledByPolicy) && options.AskWhenRestoreOff is { } ask)
        {
            bool byPolicy = result == RestorePointResult.DisabledByPolicy;
            progress?.Report(new RestorePointOff(byPolicy));
            RestorePointChoice choice;
            try
            {
                // WHY wait for a verified package: a run that ends up installing nothing (every lookup failed) must
                // not ask, and must not turn System Restore on. If none ever verifies, the run's end cancels this.
                await firstVerified.WaitAsync(ct).ConfigureAwait(false);
                choice = await ask(byPolicy, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new RestorePointStep(null, UpdateStop.Cancelled);
            }
            catch (Exception ex)
            {
                // WHY no throw: the question is the caller's UI code; if it fails, nothing gets installed without a
                // restore point and the run ends normally instead of crashing its caller.
                return new RestorePointStep(null, UpdateStop.NoRestorePoint, result, $"the question could not be shown: {ex.Message}");
            }

            switch (choice)
            {
                case RestorePointChoice.ContinueWithout:
                    progress?.Report(new RestorePointSkipped());
                    return new RestorePointStep(null);
                case RestorePointChoice.TurnOn when !byPolicy:
                    progress?.Report(new RestorePointTurningOn());
                    if (await TurnOnAsync() is { } turnOnError)
                    {
                        return new RestorePointStep(null, UpdateStop.NoRestorePoint, RestorePointResult.Failed, turnOnError);
                    }

                    for (int attempt = 0; ; attempt++)
                    {
                        (result, handle, error) = await Task.Run(BeginRun, CancellationToken.None).ConfigureAwait(false);
                        if (result != RestorePointResult.Disabled || attempt >= RetriesAfterTurningOn)
                        {
                            break;
                        }

                        try
                        {
                            await Task.Delay(_retryDelay, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return new RestorePointStep(null, UpdateStop.Cancelled);
                        }
                    }

                    break;
                default:
                    return new RestorePointStep(null, UpdateStop.Cancelled);
            }
        }

        switch (result)
        {
            case RestorePointResult.Created:
                progress?.Report(new RestorePointReady(handle!));
                return new RestorePointStep(handle);
            case RestorePointResult.Reused:
                // WHY go on: the reused point is from before this run, so it still undoes these installs.
                progress?.Report(new RestorePointReused(handle!));
                return new RestorePointStep(handle);
            default:
                return new RestorePointStep(null, UpdateStop.NoRestorePoint, result, error);
        }

        static (RestorePointResult, RestorePointHandle?, string?) BeginRun() => RestorePoint.Begin($"{ProductInfo.Name}: driver updates");

        static Task<string?> TurnOnAsync() => Task.Run(RestorePoint.EnableOnSystemDrive, CancellationToken.None);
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

    /// <summary>
    /// Passes reports straight on. WHY not <see cref="Progress{T}"/>: that one posts to the thread pool, so byte
    /// counts could arrive after the "download finished" event; the caller's own progress object does the posting.
    /// </summary>
    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
