using DriverLift.Core.Drivers;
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

    // Intel: a catalog package, recorded by the INF updater as "<catalog> <update id>" with the driver version.
    private static GpuDriverOffer IntelOffer(string version, string updateId) => new()
    {
        Vendor = GpuVendor.Intel,
        Channel = GpuChannel.Whql,
        Title = $"Intel Corporation Display Driver Update ({version})",
        Version = version,
        Date = new DateOnly(2026, 6, 16),
        Package = new DriverOffer(
            new DriverCandidate
            {
                Source = "Microsoft Update Catalog",
                Id = updateId,
                Title = $"Intel Corporation Display Driver Update ({version})",
                Version = DriverVersion.ParseOrNull(version)!.Value,
                Date = new DateOnly(2026, 6, 16),
            },
            @"PCI\VEN_8086&DEV_4C8A&SUBSYS_D0001458",
            1),
    };

    private static HistoryEntry IntelEntry(string newVersion, string source = "Microsoft Update Catalog 579beb21-df4d-4e12-94ff-12ce53f982e8") =>
        new("20261202-120000-1", new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero), GpuId, "Intel(R) UHD Graphics 750", GpuId,
            new HistoryDriver(OemVersion, null, null, null), new HistoryDriver(newVersion, null, null, null), null, source, InstallResult.KeptCurrent, "not better", null);

    [Fact]
    public void CatalogPackage_SameDriverVersion_IsFound_EvenUnderAnotherUpdateId()
    {
        // The catalog lists one driver once per Windows version, each with its own update id.
        var entry = IntelEntry("32.0.101.7088");

        Assert.Same(entry, EarlierRefusal.Find([entry], Gpu(OemVersion), IntelOffer("32.0.101.7088", "5a3c2245-ac12-4a7b-86dd-a835ca4c35a8")));
    }

    [Fact]
    public void CatalogPackage_OtherVersionOrSource_IsNotFound()
    {
        var offer = IntelOffer("32.0.101.7092", "5a3c2245-ac12-4a7b-86dd-a835ca4c35a8");

        Assert.Null(EarlierRefusal.Find([IntelEntry("32.0.101.7088")], Gpu(OemVersion), offer));
        Assert.Null(EarlierRefusal.Find([IntelEntry("32.0.101.7092", source: "Windows Update 1")], Gpu(OemVersion), offer));
    }
}
