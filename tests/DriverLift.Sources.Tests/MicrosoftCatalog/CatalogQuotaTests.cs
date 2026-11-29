using DriverLift.Sources.MicrosoftCatalog;

namespace DriverLift.Sources.Tests.MicrosoftCatalog;

public class CatalogQuotaTests
{
    private sealed class Clock
    {
        public DateTime Now { get; set; } = new(2026, 11, 29, 6, 0, 0, DateTimeKind.Utc);
    }

    [Fact]
    public void Budget_RefillsAsTheWindowSlides()
    {
        var clock = new Clock();
        var quota = new CatalogQuota(utcNow: () => clock.Now);

        for (int i = 0; i < CatalogQuota.MaxRequests; i++)
        {
            Assert.True(quota.TryTake());
            clock.Now += TimeSpan.FromSeconds(1);
        }

        Assert.False(quota.TryTake());
        Assert.Equal(0, quota.Remaining);

        // The first request leaves the window 5 minutes after it was sent, freeing one slot.
        clock.Now = new DateTime(2026, 11, 29, 6, 5, 0, DateTimeKind.Utc);
        Assert.Equal(1, quota.Remaining);
        Assert.True(quota.TryTake());
        Assert.False(quota.TryTake());
    }

    [Fact]
    public void Busy_BlocksForAFullWindow()
    {
        var clock = new Clock();
        var quota = new CatalogQuota(utcNow: () => clock.Now);

        quota.MarkBusy();
        clock.Now += CatalogQuota.Window - TimeSpan.FromSeconds(1);
        Assert.False(quota.TryTake());

        clock.Now += TimeSpan.FromSeconds(1);
        Assert.True(quota.TryTake());
    }

    [Fact]
    public void State_IsSharedWithTheNextRun()
    {
        string path = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"), "quota.txt");
        try
        {
            var clock = new Clock();
            var first = new CatalogQuota(path, () => clock.Now);
            Assert.True(first.TryTake());
            Assert.True(first.TryTake());

            var second = new CatalogQuota(path, () => clock.Now);
            Assert.Equal(CatalogQuota.MaxRequests - 2, second.Remaining);

            second.MarkBusy();
            Assert.Equal(0, new CatalogQuota(path, () => clock.Now).Remaining);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void State_FromAClockSetBackIsIgnored()
    {
        string path = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"), "quota.txt");
        try
        {
            var clock = new Clock();
            var first = new CatalogQuota(path, () => clock.Now);
            while (first.TryTake())
            {
            }

            first.MarkBusy();

            // A day earlier: entries "from the future" must not lock the catalog out.
            clock.Now -= TimeSpan.FromDays(1);
            Assert.Equal(CatalogQuota.MaxRequests, new CatalogQuota(path, () => clock.Now).Remaining);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public void State_GarbageFileMeansFullBudget()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "quota.txt");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllLines(path, ["request x", "blocked-until -5", "nonsense", "request 99999999999999999999"]);

            Assert.Equal(CatalogQuota.MaxRequests, new CatalogQuota(path).Remaining);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
