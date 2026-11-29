using System.Globalization;

namespace DriverLift.Sources.MicrosoftCatalog;

/// <summary>
/// Client-side mirror of the catalog's request quota, so DriverLift never runs into it. WHY: measured
/// 2026-11-29, the catalog allows about 19 requests in a ~270 s sliding window per client; past that it
/// answers every request with a "busy" page for minutes, and those busy answers count against the quota
/// too, so retrying only keeps the block alive. 18 per 5 minutes leaves a margin on both numbers.
/// Request times are kept on disk so two checks in a row share one budget.
/// </summary>
public sealed class CatalogQuota
{
    public const int MaxRequests = 18;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    /// <summary>The state file holds at most a few dozen short lines; anything bigger is not ours.</summary>
    private const long MaxFileBytes = 64 * 1024;

    private readonly string? _path;
    private readonly Func<DateTime> _utcNow;
    private readonly Lock _lock = new();
    private readonly List<DateTime> _starts = [];
    private DateTime _blockedUntil = DateTime.MinValue;

    /// <param name="path">State file, or null to keep the state in memory only.</param>
    /// <param name="utcNow">Clock, for tests.</param>
    public CatalogQuota(string? path = null, Func<DateTime>? utcNow = null)
    {
        _path = path;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        Load();
    }

    /// <summary><c>%LOCALAPPDATA%\DriverLift\cache\microsoft-catalog-quota.txt</c>.</summary>
    public static CatalogQuota Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriverLift", "cache", "microsoft-catalog-quota.txt"));

    /// <summary>Requests that can still be sent right now without waiting.</summary>
    public int Remaining
    {
        get
        {
            lock (_lock)
            {
                var now = _utcNow();
                Prune(now);
                return now < _blockedUntil ? 0 : MaxRequests - _starts.Count;
            }
        }
    }

    /// <summary>Records one request about to be sent, or returns false when the budget is used up.</summary>
    public bool TryTake()
    {
        lock (_lock)
        {
            var now = _utcNow();
            Prune(now);
            if (now < _blockedUntil || _starts.Count >= MaxRequests)
            {
                return false;
            }

            _starts.Add(now);
            Save();
            return true;
        }
    }

    /// <summary>The catalog answered "busy": send nothing for a full window.</summary>
    public void MarkBusy()
    {
        lock (_lock)
        {
            _blockedUntil = _utcNow() + Window;
            Save();
        }
    }

    private void Prune(DateTime now) =>
        // WHY also drop future entries: a clock set back must not lock the catalog out until it catches up.
        _starts.RemoveAll(t => now - t >= Window || t > now + Window);

    private void Load()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return;
            }

            foreach (string line in File.ReadAllLines(_path))
            {
                string[] parts = line.Split(' ', 2);
                if (parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
                    && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks)
                {
                    var time = new DateTime(ticks, DateTimeKind.Utc);
                    if (parts[0] == "request")
                    {
                        _starts.Add(time);
                    }
                    else if (parts[0] == "blocked-until")
                    {
                        _blockedUntil = time;
                    }
                }
            }

            var now = _utcNow();
            Prune(now);
            if (_blockedUntil > now + Window)
            {
                _blockedUntil = DateTime.MinValue;
            }
        }
        catch (IOException)
        {
            // Unreadable state: start with a full budget. The catalog's busy page is still handled.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var lines = _starts.Select(t => string.Create(CultureInfo.InvariantCulture, $"request {t.Ticks}"))
                .Append(string.Create(CultureInfo.InvariantCulture, $"blocked-until {_blockedUntil.Ticks}"));
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllLines(temp, lines);
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException)
        {
            // Not saved: only the next run's budget is less accurate.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
