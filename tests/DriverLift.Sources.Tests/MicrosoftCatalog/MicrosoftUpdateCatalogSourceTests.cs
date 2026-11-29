using System.Net;
using DriverLift.Core.Drivers;
using DriverLift.Core.Inf;
using DriverLift.Sources.MicrosoftCatalog;

namespace DriverLift.Sources.Tests.MicrosoftCatalog;

public class MicrosoftUpdateCatalogSourceTests
{
    private static readonly TargetPlatform _win11 = new("amd64", 10, 0, 26300);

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
        using var source = new MicrosoftUpdateCatalogSource(new CatalogClient(handler));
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
    public async Task FindCandidates_SameQueryTwice_FetchedOnce()
    {
        var handler = RecordedCatalog();
        using var source = new MicrosoftUpdateCatalogSource(new CatalogClient(handler));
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
            using (var source = new MicrosoftUpdateCatalogSource(new CatalogClient(first, cache)))
            {
                await source.FindCandidatesAsync(Fixtures.DevPcAx210(), _win11, TestContext.Current.CancellationToken);
            }

            var second = new FakeHandler(_ => throw new InvalidOperationException("network used"));
            using (var source = new MicrosoftUpdateCatalogSource(new CatalogClient(second, cache)))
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
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Client_NonOkStatus_Throws(HttpStatusCode status)
    {
        using var client = new CatalogClient(new FakeHandler(_ => new HttpResponseMessage(status)));

        await Assert.ThrowsAsync<SourceException>(() =>
            client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("https://evil.example/Search.aspx")]
    [InlineData("http://www.catalog.update.microsoft.com/Search.aspx")]
    public async Task Client_RefusesUrlsOutsideTheAllowlist(string url)
    {
        var handler = new FakeHandler(_ => FakeHandler.Html("x"));
        using var client = new CatalogClient(handler);

        await Assert.ThrowsAsync<SourceException>(() => client.GetAsync(url, html => html, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Client_RetriesOnceOnNetworkError()
    {
        int calls = 0;
        using var client = new CatalogClient(new FakeHandler(_ =>
            ++calls == 1 ? throw new HttpRequestException("reset") : FakeHandler.Html("ok")));

        Assert.Equal("ok", await client.GetAsync("Search.aspx?q=x", html => html, TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
    }
}
