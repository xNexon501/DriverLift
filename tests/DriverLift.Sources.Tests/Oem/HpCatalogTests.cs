using System.Text;
using DriverLift.Core.Drivers;
using DriverLift.Core.Inf;
using DriverLift.Sources.Oem;

namespace DriverLift.Sources.Tests.Oem;

public class HpCatalogTests
{
    private static readonly TargetPlatform _win11 = new("amd64", 10, 0, 26200);

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string PlatformList => Fixtures.Oem("hp", "platformList.xml");

    private static string Reference => Fixtures.Oem("hp", "880d_64_11.0.25h2.xml");

    private static IReadOnlyList<DriverCandidate> Candidates(string? xml = null, TargetPlatform? platform = null) =>
        HpCatalog.Candidates(Utf8(xml ?? Reference), platform ?? _win11, 26200);

    [Theory]
    [InlineData(26200, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_11.0.25h2.cab")]
    [InlineData(26300, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_11.0.25h2.cab")] // newer than HP's newest: 25H2
    [InlineData(22631, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_11.0.23h2.cab")]
    [InlineData(22700, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_11.0.23h2.cab")] // between releases: the older one
    [InlineData(19045, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_10.0.22h2.cab")]
    [InlineData(19042, "https://hpia.hpcloud.hp.com/ref/880d/880d_64_10.0.2009.cab")]
    public void Reference_NewestReleaseNotNewerThanTheRunningBuild(int build, string expected)
    {
        var uri = HpCatalog.Reference(Utf8(PlatformList), "880D", new TargetPlatform("amd64", 10, 0, build));

        Assert.Equal(expected, uri?.Uri.AbsoluteUri);
        Assert.True(uri!.Build <= build);
    }

    [Fact]
    public void Reference_CarriesTheReleaseBuild()
    {
        Assert.Equal(22631, HpCatalog.Reference(Utf8(PlatformList), "880d", new TargetPlatform("amd64", 10, 0, 22700))!.Build);
    }

    [Fact]
    public void Reference_OlderThanEveryRelease_IsNull()
    {
        // Board 0266 only has a Windows 10 1803 reference.
        Assert.Null(HpCatalog.Reference(Utf8(PlatformList), "0266", new TargetPlatform("amd64", 10, 0, 17000)));
        Assert.Null(HpCatalog.Reference(Utf8(PlatformList), "0266", _win11));
    }

    [Fact]
    public void Reference_UnknownBoardOrArm64_IsNull()
    {
        Assert.Null(HpCatalog.Reference(Utf8(PlatformList), "ffff", _win11));
        Assert.Null(HpCatalog.Reference(Utf8(PlatformList), "880d", new TargetPlatform("arm64", 10, 0, 26200)));
    }

    [Fact]
    public void Reference_RefusesADtd()
    {
        string xml = PlatformList.Replace("<ImagePal", "<!DOCTYPE x [<!ENTITY e \"x\">]><ImagePal", StringComparison.Ordinal);

        Assert.Throws<SourceException>(() => HpCatalog.Reference(Utf8(xml), "880d", _win11));
    }

    [Fact]
    public void Candidates_OnePerHardwareIdWithTheDriverVersion()
    {
        var txt = Candidates().Where(c => c.Id == "sp144427").ToList();

        Assert.Equal(2, txt.Count);
        var first = txt[0];
        Assert.Equal(["ACPI\\INTC1025"], first.HardwareIds);
        Assert.Equal(DriverVersion.ParseOrNull("1.14.46.0"), first.Version);
        Assert.Equal(new DateOnly(2022, 8, 19), first.Date);
        Assert.Equal("HP", first.Source);
        Assert.Equal("Intel TXT/ACM Driver", first.Title);
        Assert.Equal("Driver - Chipset", first.Class);
        Assert.Equal(["amd64"], first.Architectures);
        Assert.Equal(26200, first.MinOsBuild);
        Assert.Equal("https://ftp.hp.com/pub/softpaq/sp144001-144500/sp144427.exe", first.Download!.Url.AbsoluteUri);
        Assert.Equal("512A4EABEADBCF4BBD3E7FC37F45EB76AD8A4624551BB1F1C8C35B8EA6945480", Convert.ToHexString(first.Download.Sha256!));
    }

    [Fact]
    public void Candidates_OnlyDriverSoftPaqsWithoutGraphics()
    {
        // The fixture also has a BIOS (sp175535), software (sp136712) and graphics drivers (sp160418).
        Assert.Equal(["sp144427", "sp144758", "sp161485", "sp174856"], Candidates().Select(c => c.Id).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Candidates_HardwareIdIsUnescapedAndUpperCase()
    {
        Assert.Contains(Candidates(), c => c.Id == "sp174856" && c.HardwareIds[0] == "PCI\\VEN_1022&DEV_15E2&REV_00");
    }

    [Fact]
    public void Candidates_SoftPaqNotForTheRunningWindowsVersion_IsLeftOut()
    {
        // The Realtek audio SoftPaq lists Windows 11 and Windows 10 IoT only.
        Assert.DoesNotContain(Candidates(platform: new TargetPlatform("amd64", 10, 0, 19045)), c => c.Id == "sp174856");
    }

    [Theory]
    [InlineData("<Url>ftp.hp.com/pub/softpaq/sp144001-144500/sp144427.exe</Url>", "<Url>ftp.example.com/pub/softpaq/sp144427.exe</Url>")]
    [InlineData("<Url>ftp.hp.com/pub/softpaq/sp144001-144500/sp144427.exe</Url>", "<Url>http://ftp.hp.com/pub/softpaq/sp144427.exe</Url>")]
    [InlineData("<Url>ftp.hp.com/pub/softpaq/sp144001-144500/sp144427.exe</Url>", "<Url>ftp.hp.com/pub/../softpaq/sp144427.exe</Url>")]
    [InlineData("<SHA256>512A4EABEADBCF4BBD3E7FC37F45EB76AD8A4624551BB1F1C8C35B8EA6945480</SHA256>", "")]
    public void Candidates_SoftPaqWithoutASafeDownload_IsLeftOut(string from, string to)
    {
        string xml = Reference.Replace(from, to, StringComparison.Ordinal);

        Assert.DoesNotContain(Candidates(xml), c => c.Id == "sp144427");
    }

    [Fact]
    public void Candidates_NotAReferenceFile_Throws()
    {
        Assert.Throws<SourceException>(() => HpCatalog.Candidates(Utf8(PlatformList), _win11, 26200));
    }
}
