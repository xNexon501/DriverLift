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
using DriverLift.Windows;

namespace DriverLift.Cli;

/// <summary><c>driverlift check</c>: read-only update check (Stage 2). Never downloads or installs a driver.</summary>
internal static class CheckCommand
{
    private const int MaxParallelDevices = 4;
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

        var devices = dump.Devices.Where(d => d.HardwareIds.Count > 0).ToList();
        Console.Error.WriteLine($"Checking {devices.Count} devices against the {MicrosoftUpdateCatalogSource.SourceName}...");

        Action<string>? log = verbose
            ? message => Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:HH:mm:ss} {message}"))
            : null;
        using var source = new MicrosoftUpdateCatalogSource(ResponseCache.Default("microsoft-catalog"), log);
        var results = new DeviceResult[devices.Count];
        int done = 0;
        try
        {
            await Parallel.ForAsync(0, devices.Count, new ParallelOptions { MaxDegreeOfParallelism = MaxParallelDevices, CancellationToken = cancel.Token }, async (i, ct) =>
            {
                var device = devices[i];
                try
                {
                    var candidates = await source.FindCandidatesAsync(device, platform, ct).ConfigureAwait(false);
                    results[i] = new DeviceResult(device, DriverRanker.Check(device, platform, candidates), null);
                }
                catch (SourceException ex)
                {
                    results[i] = new DeviceResult(device, null, ex.Message);
                }

                int n = Interlocked.Increment(ref done);
                if (!Console.IsErrorRedirected)
                {
                    Console.Error.Write($"\r{n}/{devices.Count}");
                }
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine("Cancelled.");
            return 130;
        }

        if (!Console.IsErrorRedirected)
        {
            Console.Error.WriteLine();
        }

        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(ToReport(dump, dumpPath is not null, platform, results), _json.CheckReport));
        }
        else
        {
            PrintReport(results);
        }

        return results.Any(r => r.Error is not null) ? 3 : 0;
    }

    private static HardwareDump TakeDump() => new()
    {
        CreatedUtc = DateTimeOffset.UtcNow,
        ToolVersion = ProductInfo.Version,
        System = SystemInfoReader.Read(),
        Devices = DeviceScanner.Scan(),
    };

    private sealed record DeviceResult(Device Device, DeviceUpdateCheck? Check, string? Error);

    private static void PrintReport(DeviceResult[] results)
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

        int upToDate = results.Count(r => r.Check?.Status == UpdateStatus.UpToDate);
        int notFound = results.Count(r => r.Check?.Status == UpdateStatus.NotFound);
        Console.WriteLine($"{results.Length} devices checked: {updates.Count} updates, {upToDate} up to date, {notFound} not in the catalog, {errors.Count} failed.");
        Console.WriteLine("Read-only check: nothing was downloaded or installed. Details: driverlift check --json");
    }

    private static CheckReport ToReport(HardwareDump dump, bool fromDump, TargetPlatform platform, DeviceResult[] results) => new()
    {
        CreatedUtc = DateTimeOffset.UtcNow,
        ToolVersion = ProductInfo.Version,
        FromDump = fromDump ? dump.CreatedUtc : null,
        Platform = $"{platform.Architecture} {platform.MajorVersion}.{platform.MinorVersion}.{platform.Build}",
        Devices = results.Select(r => new DeviceReport
        {
            InstanceId = r.Device.InstanceId,
            Name = r.Device.DisplayName,
            ClassName = r.Device.ClassName,
            Status = r.Error is not null ? "error" : r.Check!.Status switch
            {
                UpdateStatus.UpdateAvailable => "update-available",
                UpdateStatus.UpToDate => "up-to-date",
                _ => "not-found",
            },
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
