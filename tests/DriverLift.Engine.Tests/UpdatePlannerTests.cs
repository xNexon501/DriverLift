using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;

namespace DriverLift.Engine.Tests;

public class UpdatePlannerTests
{
    private static Device Dev(string id, string className, params string[] hardwareIds) =>
        new() { InstanceId = id, FriendlyName = id, ClassName = className, HardwareIds = hardwareIds.Length > 0 ? hardwareIds : [id] };

    private static DeviceResult Result(Device device, UpdateStatus status = UpdateStatus.UpdateAvailable, bool manualOnly = false, string? error = null, bool notChecked = false)
    {
        if (error is not null)
        {
            return new DeviceResult(device, null, error, notChecked);
        }

        var candidate = new DriverCandidate { Source = "Test", Id = device.InstanceId, Title = device.InstanceId, Version = new DriverVersion(2, 0, 0, 0), Date = new DateOnly(2026, 1, 1) };
        var offer = status == UpdateStatus.UpdateAvailable ? new DriverOffer(candidate, device.HardwareIds[0], 0) : null;
        return new DeviceResult(device, new DeviceUpdateCheck(device, status, offer, manualOnly, []), null, notChecked);
    }

    private static CheckRun Run(params DeviceResult[] results) => new(results, [], false);

    [Fact]
    public void Plan_All_LeavesOutManualOnlyAndCountsThem()
    {
        var net = Dev("NET-1", "Net");
        var chipset = Dev("CHIPSET-1", "System");
        var sata = Dev("SATA-1", "HDC");
        var check = Run(Result(net), Result(chipset), Result(sata, manualOnly: true), Result(Dev("OK-1", "System"), UpdateStatus.UpToDate));

        var plan = UpdatePlanner.Plan(check, [net, chipset, sata], null);

        Assert.Equal(["CHIPSET-1", "NET-1"], plan.Items.Select(c => c.Device.InstanceId));
        Assert.Empty(plan.Skipped);
        Assert.Empty(plan.UnknownIds);
        Assert.Equal(1, plan.ManualOnlyAvailable);
    }

    [Fact]
    public void Plan_NamedDevices_IncludesManualOnlyAndReportsUnknownIds()
    {
        var sata = Dev("SATA-1", "HDC");
        var check = Run(Result(sata, manualOnly: true));

        var plan = UpdatePlanner.Plan(check, [sata], ["sata-1", "MISSING-1"]);

        Assert.Equal(["SATA-1"], plan.Items.Select(c => c.Device.InstanceId));
        Assert.Equal(["MISSING-1"], plan.UnknownIds);
    }

    [Fact]
    public void Plan_SharedMatchedId_IsSkippedWithTheCount()
    {
        var first = Dev("USB\\A\\1", "USB", "USB\\VID_1234&PID_5678");
        var twin = Dev("USB\\A\\2", "USB", "USB\\VID_1234&PID_5678");
        var check = Run(Result(first));

        var plan = UpdatePlanner.Plan(check, [first, twin], null);

        Assert.Empty(plan.Items);
        var skipped = Assert.Single(plan.Skipped);
        Assert.Equal("USB\\A\\1", skipped.Check.Device.InstanceId);
        Assert.StartsWith("1 other device(s) share the ID USB\\VID_1234&PID_5678", skipped.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceResult_Status_ErrorAndNotCheckedTakePrecedenceAsInTheCheck()
    {
        Assert.Equal(DeviceStatus.Error, Result(Dev("A", "System"), error: "boom").Status);
        Assert.Equal(DeviceStatus.UpdateAvailable, Result(Dev("B", "System"), notChecked: true).Status);
        Assert.Equal(DeviceStatus.NotChecked, Result(Dev("C", "System"), UpdateStatus.NotFound, notChecked: true).Status);
        Assert.Equal(DeviceStatus.UpToDate, Result(Dev("D", "System"), UpdateStatus.UpToDate).Status);
        Assert.Equal(DeviceStatus.NotFound, Result(Dev("E", "System"), UpdateStatus.NotFound).Status);
    }

    private static HistoryEntry Entry(InstallResult result, string? oldVersion, string? oldInf) => new(
        "20261129-000000-1",
        DateTimeOffset.UnixEpoch,
        "PCI\\A\\1",
        "Device",
        "PCI\\VEN_1",
        new HistoryDriver(oldVersion, null, null, oldInf),
        new HistoryDriver("2.0.0.0", null, null, null),
        null,
        "Test",
        result,
        null,
        null);

    [Fact]
    public void CanRollBack_OnlyInstalledEntriesWithAnOldDriver()
    {
        Assert.True(Rollback.CanRollBack(Entry(InstallResult.Installed, "1.0.0.0", "oem1.inf")));
        Assert.True(Rollback.CanRollBack(Entry(InstallResult.RebootRequired, "1.0.0.0", "oem1.inf")));
        Assert.False(Rollback.CanRollBack(Entry(InstallResult.Failed, "1.0.0.0", "oem1.inf")));
        Assert.False(Rollback.CanRollBack(Entry(InstallResult.RolledBack, "1.0.0.0", "oem1.inf")));
        Assert.False(Rollback.CanRollBack(Entry(InstallResult.Installed, null, null)));
        Assert.False(Rollback.CanRollBack(Entry(InstallResult.Installed, "1.0.0.0", null)));
    }
}
