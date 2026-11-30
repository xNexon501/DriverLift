using DriverLift.Core.Gpu;
using DriverLift.Sources.Gpu;

namespace DriverLift.Sources.Tests.Gpu;

public class GpuInstallerDownloadTests
{
    private static GpuDriverOffer NvidiaOffer() =>
        NvidiaLookup.Parse(GpuSourceFixtures.Nvidia("lookup-2786-desktop-gameready.json"), GpuChannel.GameReady)!;

    private static GpuDriverOffer AmdOffer() =>
        AmdManifest.ToOffer(AmdManifest.ParseBranch(GpuSourceFixtures.Amd("DrvDldDetails_Consumer_RDNA1_RDNA2_Win11.json"))[0], GpuChannel.Recommended);

    [Fact]
    public void Nvidia_IsSignerOnly_WithoutReferer()
    {
        var download = GpuInstallerDownload.For(NvidiaOffer());

        Assert.Equal("621.40-desktop-win10-win11-64bit-international-dch-whql.exe", download.FileName);
        Assert.True(download.SignerOnly);
        Assert.Null(download.Sha256);
        Assert.Null(download.Referer);
    }

    [Fact]
    public void Amd_SendsAmdsReferer()
    {
        var download = GpuInstallerDownload.For(AmdOffer());

        Assert.Equal("whql-amd-software-adrenalin-edition-26.11.2-win11-a.exe", download.FileName);
        Assert.True(download.SignerOnly);
        Assert.Equal(new Uri("https://www.amd.com/"), download.Referer);
        Assert.Contains(download.Url.Host, GpuInstallerDownload.Hosts(GpuVendor.Amd));
    }

    [Theory]
    [InlineData("https://us.download.nvidia.com/Windows/621.40/driver.zip")]
    [InlineData("https://us.download.nvidia.com/Windows/621.40/")]
    [InlineData("https://us.download.nvidia.com/Windows/621.40/.exe")]
    [InlineData("https://evil.example.com/Windows/621.40/driver.exe")]
    [InlineData("https://drivers.amd.com/drivers/driver.exe")]
    [InlineData("https://us.download.nvidia.com:8443/Windows/621.40/driver.exe")]
    public void UnexpectedUrl_IsRefused(string url)
    {
        var offer = NvidiaOffer() with { DownloadUrl = new Uri(url) };

        Assert.Throws<SourceException>(() => GpuInstallerDownload.For(offer));
    }

    [Fact]
    public void Intel_HasNoDownloadYet()
    {
        Assert.Throws<ArgumentException>(() => GpuInstallerDownload.Hosts(GpuVendor.Intel));
    }
}
