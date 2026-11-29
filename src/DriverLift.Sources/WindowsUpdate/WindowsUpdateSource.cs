using System.Text.RegularExpressions;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Sources.WindowsUpdate;

/// <summary>
/// Windows Update Agent, the first source: one search returns the drivers Windows Update offers this PC,
/// with no per-device requests and no quota. Only valid for the PC DriverLift runs on (not for a saved dump).
/// </summary>
public sealed partial class WindowsUpdateSource : IDriverSource
{
    public const string SourceName = "Windows Update";

    private readonly Func<CancellationToken, Task<IReadOnlyList<WuaDriverUpdate>>> _search;
    private readonly Lock _lock = new();
    private Task<IReadOnlyList<WuaDriverUpdate>>? _updates;

    public WindowsUpdateSource()
        : this(WuaSearcher.SearchAsync)
    {
    }

    internal WindowsUpdateSource(Func<CancellationToken, Task<IReadOnlyList<WuaDriverUpdate>>> search)
    {
        _search = search;
    }

    public string Name => SourceName;

    private readonly List<string> _skippedTitles = [];

    /// <summary>
    /// Offers for devices asked about so far that were dropped for lack of a version or date in the title
    /// (e.g. "LeMobile - Other hardware - Android ADB Interface").
    /// </summary>
    public IReadOnlyList<string> SkippedTitles
    {
        get
        {
            lock (_lock)
            {
                return [.. _skippedTitles];
            }
        }
    }

    /// <summary>Runs the single search. <see cref="FindCandidatesAsync"/> starts it too; awaiting this first just front-loads the wait.</summary>
    public Task SearchAsync(CancellationToken cancellationToken) => UpdatesAsync(cancellationToken);

    private Task<IReadOnlyList<WuaDriverUpdate>> UpdatesAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return _updates ??= _search(cancellationToken);
        }
    }

    public async Task<IReadOnlyList<DriverCandidate>> FindCandidatesAsync(Device device, TargetPlatform platform, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(platform);

        var updates = await UpdatesAsync(cancellationToken).ConfigureAwait(false);
        var ids = DriverRanker.UsableIds(device);
        var candidates = new List<DriverCandidate>();

        // WHY match here: WUA also offers drivers for devices that are not plugged in right now (phantoms),
        // and those are not part of the check.
        foreach (var update in updates.Where(u => u.HardwareIds.Any(h => ids.Contains(h, StringComparer.OrdinalIgnoreCase))))
        {
            if (ToCandidate(update, platform) is { } candidate)
            {
                candidates.Add(candidate);
            }
            else
            {
                lock (_lock)
                {
                    if (!_skippedTitles.Contains(update.Title))
                    {
                        _skippedTitles.Add(update.Title);
                    }
                }
            }
        }

        return candidates;
    }

    /// <summary>Null when the title carries no version: without one "newer" can't be proven, so it's never offered.</summary>
    internal static DriverCandidate? ToCandidate(WuaDriverUpdate update, TargetPlatform platform)
    {
        if (VersionFromTitle(update.Title) is not { } version || update.Date is not { } date)
        {
            return null;
        }

        return new DriverCandidate
        {
            Source = SourceName,
            Id = update.UpdateId,
            Title = update.Title,
            Version = version,
            Date = date,
            Provider = update.Provider,
            Manufacturer = update.Manufacturer,
            Class = update.Class,
            // WHY the running platform: Windows Update only returns updates applicable to this PC, so the
            // architecture and OS build already match. The ranker still checks IDs and versions.
            Architectures = [platform.Architecture],
            MinOsBuild = platform.Build,
            HardwareIds = update.HardwareIds,
        };
    }

    /// <summary>
    /// WUA has no version property (checked 2026-11-29), but driver titles end with it in one of two forms:
    /// "Intel Corporation - Bluetooth - 22.30.0.4" or "Intel net Driver Update (24.30.1.1)".
    /// </summary>
    internal static DriverVersion? VersionFromTitle(string title)
    {
        try
        {
            var m = TitleVersion().Match(title);
            return m.Success ? DriverVersion.ParseOrNull(m.Groups["v"].Value) : null;
        }
        catch (RegexMatchTimeoutException)
        {
            // Treated like a title without a version: the offer is skipped, the check goes on.
            return null;
        }
    }

    [GeneratedRegex("""(?:\s-\s|\()(?<v>\d+(?:\.\d+){1,3})\)?\s*$""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TitleVersion();
}
