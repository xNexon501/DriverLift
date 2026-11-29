using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DriverLift.Core;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Sources;
using DriverLift.Sources.MicrosoftCatalog;
using DriverLift.Sources.WindowsUpdate;
using DriverLift.Windows;

namespace DriverLift.Cli;

/// <summary><c>driverlift check</c>: read-only update check (Stage 2). Never downloads or installs a driver.</summary>
internal static class CheckCommand
{
    private const int NameWidth = 44;

    /// <summary>Same relaxed escaping as dumps, so IDs like <c>VEN_8086&amp;DEV_</c> stay greppable.</summary>
    private static readonly CheckJsonContext _json = new(new JsonSerializerOptions(CheckJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static async Task<int> RunAsync(string[] options)
    {
        var json = false;
        var verbose = false;
        string? dumpPath = null;
        for (int i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--json":
                    json = true;
                    break;
                case "--verbose":
                    verbose = true;
                    break;
                case "--from-dump" when i + 1 < options.Length && dumpPath is null:
                    dumpPath = options[++i];
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option: {options[i]}. Run 'driverlift --help' for usage.");
                    return 1;
            }
        }

        HardwareDump dump;
        try
        {
            dump = dumpPath is not null ? DumpSerializer.ReadFile(dumpPath) : TakeDump();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or FileNotFoundException or DirectoryNotFoundException)
        {
            Console.Error.WriteLine($"Error: cannot read the dump: {ex.Message}");
            return 2;
        }

        if (TargetPlatform.FromSystemInfo(dump.System) is not { } platform)
        {
            Console.Error.WriteLine($"Error: unsupported architecture '{dump.System.Architecture}'.");
            return 2;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        CheckRun run;
        try
        {
            run = await CheckAsync(dump, platform, fromDump: dumpPath is not null, Log(verbose), cancel.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(ToReport(dump, dumpPath is not null, platform, run.Results, run.Notes), _json.CheckReport));
        }
        else
        {
            PrintReport(run.Results, run.Notes);
        }

        return run.WuaFailed || run.Results.Any(r => r.Error is not null) ? 3 : 0;
    }

    /// <summary>For --verbose: timestamped lines on stderr.</summary>
    internal static Action<string>? Log(bool verbose) => verbose
        ? message => Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss} {message}"))
        : null;

    /// <summary>
    /// The update check itself (Windows Update first, then the catalog budget), shared by <c>check</c> and
    /// <c>update</c> so both see the same offers.
    /// </summary>
    internal static async Task<CheckRun> CheckAsync(HardwareDump dump, TargetPlatform platform, bool fromDump, Action<string>? log, CancellationToken ct)
    {
        var devices = dump.Devices.Where(d => d.HardwareIds.Count > 0).ToList();
        var candidates = devices.ToDictionary(d => d, _ => new List<DriverCandidate>());
        var errors = new Dictionary<Device, string>();
        var notChecked = new HashSet<Device>();
        var notes = new List<string>();
        var wuaFailed = false;
        if (!fromDump)
        {
            wuaFailed = !await AskWindowsUpdateAsync(devices, platform, candidates, notes, ct).ConfigureAwait(false);
        }
        else
        {
            notes.Add($"{WindowsUpdateSource.SourceName} skipped: it can only check the PC DriverLift runs on, not a saved dump.");
        }

        await AskCatalogAsync(devices, platform, candidates, errors, notChecked, log, ct).ConfigureAwait(false);

        var results = devices
            .Select(d => new DeviceResult(
                d,
                errors.ContainsKey(d) ? null : DriverRanker.Check(d, platform, candidates[d]),
                errors.GetValueOrDefault(d),
                notChecked.Contains(d)))
            .ToArray();
        return new CheckRun(results, notes, wuaFailed);
    }

    internal sealed record CheckRun(DeviceResult[] Results, List<string> Notes, bool WuaFailed);

    /// <summary>One Windows Update search covers every device; no per-device requests. False when the search failed.</summary>
    private static async Task<bool> AskWindowsUpdateAsync(
        List<Device> devices, TargetPlatform platform, Dictionary<Device, List<DriverCandidate>> candidates, List<string> notes, CancellationToken ct)
    {
        Console.Error.WriteLine($"Asking {WindowsUpdateSource.SourceName} about {devices.Count} devices...");
        var wua = new WindowsUpdateSource();
        try
        {
            await wua.SearchAsync(ct).ConfigureAwait(false);
            foreach (var device in devices)
            {
                candidates[device].AddRange(await wua.FindCandidatesAsync(device, platform, ct).ConfigureAwait(false));
            }
        }
        catch (SourceException ex)
        {
            notes.Add($"{WindowsUpdateSource.SourceName} failed: {ex.Message}");
            Console.Error.WriteLine($"Warning: {ex.Message}");
            return false;
        }

        foreach (string title in wua.SkippedTitles)
        {
            notes.Add($"{WindowsUpdateSource.SourceName} offer skipped, no version in its title: {title}");
        }

        return true;
    }

    /// <summary>
    /// The catalog only gets a small request budget per run (it rate-limits per client), spent on the most
    /// valuable devices first. Devices Windows Update already has an update for are left out. Once the budget
    /// is used up the remaining devices are marked "not checked" instead of waiting for it to refill.
    /// </summary>
    private static async Task AskCatalogAsync(
        List<Device> devices,
        TargetPlatform platform,
        Dictionary<Device, List<DriverCandidate>> candidates,
        Dictionary<Device, string> errors,
        HashSet<Device> notChecked,
        Action<string>? log,
        CancellationToken ct)
    {
        var queue = MicrosoftUpdateCatalogSource.BudgetOrder(devices.Where(d =>
            DriverRanker.Check(d, platform, candidates[d]).Status != UpdateStatus.UpdateAvailable));
        if (queue.Count == 0)
        {
            return;
        }

        var quota = CatalogQuota.Default();
        Console.Error.WriteLine($"Checking up to {queue.Count} devices in the {MicrosoftUpdateCatalogSource.SourceName} ({quota.Remaining} requests left in its limit)...");
        using var catalog = new MicrosoftUpdateCatalogSource(ResponseCache.Default("microsoft-catalog"), quota, log);
        for (int i = 0; i < queue.Count; i++)
        {
            var device = queue[i];
            try
            {
                candidates[device].AddRange(await catalog.FindCandidatesAsync(device, platform, ct).ConfigureAwait(false));
            }
            catch (SourceQuotaException ex)
            {
                log?.Invoke(ex.Message);
                notChecked.UnionWith(queue.Skip(i));
                break;
            }
            catch (SourceException ex)
            {
                errors[device] = ex.Message;
            }

            if (!Console.IsErrorRedirected)
            {
                Console.Error.Write($"\r{i + 1}/{queue.Count}");
            }
        }

        if (!Console.IsErrorRedirected)
        {
            Console.Error.WriteLine();
        }
    }

    internal static HardwareDump TakeDump() => new()
    {
        CreatedUtc = DateTimeOffset.UtcNow,
        ToolVersion = ProductInfo.Version,
        System = SystemInfoReader.Read(),
        Devices = DeviceScanner.Scan(),
    };

    /// <param name="NotChecked">The catalog's request budget ran out before this device's turn.</param>
    internal sealed record DeviceResult(Device Device, DeviceUpdateCheck? Check, string? Error, bool NotChecked);

    private static string StatusOf(DeviceResult r) =>
        r.Error is not null ? "error"
        : r.Check!.Status == UpdateStatus.UpdateAvailable ? "update-available"
        : r.NotChecked ? "not-checked"
        : r.Check.Status == UpdateStatus.UpToDate ? "up-to-date"
        : "not-found";

    internal static void PrintReport(DeviceResult[] results, List<string> notes)
    {
        var updates = results
            .Where(r => r.Check is { Status: UpdateStatus.UpdateAvailable })
            .OrderBy(r => r.Device.ClassDescription ?? r.Device.ClassName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (updates.Count > 0)
        {
            Console.WriteLine("Updates available:");
            foreach (var r in updates)
            {
                var check = r.Check!;
                var offer = check.Best!;
                var installed = check.Device.Driver is { } d
                    ? $"{d.Version ?? "?"} ({Date(d.Date)})"
                    : "no driver";
                Console.WriteLine($" {Truncate(check.Device.DisplayName).PadRight(NameWidth)}  {installed} -> {offer.Candidate.Version} ({Date(offer.Candidate.Date)})");
                Console.WriteLine($"     {offer.Candidate.Title}, {offer.Candidate.Source}, update {offer.Candidate.Id}");
                if (check.ManualOnly)
                {
                    Console.WriteLine("     Storage controller: manual install only.");
                }
            }

            Console.WriteLine();
        }

        var errors = results.Where(r => r.Error is not null).ToList();
        if (errors.Count > 0)
        {
            Console.WriteLine("Check failed for:");
            foreach (var r in errors)
            {
                Console.WriteLine($" {Truncate(r.Device.DisplayName).PadRight(NameWidth)}  {r.Error}");
            }

            Console.WriteLine();
        }

        foreach (string note in notes)
        {
            Console.WriteLine($"Note: {note}");
        }

        int upToDate = results.Count(r => StatusOf(r) == "up-to-date");
        int notFound = results.Count(r => StatusOf(r) == "not-found");
        int notChecked = results.Count(r => StatusOf(r) == "not-checked");
        Console.WriteLine($"{results.Length} devices: {updates.Count} updates, {upToDate} up to date, {notFound} no update offered, {errors.Count} failed.");
        if (notChecked > 0)
        {
            Console.WriteLine($"{notChecked} devices were not looked up in the {MicrosoftUpdateCatalogSource.SourceName} this time (it limits requests). Run the check again in 5 minutes to cover more of them.");
        }

        Console.WriteLine("Read-only check: nothing was downloaded or installed. Details: driverlift check --json");
    }

    private static CheckReport ToReport(HardwareDump dump, bool fromDump, TargetPlatform platform, DeviceResult[] results, List<string> notes) => new()
    {
        CreatedUtc = DateTimeOffset.UtcNow,
        ToolVersion = ProductInfo.Version,
        FromDump = fromDump ? dump.CreatedUtc : null,
        Platform = $"{platform.Architecture} {platform.MajorVersion}.{platform.MinorVersion}.{platform.Build}",
        Notes = notes.Count > 0 ? notes : null,
        Devices = results.Select(r => new DeviceReport
        {
            InstanceId = r.Device.InstanceId,
            Name = r.Device.DisplayName,
            ClassName = r.Device.ClassName,
            Status = StatusOf(r),
            Error = r.Error,
            ManualOnly = r.Check?.ManualOnly == true ? true : null,
            Installed = r.Device.Driver is { } d
                ? new InstalledReport(d.Version, Date(d.Date), d.Provider, d.InfPath, d.MatchingDeviceId)
                : null,
            Offer = r.Check?.Best is { } o ? ToCandidateReport(o.Candidate, o.MatchedId, null) : null,
            Rejected = r.Check is { Rejected.Count: > 0 } c
                ? c.Rejected.Select(x => ToCandidateReport(x.Candidate, null, x.Reason.ToString())).ToList()
                : null,
        }).ToList(),
    };

    private static CandidateReport ToCandidateReport(DriverCandidate c, string? matchedId, string? reason) =>
        new(c.Source, c.Id, c.Title, c.Version.ToString(), Date(c.Date), c.Provider, matchedId, reason, c.SizeBytes);

    private static string Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "?";

    private static string Truncate(string name) =>
        name.Length > NameWidth ? string.Concat(name.AsSpan(0, NameWidth - 3), "...") : name;
}

internal sealed record CheckReport
{
    public required DateTimeOffset CreatedUtc { get; init; }

    public required string ToolVersion { get; init; }

    /// <summary>Creation time of the dump the check ran on, when it ran on a saved dump.</summary>
    public DateTimeOffset? FromDump { get; init; }

    public required string Platform { get; init; }

    /// <summary>Source failures and skipped offers that don't belong to a single device.</summary>
    public IReadOnlyList<string>? Notes { get; init; }

    public required IReadOnlyList<DeviceReport> Devices { get; init; }
}

internal sealed record DeviceReport
{
    public required string InstanceId { get; init; }

    public required string Name { get; init; }

    public string? ClassName { get; init; }

    public required string Status { get; init; }

    public string? Error { get; init; }

    public bool? ManualOnly { get; init; }

    public InstalledReport? Installed { get; init; }

    public CandidateReport? Offer { get; init; }

    public IReadOnlyList<CandidateReport>? Rejected { get; init; }
}

internal sealed record InstalledReport(string? Version, string Date, string? Provider, string? InfPath, string? MatchingDeviceId);

internal sealed record CandidateReport(
    string Source,
    string Id,
    string Title,
    string Version,
    string Date,
    string? Provider,
    string? MatchedId,
    string? RejectReason,
    long? SizeBytes);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CheckReport))]
internal sealed partial class CheckJsonContext : JsonSerializerContext;
