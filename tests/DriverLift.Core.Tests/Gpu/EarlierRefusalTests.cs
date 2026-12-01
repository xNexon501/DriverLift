using DriverLift.Core.Gpu;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;

namespace DriverLift.Core.Tests.Gpu;

public class EarlierRefusalTests
{
    private const string GpuId = @"PCI\VEN_1002&DEV_73DF&SUBSYS_0A2A1028&REV_C1\4&1A2B3C4D&0&0008";
    private const string OemVersion = "32.0.21030.9001";

    private static readonly GpuDriverOffer _offer = new()
    {
        Vendor = GpuVendor.Amd,
        Channel = GpuChannel.Recommended,
        Title = "AMD Software: Adrenalin Edition",
        Version = "26.12.1",
        InternalBuild = "25.10.46.01-261201a-206500C-AMD-Software-Adrenalin-Edition",
        Date = new DateOnly(2026, 12, 1),
        DownloadUrl = new Uri("https://www2.ati.com/drivers/x.exe"),
    };

    private static Device Gpu(string? version) => new()
    {
        InstanceId = GpuId,
        Driver = version is null ? null : new InstalledDriver { Provider = "Advanced Micro Devices, Inc.", Version = version },
    };

    private static HistoryEntry Entry(
        InstallResult result = InstallResult.KeptCurrent,
        string device = GpuId,
        string source = "AMD Software: Adrenalin Edition 26.12.1",
        string? old = OemVersion,
        string id = "20261201-120000-1") =>
        new(id, new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero), device, "AMD Radeon RX 6800M", device,
            new HistoryDriver(old, null, null, null), new HistoryDriver(null, null, null, null), null, source, result, "not an update", null);

    [Fact]
    public void Name_AddsTheVersionWhenTheTitleLacksIt()
    {
        Assert.Equal("AMD Software: Adrenalin Edition 26.12.1", _offer.Name);
        Assert.Equal("Driver 26.12.1", (_offer with { Title = "Driver 26.12.1" }).Name);
    }

    [Fact]
    public void KeptCurrentForTheSameReleaseAndDriver_IsFound()
    {
        var entry = Entry();

        Assert.Same(entry, EarlierRefusal.Find([entry], Gpu(OemVersion), _offer));
    }

    [Fact]
    public void InstanceIdCase_DoesNotMatter()
    {
        Assert.NotNull(EarlierRefusal.Find([Entry(device: GpuId.ToLowerInvariant())], Gpu(OemVersion), _offer));
    }

    [Fact]
    public void TheNewestMatchingEntry_IsReturned()
    {
        var older = Entry(id: "a");
        var newer = Entry(id: "b");

        Assert.Same(newer, EarlierRefusal.Find([older, newer], Gpu(OemVersion), _offer));
    }

    [Theory]
    [InlineData(InstallResult.Failed)]
    [InlineData(InstallResult.Installed)]
    [InlineData(InstallResult.RebootRequired)]
    [InlineData(InstallResult.RolledBack)]
    public void OtherResults_AreNoRefusal(InstallResult result)
    {
        // A failure may be passing (network, disk); only "kept the current driver" says the release is no update.
        Assert.Null(EarlierRefusal.Find([Entry(result)], Gpu(OemVersion), _offer));
    }

    [Fact]
    public void ANewerRelease_IsOfferedAgain()
    {
        Assert.Null(EarlierRefusal.Find([Entry(source: "AMD Software: Adrenalin Edition 26.11.2")], Gpu(OemVersion), _offer));
    }

    [Fact]
    public void ADifferentInstalledDriver_GetsTheOfferAgain()
    {
        // The card's driver changed since the attempt (rolled back, Windows Update, the laptop maker's new driver).
        Assert.Null(EarlierRefusal.Find([Entry()], Gpu("32.0.21045.29003"), _offer));
    }

    [Fact]
    public void AnotherDevice_IsNoRefusal()
    {
        Assert.Null(EarlierRefusal.Find([Entry(device: @"PCI\VEN_1002&DEV_73DF&SUBSYS_0A2A1028&REV_C1\5&0&0&0010")], Gpu(OemVersion), _offer));
    }

    [Fact]
    public void ADeviceWithoutDriverVersion_IsNoRefusal()
    {
        Assert.Null(EarlierRefusal.Find([Entry(old: null)], Gpu(null), _offer));
    }
}
