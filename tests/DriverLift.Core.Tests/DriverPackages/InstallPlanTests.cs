using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.DriverPackages;

public class InstallPlanTests
{
    private static DeviceUpdateCheck Check(string id, string className, bool manualOnly = false, UpdateStatus status = UpdateStatus.UpdateAvailable)
    {
        var device = new Device { InstanceId = id, FriendlyName = id, ClassName = className, HardwareIds = [id] };
        var candidate = new DriverCandidate { Source = "Test", Id = id, Title = id, Version = new DriverVersion(1, 0, 0, 0), Date = new DateOnly(2026, 1, 1) };
        var offer = status == UpdateStatus.UpdateAvailable ? new DriverOffer(candidate, id, 0) : null;
        return new DeviceUpdateCheck(device, status, offer, manualOnly, []);
    }

    private static readonly DeviceUpdateCheck[] _checks =
    [
        Check("NET-1", "Net"),
        Check("AUDIO-1", "MEDIA"),
        Check("CHIPSET-1", "System"),
        Check("GPU-1", "Display"),
        Check("SATA-1", "HDC", manualOnly: true),
        Check("BT-1", "Bluetooth"),
        Check("UPTODATE-1", "System", status: UpdateStatus.UpToDate),
    ];

    [Fact]
    public void Select_All_SkipsManualOnlyAndOrdersNetworkLast()
    {
        var plan = InstallPlan.Select(_checks, null, out var unknown);

        Assert.Equal(["CHIPSET-1", "AUDIO-1", "BT-1", "GPU-1", "NET-1"], plan.Select(c => c.Device.InstanceId));
        Assert.Empty(unknown);
    }

    [Fact]
    public void Select_NamedDevices_IncludesManualOnly()
    {
        var plan = InstallPlan.Select(_checks, ["net-1", "SATA-1"], out var unknown);

        Assert.Equal(["SATA-1", "NET-1"], plan.Select(c => c.Device.InstanceId));
        Assert.Empty(unknown);
    }

    [Fact]
    public void Select_NamedDeviceWithoutUpdate_IsReported()
    {
        var plan = InstallPlan.Select(_checks, ["UPTODATE-1", "NOPE"], out var unknown);

        Assert.Empty(plan);
        Assert.Equal(["UPTODATE-1", "NOPE"], unknown);
    }
}
