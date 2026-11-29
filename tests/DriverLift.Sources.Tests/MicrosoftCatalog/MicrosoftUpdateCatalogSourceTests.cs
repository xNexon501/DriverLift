using System.Net;
using System.Text.RegularExpressions;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Sources.MicrosoftCatalog;

namespace DriverLift.Sources.Tests.MicrosoftCatalog;

public class MicrosoftUpdateCatalogSourceTests
{
    private static readonly TargetPlatform _win11 = new("amd64", 10, 0, 26300);

    /// <summary>No pacing, so tests stay fast.</summary>
    private static CatalogClient FastClient(FakeHandler handler, ResponseCache? cache = null, CatalogQuota? quota = null) =>
        new(handler, cache, TimeSpan.Zero, quota);

    [Fact]
    public async Task Client_BusyPage_NoRetryNothingCachedAndCatalogBlocked()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new ResponseCache(dir, TimeSpan.FromHours(1));
            var handler = new FakeHandler(_ => FakeHandler.Html(Fixtures.SearchBusy));
            using var client = FastClient(handler, cache);
            var ct = TestContext.Current.CancellationToken;

            await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=x", CatalogParser.ParseSearch, ct));
            Assert.Single(handler.Requests);
            Assert.False(cache.TryGet(new Uri(CatalogClient.BaseUri, "Search.aspx?q=x").AbsoluteUri, out _));

            // Busy answers count against the quota, so the next request is not even sent.
            await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=y", CatalogParser.ParseSearch, ct));
            Assert.Single(handler.Requests);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Client_StopsAtTheBudgetWithoutSending()
    {
        var handler = new FakeHandler(_ => FakeHandler.Html("ok"));
        using var client = FastClient(handler);
        var ct = TestContext.Current.CancellationToken;

        for (int i = 0; i < CatalogQuota.MaxRequests; i++)
        {
            await client.GetAsync($"Search.aspx?q={i}", html => html, ct);
        }

        await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=last", html => html, ct));
        Assert.Equal(CatalogQuota.MaxRequests, handler.Requests.Count);
    }

    [Fact]
    public async Task Client_CacheHitsCostNoBudget()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new ResponseCache(dir, TimeSpan.FromHours(1));
            var handler = new FakeHandler(_ => FakeHandler.Html("ok"));
            var quota = new CatalogQuota();
            using var client = FastClient(handler, cache, quota);
            var ct = TestContext.Current.CancellationToken;

            await client.GetAsync("Search.aspx?q=x", html => html, ct);
            await client.GetAsync("Search.aspx?q=x", html => html, ct);

            Assert.Single(handler.Requests);
            Assert.Equal(CatalogQuota.MaxRequests - 1, quota.Remaining);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Client_PacesRequestStarts()
    {
        var handler = new FakeHandler(_ => FakeHandler.Html("ok"));
        using var client = new CatalogClient(handler, minInterval: TimeSpan.FromMilliseconds(100));
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(i =>
            client.GetAsync($"Search.aspx?q={i}", html => html, TestContext.Current.CancellationToken)));

