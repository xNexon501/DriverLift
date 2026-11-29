using System.Globalization;
using System.Security.Principal;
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

namespace DriverLift.Cli;

/// <summary>
/// <c>driverlift update</c>: check, show the plan, ask, then download and verify every package, create one restore
/// point, and install one package at a time (backup first, history entry after each). Needs an elevated process.
/// </summary>
internal static class UpdateCommand
{
    public static async Task<int> RunAsync(string[] options)
    {
        var deviceIds = new List<string>();
        bool yes = false, skipRestorePoint = false, json = false, verbose = false;
        for (int i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--device" when i + 1 < options.Length:
                    deviceIds.Add(options[++i]);
                    break;
                case "--yes":
                    yes = true;
                    break;
                case "--skip-restore-point":
                    skipRestorePoint = true;
                    break;
                case "--json":
                    json = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {options[i]}. Run 'driverlift --help' for usage.");
                    return 1;
            }
        }

        if (!IsElevated())
        {
            Console.Error.WriteLine("Error: 'driverlift update' installs drivers and needs an administrator terminal (Run as administrator).");
            return 4;
        }

        // WHY first: COM security can only be set before anything in the process uses COM, and the Windows
        // Update search below does. System Restore needs it.
        if (!RestorePoint.InitializeComSecurity())
        {
            Console.Error.WriteLine("Warning: COM security was already set; creating a restore point may fail.");
        }

        using var runLock = RunLock.TryTake();
        if (runLock is null)
        {
            Console.Error.WriteLine(RunLock.HeldMessage);
            return 2;
        }

