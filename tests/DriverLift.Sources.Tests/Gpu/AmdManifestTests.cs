using DriverLift.Core.Gpu;
using DriverLift.Sources.Gpu;

namespace DriverLift.Sources.Tests.Gpu;

public class AmdManifestTests
{
    // RX 6800 XT on the dev PC (RDNA2).
    private static readonly PciDeviceId _rx6800Xt = new(0x1002, 0x73BF, 0x5201, 0x1849, 0xC1);

    private static AmdPackage Branch(string file) => Assert.Single(AmdManifest.ParseBranch(GpuSourceFixtures.Amd(file)));

    [Fact]
    public void ParseIndex_KeepsOnlyTheConsumerBranches()
    {
        var index = AmdManifest.ParseIndex(GpuSourceFixtures.Amd("version.json"));

        Assert.Equal(
            ["Consumer_Legacy_Win10", "Consumer_Maintenance_Win10", "Consumer_Whql_Win10_productionASICs", "Consumer_beta_Maintenance_Win10", "Consumer_beta_Win10_productionASICs"],
            index.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            "https://www2.ati.com/drivers/installer/json/DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json",
            index["Consumer_Maintenance_Win10"].AbsoluteUri);
    }

    [Fact]
    public void ParseIndex_RefusesAUrlOnAnotherHost()
    {
        string json = GpuSourceFixtures.Amd("version.json").Replace(
            "https://www2.ati.com/drivers/installer/json/DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json",
            "https://evil.example/x.json",
            StringComparison.Ordinal);

        Assert.Throws<SourceException>(() => AmdManifest.ParseIndex(json));
    }

    [Fact]
    public void ParseBranch_Rdna2()
    {
        var package = Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json");

        Assert.Equal("AMD Software: Adrenalin Edition", package.Edition);
        Assert.Equal("26.11.2", package.ExternalVersion);
        Assert.Equal("25.10.45.29-261112a-206089C-AMD-Software-Adrenalin-Edition", package.InternalBuild);
        Assert.Equal("https://www2.ati.com/drivers/whql-amd-software-adrenalin-edition-26.11.2-win11-a.exe", package.FullBuild.AbsoluteUri);
        Assert.Equal(new DateOnly(2026, 11, 18), package.Date);
        Assert.Equal("https://www.amd.com/en/resources/support-articles/release-notes/rn-rad-win-26-11-2.html", package.ReleaseNotes?.AbsoluteUri);

        // The installer had exactly 1 002 407 496 bytes; the manifest's MiB figure is rounded.
        Assert.InRange(package.SizeBytes!.Value, 1_002_407_000, 1_002_408_000);
    }

    [Fact]
    public void Supports_FindsTheDevPcGpuOnlyInItsBranch()
    {
        Assert.True(AmdManifest.Supports(Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json"), _rx6800Xt));
        Assert.False(AmdManifest.Supports(Branch("DrvDldDetails_Consumer_WHQL_Win11_p.json"), _rx6800Xt));
        Assert.False(AmdManifest.Supports(Branch("DrvDldDetails_Consumer_Legacy_Win10.json"), _rx6800Xt));
        Assert.True(AmdManifest.Supports(Branch("DrvDldDetails_Consumer_Optional_RDNA1_RDNA2_Win11.json"), _rx6800Xt));
    }

    [Fact]
    public void Supports_ComparesTheRevision()
    {
        var package = Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json");

        Assert.False(AmdManifest.Supports(package, _rx6800Xt with { Revision = 0xC2 }));
        Assert.False(AmdManifest.Supports(package, _rx6800Xt with { Revision = null }));
    }

    [Fact]
    public void Supports_MatchesTheLongSkuForm()
    {
        // The workstation SKU list has entries like "67C0-00-075D-1028" (device, revision, Dell subsystem).
        var package = Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json") with { Skus = new HashSet<string>(["67C0-00-075D-1028"], StringComparer.OrdinalIgnoreCase) };

        Assert.True(AmdManifest.Supports(package, new PciDeviceId(0x1002, 0x67C0, 0x075D, 0x1028, 0x00)));
        Assert.False(AmdManifest.Supports(package, new PciDeviceId(0x1002, 0x67C0, 0x0001, 0x1028, 0x00)));
    }

    [Fact]
    public void Supports_RefusesOtherVendors() =>
        Assert.False(AmdManifest.Supports(Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json"), _rx6800Xt with { VendorId = 0x10DE }));

    [Fact]
    public void ToOffer_CarriesTheInternalBuild()
    {
        var offer = AmdManifest.ToOffer(Branch("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json"), GpuChannel.Recommended);

        Assert.Equal(GpuVendor.Amd, offer.Vendor);
        Assert.Equal("26.11.2", offer.Version);
        Assert.Equal("AMD Software: Adrenalin Edition 26.11.2", offer.Title);
        Assert.Equal("25.10.45.29-261112a-206089C-AMD-Software-Adrenalin-Edition", offer.InternalBuild);
        Assert.True(offer.IsWhql);
    }

    [Theory]
    [InlineData("\"releasedate\" : \"11/18/2026\"", "\"releasedate\" : \"2026-11-18\"")]
    [InlineData("\"internalbuildversion\" : \"25.10.45.29-", "\"internalbuildversion\" : \"25.10-")]
    [InlineData("https://www2.ati.com/drivers/whql-amd", "http://www2.ati.com/drivers/whql-amd")]
    [InlineData("https://www2.ati.com/drivers/whql-amd", "https://www2.ati.com.evil.example/drivers/whql-amd")]
    [InlineData("\"skus\" : [", "\"skuz\" : [")]
    public void ParseBranch_FormatChange_Throws(string from, string to)
    {
        string json = GpuSourceFixtures.Amd("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json");
        Assert.Contains(from, json, StringComparison.Ordinal);

        Assert.Throws<SourceException>(() => AmdManifest.ParseBranch(json.Replace(from, to, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Parse_NotAManifest_Throws(string json)
    {
        Assert.Throws<SourceException>(() => AmdManifest.ParseBranch(json));
        Assert.Throws<SourceException>(() => AmdManifest.ParseIndex(json));
    }
}
