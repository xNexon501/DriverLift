using DriverLift.Core.Inf;

namespace DriverLift.Core.Tests.Inf;

/// <summary>
/// Parses every INF Windows ships in C:\Windows\INF. Real INFs can't be committed (third-party files),
/// so this is how the parser meets a large real-world corpus. Local only: skipped in CI and off Windows.
/// </summary>
public class InboxInfSmokeTests
{
    [Fact]
    public void ParsesEveryInboxInf()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true", "Local-only corpus test.");
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
        Assert.SkipUnless(Directory.Exists(dir), "No Windows INF directory on this machine.");

        var failures = new List<string>();
        int withModels = 0;
        var platform = new TargetPlatform("amd64", 10, 0, Environment.OSVersion.Version.Build);
        string[] files = Directory.GetFiles(dir, "*.inf");
        foreach (string path in files)
        {
            try
            {
                var inf = DriverInf.Load(path);
                if (inf.GetModels(platform).Count > 0)
                {
                    withModels++;
                }
            }
            catch (Exception ex) when (ex is InfFormatException or IOException or UnauthorizedAccessException)
            {
                failures.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        Assert.True(files.Length > 100, $"Only {files.Length} INFs found.");
        Assert.Empty(failures);

        // Most inbox INFs install devices; if almost none yield models, decoration selection is broken.
        Assert.True(withModels > files.Length / 3, $"Only {withModels} of {files.Length} INFs yielded models.");
    }
}