        // Four starts 100 ms apart: the last one can't begin before 300 ms.
        Assert.True(sw.ElapsedMilliseconds >= 290, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Client_NeverHasMoreThanOneRequestInFlight()
    {
        int inFlight = 0, maxInFlight = 0;
        var handler = new FakeHandler(_ =>
        {
            int now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref maxInFlight, now);
            Thread.Sleep(50);
            Interlocked.Decrement(ref inFlight);
            return FakeHandler.Html("ok");
        });
        using var client = new CatalogClient(handler, minInterval: TimeSpan.Zero);

        // Task.Run: the fake handler blocks, so without it the callers would run one after another anyway.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() =>
            client.GetAsync($"Search.aspx?q={i}", html => html, TestContext.Current.CancellationToken))));

        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal(1, maxInFlight);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    /// <summary>The catalog as recorded: the AX210 SUBSYS search, an empty search for anything else, one details page.</summary>
    private static FakeHandler RecordedCatalog() => new(uri =>
    {
        string url = Uri.UnescapeDataString(uri.PathAndQuery);
        if (url.StartsWith("/Search.aspx", StringComparison.Ordinal))
        {
            bool ax210 = url.Contains($"q={Fixtures.Ax210Subsys}&scol=", StringComparison.OrdinalIgnoreCase);
            return FakeHandler.Html(ax210 ? Fixtures.SearchAx210 : Fixtures.SearchNoResults);
        }

        return url.EndsWith(Fixtures.Ax210UpdateId, StringComparison.OrdinalIgnoreCase)
            ? FakeHandler.Html(Fixtures.DetailsAx210)
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    });

    [Fact]
    public void QueryIds_StopAtTheInstalledDriversMatch()
    {
        // Installed driver matched on ...&SUBSYS_00208086 (index 1), so the REV ID and that one are searched.
        var ids = MicrosoftUpdateCatalogSource.QueryIds(Fixtures.DevPcAx210());

        Assert.Equal([Fixtures.DevPcAx210().HardwareIds[0], Fixtures.Ax210Subsys], ids);
    }

    [Fact]
    public void QueryIds_SkipsIdsWithBraces()
    {
        var device = Fixtures.DevPcAx210() with
        {
            Driver = null,
            HardwareIds = ["BTHENUM\\{0000111e-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&2024", "BTHENUM\\Plain"],
            CompatibleIds = [],
        };

        Assert.Equal(["BTHENUM\\Plain"], MicrosoftUpdateCatalogSource.QueryIds(device));
    }

    [Fact]
    public void QueryIds_DeviceWithoutDriver_CappedAndIncludesCompatibleIds()
    {
        var device = Fixtures.DevPcAx210() with { Driver = null };

        var ids = MicrosoftUpdateCatalogSource.QueryIds(device);

        Assert.Equal(MicrosoftUpdateCatalogSource.MaxQueriesPerDevice, ids.Count);
    }

    [Fact]
    public async Task FindCandidates_UpToDateDevice_ReadsOneDetailsPage()
    {
        var handler = RecordedCatalog();
        using var source = new MicrosoftUpdateCatalogSource(FastClient(handler));
        var device = Fixtures.DevPcAx210();

        var candidates = await source.FindCandidatesAsync(device, _win11, TestContext.Current.CancellationToken);

        var candidate = Assert.Single(candidates);
        Assert.Equal(Fixtures.Ax210UpdateId, candidate.Id);
        Assert.Equal(new DriverVersion(24, 40, 0, 4), candidate.Version);
        Assert.Equal(26100, candidate.MinOsBuild);
        Assert.Equal(MicrosoftUpdateCatalogSource.SourceName, candidate.Source);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, u => Assert.Equal("https://www.catalog.update.microsoft.com", u.GetLeftPart(UriPartial.Authority)));

        // The installed driver is exactly this version: the ranker reports the device as up to date.
        Assert.Equal(UpdateStatus.UpToDate, DriverRanker.Check(device, _win11, candidates).Status);
    }

    [Fact]
    public async Task FindCandidates_StopsSearchingAtTheFirstIdWithResults()
    {
        var handler = RecordedCatalog();
        using var source = new MicrosoftUpdateCatalogSource(FastClient(handler));
        var device = Fixtures.DevPcAx210() with { Driver = null, HardwareIds = [Fixtures.Ax210Subsys, "PCI\\VEN_8086&DEV_2725"] };

        await source.FindCandidatesAsync(device, _win11, TestContext.Current.CancellationToken);

        // One search that found rows, one details page: the second ID is never searched.
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Client_SameRequestBusyTwiceInARow_IsSkippedWithoutSending()
    {
        var now = new DateTime(2026, 11, 29, 6, 0, 0, DateTimeKind.Utc);
        var quota = new CatalogQuota(utcNow: () => now);
        var handler = new FakeHandler(_ => FakeHandler.Html(Fixtures.SearchBusy));
        using var client = FastClient(handler, quota: quota);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=x", CatalogParser.ParseSearch, ct));
        now += CatalogQuota.Window;
        await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=x", CatalogParser.ParseSearch, ct));
        now += CatalogQuota.Window;

        await Assert.ThrowsAsync<CatalogRequestSkippedException>(() => client.GetAsync("Search.aspx?q=x", CatalogParser.ParseSearch, ct));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(CatalogQuota.MaxRequests, quota.Remaining);
    }

    [Fact]
    public async Task FindCandidates_SkippedSearch_MovesOnToTheNextId()
    {
        var now = new DateTime(2026, 11, 29, 6, 0, 0, DateTimeKind.Utc);
        var quota = new CatalogQuota(utcNow: () => now);
        var device = Fixtures.DevPcAx210();
        string revUrl = new Uri(CatalogClient.BaseUri, MicrosoftUpdateCatalogSource.SearchUrl(device.HardwareIds[0])).AbsoluteUri;
        quota.MarkBusy(revUrl);
        quota.MarkBusy(revUrl);
        now += CatalogQuota.Window;

        var handler = RecordedCatalog();
        using var source = new MicrosoftUpdateCatalogSource(FastClient(handler, quota: quota));
        var candidates = await source.FindCandidatesAsync(device, _win11, TestContext.Current.CancellationToken);

        Assert.Single(candidates);
        Assert.DoesNotContain(handler.Requests, u => u.AbsoluteUri == revUrl);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void BudgetOrder_ProblemsFirstThenPriorityOemClassesNeverInbox()
    {
        var devPc = Fixtures.DevPcDevices();
        var withProblem = devPc.First(d => d.Driver is { InfPath: { } p } && !p.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) with { ProblemCode = 10 };

        var order = MicrosoftUpdateCatalogSource.BudgetOrder([.. devPc, withProblem]);

        static bool NeedsDriver(Device d) => d.Driver is null || d.ProblemCode is > 0;
        int problems = order.TakeWhile(NeedsDriver).Count();
        Assert.Contains(withProblem, order.Take(problems));
        var rest = order.Skip(problems).ToList();
        Assert.DoesNotContain(rest, NeedsDriver);
        Assert.NotEmpty(rest);
        Assert.All(rest, d => Assert.StartsWith("oem", d.Driver!.InfPath!, StringComparison.OrdinalIgnoreCase));
        string[] priority = ["Net", "Display", "MEDIA", "Bluetooth"];
        int lastPriority = rest.FindLastIndex(d => priority.Contains(d.ClassName, StringComparer.OrdinalIgnoreCase));
        int firstOther = rest.FindIndex(d => !priority.Contains(d.ClassName, StringComparer.OrdinalIgnoreCase));
        Assert.True(lastPriority < firstOther, "priority classes come before other OEM drivers");
    }

    [Fact]
    public async Task FindCandidates_SameQueryTwice_FetchedOnce()
    {
        var handler = RecordedCatalog();
        using var source = new MicrosoftUpdateCatalogSource(FastClient(handler));
        var device = Fixtures.DevPcAx210();

        await source.FindCandidatesAsync(device, _win11, TestContext.Current.CancellationToken);
        await source.FindCandidatesAsync(device, _win11, TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public void SelectForDetails_PrefersNewerVersionsAndCapsRequests()
    {
        var rows = CatalogParser.ParseSearch(Fixtures.SearchAx210)
            .Select(r => (Row: r, MinBuild: CatalogProducts.MinBuild(r.Products)))
            .ToList();
        var device = Fixtures.DevPcAx210();
        var older = device with { Driver = device.Driver! with { Version = "24.20.0.4" } };

        var selected = MicrosoftUpdateCatalogSource.SelectForDetails(rows, older, _win11);

        Assert.InRange(selected.Count, 1, MicrosoftUpdateCatalogSource.MaxDetailsPerDevice);
        Assert.All(selected, s => Assert.True(DriverVersion.ParseOrNull(s.Row.Version) > new DriverVersion(24, 20, 0, 4)));
        Assert.Equal("24.40.0.4", selected[0].Row.Version);
    }

    [Fact]
    public void SelectForDetails_SkipsRowsForNewerOrUnknownWindows()
    {
        var rows = CatalogParser.ParseSearch(Fixtures.SearchAx210)
            .Select(r => (Row: r, MinBuild: CatalogProducts.MinBuild(r.Products)))
            .ToList();
        var windows10 = new TargetPlatform("amd64", 10, 0, 19045);

        var selected = MicrosoftUpdateCatalogSource.SelectForDetails(rows, Fixtures.DevPcAx210() with { Driver = null }, windows10);

        Assert.All(selected, s => Assert.True(s.MinBuild <= 19045));
    }

    [Fact]
    public async Task Cache_SecondRunNeedsNoNetwork()
    {
        string dir = Path.Combine(Path.GetTempPath(), "DriverLift.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new ResponseCache(dir, TimeSpan.FromHours(1));
            var first = RecordedCatalog();
            using (var source = new MicrosoftUpdateCatalogSource(FastClient(first, cache)))
            {
                await source.FindCandidatesAsync(Fixtures.DevPcAx210(), _win11, TestContext.Current.CancellationToken);
            }

            var second = new FakeHandler(_ => throw new InvalidOperationException("network used"));
            using (var source = new MicrosoftUpdateCatalogSource(FastClient(second, cache)))
            {
                var candidates = await source.FindCandidatesAsync(Fixtures.DevPcAx210(), _win11, TestContext.Current.CancellationToken);
                Assert.Single(candidates);
            }

            Assert.Equal(3, first.Requests.Count);
            Assert.Empty(second.Requests);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Client_NonOkStatus_Throws(HttpStatusCode status)
    {
        using var client = FastClient(new FakeHandler(_ => new HttpResponseMessage(status)));

        var ex = await Assert.ThrowsAsync<SourceException>(() =>
            client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
        Assert.IsNotType<SourceQuotaException>(ex);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Client_OversizedResponse_FailsWithoutRetry(bool lengthKnown)
    {
        byte[] page = new byte[CatalogClient.MaxResponseBytes + 1];
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = lengthKnown ? new ByteArrayContent(page) : new StreamContent(new UnseekableStream(page)),
        });
        using var client = FastClient(handler);

        var ex = await Assert.ThrowsAsync<SourceException>(() =>
            client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
        Assert.IsNotType<SourceQuotaException>(ex);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Client_ReadsAPageAtTheSizeLimit()
    {
        string page = new('x', CatalogClient.MaxResponseBytes);
        using var client = FastClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnseekableStream(System.Text.Encoding.UTF8.GetBytes(page))),
        }));

        Assert.Equal(page, await client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
    }

    /// <summary>A body without a known length, like a chunked response.</summary>
    private sealed class UnseekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public async Task Client_ParserTimeout_IsASourceError()
    {
        using var client = FastClient(new FakeHandler(_ => FakeHandler.Html("ok")));

        var ex = await Assert.ThrowsAsync<SourceException>(() => client.GetAsync<string>(
            "Search.aspx?q=x", _ => throw new RegexMatchTimeoutException(), TestContext.Current.CancellationToken));
        Assert.IsType<RegexMatchTimeoutException>(ex.InnerException);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Client_SlowDownStatus_BlocksLikeABusyPage(HttpStatusCode status)
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(status));
        using var client = FastClient(handler);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=x", html => html, ct));
        await Assert.ThrowsAsync<SourceQuotaException>(() => client.GetAsync("Search.aspx?q=y", html => html, ct));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("https://evil.example/Search.aspx")]
    [InlineData("http://www.catalog.update.microsoft.com/Search.aspx")]
    public async Task Client_RefusesUrlsOutsideTheAllowlist(string url)
    {
        var handler = new FakeHandler(_ => FakeHandler.Html("x"));
        using var client = FastClient(handler);

        await Assert.ThrowsAsync<SourceException>(() => client.GetAsync(url, html => html, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Client_RetriesOnceOnNetworkError()
    {
        int calls = 0;
        using var client = FastClient(new FakeHandler(_ =>
            ++calls == 1 ? throw new HttpRequestException("reset") : FakeHandler.Html("ok")));

        Assert.Equal("ok", await client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
    }
}
