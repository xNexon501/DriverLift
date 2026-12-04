using DriverLift.Core.Inf;
using DriverLift.Sources.Oem;

namespace DriverLift.Sources.Tests.Oem;

public class AcerCatalogTests
{
    private static readonly TargetPlatform _win11 = new("amd64", 10, 0, 26200);

    private static AcerPack? Find(string model, TargetPlatform? platform = null) =>
        AcerCatalog.FindPack(new MemoryStream(Fixtures.OemBytes("acer", "AcerCatalog.xml")), model, platform ?? _win11);

    [Fact]
    public void AModel_GetsItsPackWithDateReleaseAndMd5()
    {
        var pack = Find("TravelMate P614-53-T");

        Assert.NotNull(pack);
        Assert.Equal("TravelMate P614-53-T", pack.Model);
        Assert.Equal(new DateOnly(2023, 6, 6), pack.Date);
        Assert.Equal("22H2", pack.Release);
        Assert.Equal("https://global-download.acer.com/supportfiles/files/support/sccm/TMP614-53_Windows11_All.cab", pack.Url.AbsoluteUri);
        Assert.Equal("TMP614-53_Windows11_All.cab", pack.FileName);
        Assert.Equal(Convert.FromHexString("D95347DD2C9C073F67871D653216CF22"), pack.Md5);
        Assert.Equal("TMP614-53_Windows11_All.cab@2023-06-06", pack.Id);
    }

    [Fact]
    public void TheModelName_IgnoresCaseAndSpaceAround()
    {
        Assert.NotNull(Find("  travelmate p614-53-t "));
    }

    [Fact]
    public void SeveralPacks_TheNewestWins()
    {
        // The catalog lists a 23H2 pack (2024-05-24) and a 24H2 pack (2024-10-15) for this model.
        var pack = Find("TravelMate Spin P414RN-54");

        Assert.Equal("24H2", pack!.Release);
        Assert.Equal("TMP414RN-54_TMP416-53_Windows11_24H2_All.cab", pack.FileName);
    }

    [Fact]
    public void AnUnknownModel_HasNoPack()
    {
        Assert.Null(Find("Aspire 5 A515-58M"));
        Assert.Null(Find(""));
    }

    [Fact]
    public void Windows10_GetsNoWindows11Pack()
    {
        // Every pack in the recorded catalog is for Windows 11.
        Assert.Null(Find("TravelMate P614-53-T", new TargetPlatform("amd64", 10, 0, 19045)));
    }

    [Fact]
    public void Arm64_GetsNone()
    {
        Assert.Null(Find("TravelMate P614-53-T", new TargetPlatform("arm64", 10, 0, 26200)));
    }

    [Theory]
    [InlineData("http://global-download.acer.com/supportfiles/files/support/sccm/x.cab")]
    [InlineData("https://evil.example.com/supportfiles/files/support/sccm/x.cab")]
    [InlineData("https://global-download.acer.com/supportfiles/files/support/sccm/x.exe")]
    [InlineData("https://global-download.acer.com/a%20b/x.cab")]
    [InlineData("https://global-download.acer.com/x.cab?y=1")]
    [InlineData("https://global-download.acer.com:8443/x.cab")]
    public void APackOffAcersHostOrNotACab_IsSkipped(string url)
    {
        Assert.Null(FindIn(Entry(url: url)));
    }

    [Theory]
    [InlineData("md5", "")]
    [InlineData("md5", "D95347DD2C9C073F67871D653216CF2")]
    [InlineData("date", "06/06/2023")]
    [InlineData("version", "")]
    public void AnEntryWithoutUsableMetadata_IsSkipped(string attribute, string value)
    {
        Assert.Null(FindIn(Entry(attribute, value)));
    }

    [Fact]
    public void AWellFormedEntry_IsFound()
    {
        Assert.NotNull(FindIn(Entry()));
    }

    [Fact]
    public void ADtd_IsRefused()
    {
        string xml = "<!DOCTYPE ModelList [<!ENTITY x \"y\">]><ModelList/>";

        Assert.Throws<SourceException>(() => FindIn(xml));
    }

    [Fact]
    public void AnotherRoot_IsRefused()
    {
        Assert.Throws<SourceException>(() => FindIn("<packages/>"));
    }

    private static AcerPack? FindIn(string xml) =>
        AcerCatalog.FindPack(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml)), "TravelMate X", _win11);

    private static string Entry(string? attribute = null, string? value = null, string url = "https://global-download.acer.com/supportfiles/files/support/sccm/X_Windows11_All.cab")
    {
        var attributes = new Dictionary<string, string>
        {
            ["os"] = "win11",
            ["version"] = "24H2",
            ["date"] = "2025-01-02",
            ["md5"] = "D95347DD2C9C073F67871D653216CF22",
        };
        if (attribute is not null)
        {
            attributes[attribute] = value!;
        }

        string text = string.Join(' ', attributes.Select(a => $"{a.Key}=\"{a.Value}\""));
        return $"<ModelList><Model name=\"TravelMate X\"><SCCM {text}>{url}</SCCM></Model></ModelList>";
    }
}
