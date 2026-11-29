using DriverLift.Core.Inf;

namespace DriverLift.Windows.Tests;

/// <summary>
/// Cross-checks the INF parser against what Windows actually installed: for every device with a driver,
/// the INF in C:\Windows\INF, read for this machine's platform, must list the ID the driver matched on.
/// That exercises string expansion, manufacturer decorations and models-section selection on real files.
/// Local only: CI runners have few devices and the test adds nothing there.
/// </summary>
public class InstalledInfSmokeTests
{
    [Fact]
    public void InstalledInf_ListsMatchingDeviceId()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Local-only test.");

        var platform = TargetPlatform.FromSystemInfo(SystemInfoReader.Read())!;
        string infDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
        var cache = new Dictionary<string, IReadOnlyList<InfModel>>(StringComparer.OrdinalIgnoreCase);
        var misses = new List<string>();
        int checkedCount = 0;

        foreach (var device in DeviceScanner.Scan())
        {
            if (device.Driver is not { InfPath: { } infName, MatchingDeviceId: { } matched })
            {
                continue;
            }

            string path = Path.Combine(infDir, infName);
            if (!File.Exists(path))
            {
                continue;
            }

            if (!cache.TryGetValue(infName, out var models))
            {
                models = DriverInf.Load(path).GetModels(platform);
                cache[infName] = models;
            }

            checkedCount++;
            bool found = models.Any(m => m.DeviceIds.Contains(matched, StringComparer.OrdinalIgnoreCase));
            if (!found)
            {
                misses.Add($"{infName}: {matched} ({device.DisplayName})");
            }
        }

        Assert.True(checkedCount > 10, $"Only {checkedCount} devices checked.");
        Assert.Empty(misses);
    }
}
