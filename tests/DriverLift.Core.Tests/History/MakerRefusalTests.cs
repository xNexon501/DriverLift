using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;

namespace DriverLift.Core.Tests.History;

public class MakerRefusalTests
{
    private const string DeviceId = @"ACPI\INTC1025\0";
    private const string Installed = "1.10.0.0";

    private static DriverCandidate Candidate(string id = "sp144427", string source = "HP") => new()
    {
        Source = source,
        Id = id,
        Title = "Intel Trusted Execution Technology Driver",
        Version = DriverVersion.ParseOrNull("1.14.46.0")!.Value,
        Date = new DateOnly(2023, 3, 1),
        HardwareIds = [@"ACPI\INTC1025"],
    };

    private static Device Device(string? version) => new()
    {
        InstanceId = DeviceId,
        Driver = version is null ? null : new InstalledDriver { Provider = "Intel", Version = version },
    };

    private static HistoryEntry Entry(
        InstallResult result = InstallResult.KeptCurrent,
        string device = DeviceId,
        string source = "HP sp144427",
        string? old = Installed,
        string id = "20261204-120000-1") =>
        new(id, new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero), device, "Intel TXT", @"ACPI\INTC1025",
            new HistoryDriver(old, null, null, null), new HistoryDriver("1.14.46.0", null, null, null), null, source, result,
            "HP's package has no driver of its own (INF) for this device", null);

    [Fact]
    public void HistorySource_IsTheMakerAndThePackageId()
    {
        Assert.Equal("HP sp144427", MakerRefusal.HistorySource(Candidate()));
        Assert.Equal("Lenovo n32li04w", MakerRefusal.HistorySource(Candidate("n32li04w", "Lenovo")));
    }

    [Fact]
    public void KeptCurrentForTheSamePackageAndDriver_IsFound()
    {
        var entry = Entry();

        Assert.Same(entry, MakerRefusal.Find([entry], Device(Installed), Candidate()));
    }

    [Fact]
    public void InstanceIdCase_DoesNotMatter()
    {
        Assert.NotNull(MakerRefusal.Find([Entry(device: DeviceId.ToLowerInvariant())], Device(Installed), Candidate()));
    }

    [Fact]
    public void TheNewestMatchingEntry_IsReturned()
    {
        var older = Entry(id: "a");
        var newer = Entry(id: "b");

        Assert.Same(newer, MakerRefusal.Find([older, newer], Device(Installed), Candidate()));
    }

    [Theory]
    [InlineData(InstallResult.Failed)]
    [InlineData(InstallResult.Installed)]
    [InlineData(InstallResult.RebootRequired)]
    [InlineData(InstallResult.RolledBack)]
    public void OtherResults_AreNoRefusal(InstallResult result)
    {
        // A failure may be passing (network, disk); only "kept the current driver" says the package changes nothing.
        Assert.Null(MakerRefusal.Find([Entry(result)], Device(Installed), Candidate()));
    }

    [Fact]
    public void ANewerReleaseOfThePackage_IsOfferedAgain()
    {
        Assert.Null(MakerRefusal.Find([Entry(source: "HP sp140000")], Device(Installed), Candidate()));
    }

    [Fact]
    public void AnotherMakerWithTheSameId_IsNoRefusal()
    {
        Assert.Null(MakerRefusal.Find([Entry(source: "Dell sp144427")], Device(Installed), Candidate()));
    }

    [Fact]
    public void ADifferentInstalledDriver_GetsTheOfferAgain()
    {
        // The device's driver changed since the attempt (rolled back, Windows Update, another source).
        Assert.Null(MakerRefusal.Find([Entry()], Device("1.12.0.0"), Candidate()));
    }

    [Fact]
    public void AnotherDevice_IsNoRefusal()
    {
        Assert.Null(MakerRefusal.Find([Entry(device: @"ACPI\INTC1025\1")], Device(Installed), Candidate()));
    }

    [Fact]
    public void ADeviceWithoutDriverVersion_IsNoRefusal()
    {
        Assert.Null(MakerRefusal.Find([Entry(old: null)], Device(null), Candidate()));
    }
}
