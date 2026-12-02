using System.Text.Json;
using DriverLift.Core.Gpu;
using DriverLift.Sources.Gpu;

namespace DriverLift.Sources.Tests.Gpu;

public class NvidiaLookupTests
{
    // RTX 4070 desktop.
    private static readonly PciDeviceId _rtx4070 = new(0x10DE, 0x2786, null, null, 0xA1);

    [Fact]
    public void Parse_GameReadyDesktop()
    {
        var offer = NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2786-desktop-gameready.json"), GpuChannel.GameReady);

        Assert.NotNull(offer);
        Assert.Equal(GpuVendor.Nvidia, offer.Vendor);
        Assert.Equal(GpuChannel.GameReady, offer.Channel);
        Assert.Equal("GeForce Game Ready Driver", offer.Title);
        Assert.Equal("621.40", offer.Version);
        Assert.Equal(new DateOnly(2026, 11, 24), offer.Date);
        Assert.Equal(
            "https://us.download.nvidia.com/Windows/621.40/621.40-desktop-win10-win11-64bit-international-dch-whql.exe",
            offer.DownloadUrl!.AbsoluteUri);
        Assert.Equal("https://www.nvidia.com/en-us/drivers/details/288689/", offer.ReleaseNotesUrl?.AbsoluteUri);
        Assert.True(offer.IsWhql);
    }

    [Fact]
    public void Parse_Studio()
    {
        var offer = NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2786-desktop-studio.json"), GpuChannel.Studio);

        Assert.Equal("NVIDIA Studio Driver", offer?.Title);
        Assert.Contains("-nsd-", offer!.DownloadUrl!.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_NotebookInstaller()
    {
        var offer = NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2860-notebook-gameready.json"), GpuChannel.GameReady);

        Assert.Contains("-notebook-", offer?.DownloadUrl?.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_WrongChannel_IsNoOffer() =>
        Assert.Null(NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2786-desktop-gameready.json"), GpuChannel.Studio));

    [Fact]
    public void Parse_UnknownDevice_IsNoOffer() =>
        Assert.Null(NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-ffff-unknown.json"), GpuChannel.GameReady));

    [Theory]
    [InlineData("\"DownloadURLAdmin\": \"https:\\/\\/us.download.nvidia.com", "\"DownloadURLAdmin\": \"http:\\/\\/us.download.nvidia.com")]
    [InlineData("\"DownloadURLAdmin\": \"https:\\/\\/us.download.nvidia.com", "\"DownloadURLAdmin\": \"https:\\/\\/evil.example")]
    [InlineData("\"Version\": \"621.40\"", "\"Version\": \"32.0.16.2140\"")]
    [InlineData("\"ReleaseDateTime\": \"2026-11-24T00:00:00+0000\"", "\"ReleaseDateTime\": \"Tue Nov 24, 2026\"")]
    [InlineData("\"overallState\": \"true\"", "\"overallState\": true")]
    [InlineData("\"IsWHQL\": 1", "\"IsWHQL\": \"1\"")]
    public void Parse_FormatChange_Throws(string from, string to)
    {
        string json = GpuSourceFixtures.Nvidia("lookup-2786-desktop-gameready.json");
        Assert.Contains(from, json, StringComparison.Ordinal);

        Assert.Throws<SourceException>(() => NvidiaLookup.Parse(json.Replace(from, to, StringComparison.Ordinal), GpuChannel.GameReady));
    }

    [Fact]
    public void Parse_Beta_IsNoOffer() =>
        Assert.Null(NvidiaLookup.Parse(
            GpuSourceFixtures.Nvidia("lookup-2786-desktop-gameready.json").Replace("\"IsBeta\": 0", "\"IsBeta\": 1", StringComparison.Ordinal),
            GpuChannel.GameReady));

    [Fact]
    public void Parse_StudioSaysNotWhql_IsStillOffered()
    {
        // Recorded as is: the Studio answer has IsWHQL 0 for a file named "...-whql.exe".
        var offer = NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2786-desktop-studio.json"), GpuChannel.Studio);

        Assert.False(offer?.IsWhql);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>busy</html>")]
    [InlineData("[]")]
    public void Parse_NotTheService_Throws(string json) =>
        Assert.Throws<SourceException>(() => NvidiaLookup.Parse(json, GpuChannel.GameReady));

    [Fact]
    public void RequestUri_CarriesTheQueryAsEscapedJson()
    {
        var uri = NvidiaLookup.RequestUri(_rtx4070, 26100, laptop: true, GpuChannel.Studio);

        Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
        Assert.Equal(NvidiaLookup.LookupHost, uri.Host);
        string json = Uri.UnescapeDataString(uri.AbsolutePath[(uri.AbsolutePath.LastIndexOf('/') + 1)..]);
        using var doc = JsonDocument.Parse(json);
        var q = doc.RootElement;
        Assert.Equal("2786_10DE", q.GetProperty("dIDa")[0].GetString());
        Assert.Equal("26100", q.GetProperty("osB").GetString());
        Assert.Equal("1", q.GetProperty("iLp").GetString());
        Assert.Equal("1", q.GetProperty("isCRD").GetString());
        Assert.Equal("1", q.GetProperty("upCRD").GetString());
    }

    [Fact]
    public void RequestUri_RefusesOtherVendors() =>
        Assert.Throws<ArgumentException>(() => NvidiaLookup.RequestUri(new PciDeviceId(0x1002, 0x73BF, null, null, 0xC1), 26100, false, GpuChannel.GameReady));
}