        // WHY before the check: a history file that can't be read must stop the run before anything is downloaded.
        if (HistoryCommands.LoadHistory(out string historyPath) is not { } history)
        {
            return 2;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        try
        {
            var run = new RunOptions(deviceIds.Count > 0 ? deviceIds : null, yes, skipRestorePoint, json, CheckCommand.Log(verbose));
            return await UpdateAsync(run, history, historyPath, cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("Cancelled. Nothing more will be installed.");
            return 130;
        }
    }

    private sealed record RunOptions(IReadOnlyCollection<string>? DeviceIds, bool Yes, bool SkipRestorePoint, bool Json, Action<string>? Log);

    private static async Task<int> UpdateAsync(RunOptions options, InstallHistory history, string historyPath, CancellationToken ct)
    {
        var dump = CheckCommand.TakeDump();
        if (TargetPlatform.FromSystemInfo(dump.System) is not { } platform)
        {
            Console.Error.WriteLine($"Error: unsupported architecture '{dump.System.Architecture}'.");
            return 2;
        }

        var check = await CheckCommand.CheckAsync(dump, platform, fromDump: false, options.Log, ct).ConfigureAwait(false);
        bool incomplete = PrintCheckGaps(check);
        var selected = InstallPlan.Select(check.Results.Select(r => r.Check).OfType<DeviceUpdateCheck>(), options.DeviceIds, out var unknown);
        foreach (string id in unknown)
        {
            Console.Error.WriteLine($"Warning: no update for device '{id}'.");
        }

        // WHY before the prompt: the user should see what will be left out before confirming. The fresh scan right
        // before the install checks it again.
        var plan = new List<DeviceUpdateCheck>();
        foreach (var item in selected)
        {
            if (SharedIdError(item.Device, item.Best!.MatchedId, dump.Devices) is { } shared)
            {
                Console.Error.WriteLine($"Skipped {item.Device.DisplayName}: {shared}.");
            }
            else
            {
                plan.Add(item);
            }
        }

        if (plan.Count == 0)
        {
            Console.WriteLine(incomplete ? "Nothing to install among the devices that could be checked." : "Nothing to install.");
            return unknown.Count > 0 || selected.Count > 0 ? 1 : 0;
        }

        PrintPlan(plan, check.Results.Count(r => r.Check is { Status: UpdateStatus.UpdateAvailable, ManualOnly: true }), options.DeviceIds is null);
        if (!options.Yes && !Confirm($"Install {plan.Count} driver update(s)?"))
        {
            Console.WriteLine("Nothing installed.");
            return 0;
        }

        var run = SecureDirectory.CreateUnique("work");
        try
        {
            var prepared = await PrepareAsync(plan, platform, run.FullName, options.Log, ct).ConfigureAwait(false);
            return Install(prepared, history, historyPath, options, ct);
        }
        finally
        {
            // The installed packages are in the DriverStore now; the downloads are no longer needed.
            TryDelete(run.FullName);
        }
    }

    /// <summary>A planned update after download and verification (or why it can't be installed).</summary>
    private sealed record Prepared(DeviceUpdateCheck Check, VerifiedPackage? Package, string Source, string? Error);

    private static async Task<List<Prepared>> PrepareAsync(
        List<DeviceUpdateCheck> plan, TargetPlatform platform, string runDir, Action<string>? log, CancellationToken ct)
    {
        using var catalog = new MicrosoftUpdateCatalogSource(ResponseCache.Default("microsoft-catalog"), CatalogQuota.Default(), log);
        using var downloader = new PackageDownloader(MicrosoftUpdateCatalogSource.DownloadHosts);
        var downloads = new List<(DeviceUpdateCheck Check, DriverOffer Offer, string? Cab, string Source, string? Error)>();
        for (int i = 0; i < plan.Count; i++)
        {
            var item = plan[i];
            Console.Error.WriteLine($"[{i + 1}/{plan.Count}] Downloading {item.Device.DisplayName}...");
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
        for (int i = 0; i < downloads.Count; i++)
        {
            var (item, offer, cab, source, error) = downloads[i];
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
                prepared.Add(SharedIdError(device, package.Offer.MatchedId, now.Values) is { } shared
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

    /// <summary>Why a package with this matched ID can't be installed on the device, or null when no other device shares it.</summary>
    private static string? SharedIdError(Device device, string matchedId, IEnumerable<Device> present)
    {
        int count = InstallPlan.SharingId(device, matchedId, present).Count;
        return count == 0
            ? null
            : $"{count} other device(s) share the ID {matchedId} and Windows would replace their driver too, without a backup, so it is not installed";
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

    /// <summary>
    /// Tells what the check could not cover, so an empty or short plan doesn't read as "everything is up to date".
    /// True when something was left out.
    /// </summary>
    private static bool PrintCheckGaps(CheckCommand.CheckRun check)
    {
        foreach (string note in check.Notes)
        {
            Console.Error.WriteLine($"Note: {note}");
        }

        int failed = check.Results.Count(r => r.Error is not null);
        int notChecked = check.Results.Count(r => r.NotChecked);
        if (failed > 0)
        {
            Console.Error.WriteLine($"Note: the check failed for {failed} device(s); 'driverlift check' lists them.");
        }

        if (notChecked > 0)
        {
            Console.Error.WriteLine($"Note: {notChecked} device(s) were not checked this time (catalog request limit); run again later.");
        }

        return check.WuaFailed || failed > 0 || notChecked > 0;
    }

    private static int Install(List<Prepared> prepared, InstallHistory history, string historyPath, RunOptions options, CancellationToken ct)
    {
        bool json = options.Json;
        var thisRun = new List<HistoryEntry>();

        void Record(HistoryEntry entry)
        {
            history = history.Add(entry);
            history.Save(historyPath);
            thisRun.Add(entry);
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
            return Cancelled(thisRun, json);
        }

        RestorePointHandle? restorePoint = null;
        if (ready.Count > 0 && !options.SkipRestorePoint)
        {
            Console.Error.WriteLine("Creating a restore point...");
            var (result, handle, error) = RestorePoint.Begin($"{ProductInfo.Name}: driver updates");
            if (result == RestorePointResult.Reused)
            {
                // WHY go on: the reused point is from before this run, so it still undoes these installs.
                string when = handle!.CreationTime is { } time ? $" from {time.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
                Console.Error.WriteLine($"Windows creates at most one restore point per 24 hours, so it kept the existing one{when} (#{handle.SequenceNumber}). It also covers this run.");
            }
            else if (result != RestorePointResult.Created)
            {
                Console.Error.WriteLine(result == RestorePointResult.Disabled
                    ? $"Error: {error}, so no restore point can be created. Nothing was installed. Turn System Restore on, or run again with --skip-restore-point."
                    : $"Error: could not create a restore point ({error}). Nothing was installed. Run again with --skip-restore-point to install without one.");
                RecordNotInstalled(ready, "no restore point", null);
                return Finish(thisRun, json, 3);
            }

            restorePoint = handle;
        }

        bool cancelled = false;
        try
        {
            for (int i = 0; i < ready.Count; i++)
            {
                // WHY here and not inside an install: a PnP install can't be stopped halfway, so Ctrl+C takes
                // effect between packages.
                if (ct.IsCancellationRequested)
                {
                    RecordNotInstalled(ready.Skip(i), "cancelled, not installed", restorePoint);
                    cancelled = true;
                    break;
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
                Console.Error.WriteLine("Warning: could not close the restore point.");
            }
        }

        return cancelled
            ? Cancelled(thisRun, json)
            : Finish(thisRun, json, thisRun.All(e => e.Result is InstallResult.Installed or InstallResult.RebootRequired or InstallResult.KeptCurrent) ? 0 : 3);

        void InstallOne(Prepared p, int index, int count)
        {
            var device = p.Check.Device;
            var package = p.Package!;
            Console.Error.WriteLine($"[{index + 1}/{count}] Installing {device.DisplayName} {package.Offer.Candidate.Version}...");
            string entryId = history.NewId(DateTimeOffset.Now);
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

    private static int Cancelled(List<HistoryEntry> entries, bool json)
    {
        Finish(entries, json, 130);
        Console.Error.WriteLine("Cancelled. Nothing more will be installed.");
        return 130;
    }

    private static HistoryEntry Entry(
        InstallHistory history,
        Device device,
        DriverOffer offer,
        string source,
        string? backup,
        InstallResult result,
        string? message,
        RestorePointHandle? restorePoint,
        string? id = null) => new(
        id ?? history.NewId(DateTimeOffset.Now),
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

    private static int Finish(List<HistoryEntry> entries, bool json, int exitCode)
    {
        if (json)
        {
            Console.WriteLine(new InstallHistory(InstallHistory.CurrentSchemaVersion, entries).Serialize());
            return exitCode;
        }

        Console.WriteLine();
        foreach (var e in entries)
        {
            string what = e.Result switch
            {
                InstallResult.Installed => "installed",
                InstallResult.RebootRequired => "installed, restart needed",
                InstallResult.KeptCurrent => "not installed, Windows kept the current driver",
                _ => "FAILED",
            };
            Console.WriteLine($" {e.DeviceName}: {e.Old.Version ?? "no driver"} -> {e.New.Version}  {what}");
            if (e.Message is not null && e.Result != InstallResult.RebootRequired)
            {
                Console.WriteLine($"     {e.Message}");
            }
        }

        if (entries.Any(e => e.Result == InstallResult.RebootRequired))
        {
            Console.WriteLine();
            Console.WriteLine("Restart Windows to finish the update. DriverLift never restarts on its own.");
        }

        Console.WriteLine();
        Console.WriteLine("Undo an update with 'driverlift rollback <id>'; 'driverlift history' lists the IDs.");
        return exitCode;
    }

    private static void PrintPlan(IReadOnlyList<DeviceUpdateCheck> plan, int manualOnly, bool all)
    {
        Console.WriteLine("Will install, in this order:");
        foreach (var c in plan)
        {
            var offer = c.Best!;
            Console.WriteLine($" {c.Device.DisplayName}: {c.Device.Driver?.Version ?? "no driver"} -> {offer.Candidate.Version} ({offer.Candidate.Source})");
            Console.WriteLine($"     device {c.Device.InstanceId}");
        }

        if (all && manualOnly > 0)
        {
            Console.WriteLine($"{manualOnly} storage controller update(s) left out: name them with --device to install.");
        }

        Console.WriteLine();
    }

    private static bool Confirm(string question)
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("No terminal to ask in; run again with --yes to install without asking.");
            return false;
        }

        Console.Write($"{question} [y/N] ");
        return Console.ReadLine()?.Trim() is "y" or "Y" or "yes";
    }

    internal static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Warning: could not delete {dir}: {ex.Message}");
        }
    }
}
