using DriverLift.Core.History;

namespace DriverLift.Engine.Tests;

public class RollbackTests
{
    private static HistoryEntry Entry(
        string id,
        InstallResult result,
        string? oldVersion = "1.0.0.0",
        string? oldInf = "oem1.inf",
        string newVersion = "2.0.0.0",
        string device = "PCI\\A\\1") => new(
        id,
        DateTimeOffset.UnixEpoch,
        device,
        "Device",
        "PCI\\VEN_1",
        new HistoryDriver(oldVersion, null, null, oldInf),
        new HistoryDriver(newVersion, null, null, null),
        null,
        "Test",
        result,
        null,
        null);

    private static InstallHistory History(params HistoryEntry[] entries) => new(InstallHistory.CurrentSchemaVersion, entries);

    [Fact]
    public void CanRollBack_OnlyInstalledEntriesWithAnOldDriver()
    {
        HistoryEntry[] entries =
        [
            Entry("1", InstallResult.Installed, device: "D1"),
            Entry("2", InstallResult.RebootRequired, device: "D2"),
            Entry("3", InstallResult.Failed, device: "D3"),
            Entry("4", InstallResult.RolledBack, device: "D4"),
            Entry("5", InstallResult.KeptCurrent, device: "D5"),
            Entry("6", InstallResult.Installed, null, null, device: "D6"),
            Entry("7", InstallResult.Installed, "1.0.0.0", null, device: "D7"),
            Entry("8", InstallResult.Installed, "not a version", "oem1.inf", device: "D8"),
        ];
        var history = History(entries);

        Assert.Equal(["1", "2"], entries.Where(e => Rollback.CanRollBack(history, e)).Select(e => e.Id));
    }

    [Fact]
    public void CanRollBack_OnlyTheNewestChangeOnADevice()
    {
        var first = Entry("1", InstallResult.Installed, "1.0.0.0", newVersion: "2.0.0.0");
        var second = Entry("2", InstallResult.Installed, "2.0.0.0", newVersion: "3.0.0.0");
        var history = History(first, second);

        Assert.False(Rollback.CanRollBack(history, first));
        Assert.Same(second, Rollback.NewerChange(history, first));
        Assert.True(Rollback.CanRollBack(history, second));
    }

    [Fact]
    public void CanRollBack_NotAgainAfterARollback()
    {
        var install = Entry("1", InstallResult.Installed);
        var rollback = Entry("2", InstallResult.RolledBack, "2.0.0.0", "oem2.inf", "1.0.0.0");

        Assert.False(Rollback.CanRollBack(History(install, rollback), install));
    }

    [Fact]
    public void CanRollBack_LaterEntriesThatChangedNothingDontCount()
    {
        var install = Entry("1", InstallResult.Installed);
        var history = History(
            install,
            Entry("2", InstallResult.Failed, "2.0.0.0", newVersion: "3.0.0.0"),
            Entry("3", InstallResult.KeptCurrent, "2.0.0.0", newVersion: "3.0.0.0"),
            Entry("4", InstallResult.Installed, device: "PCI\\OTHER\\1"));

        Assert.True(Rollback.CanRollBack(history, install));
    }

    [Fact]
    public void NewerChange_MatchesTheDeviceCaseInsensitively()
    {
        var install = Entry("1", InstallResult.Installed, device: "PCI\\VEN_8086&DEV_1\\3&1");
        var later = Entry("2", InstallResult.Installed, "2.0.0.0", newVersion: "3.0.0.0", device: "pci\\ven_8086&dev_1\\3&1");

        Assert.Same(later, Rollback.NewerChange(History(install, later), install));
    }

    [Fact]
    public void DeviceStateProblem_NoneWhenTheDeviceRunsTheNewDriver()
    {
        // Same version written differently ("2.0" vs "2.0.0.0") is the same driver.
        Assert.Null(Rollback.DeviceStateProblem(Entry("1", InstallResult.Installed), present: true, "2.0"));
    }

    [Fact]
    public void DeviceStateProblem_DeviceGone()
    {
        var problem = Rollback.DeviceStateProblem(Entry("1", InstallResult.Installed), present: false, null);

        Assert.NotNull(problem);
        Assert.False(problem.InvalidRequest);
    }

    [Theory]
    [InlineData("3.0.0.0")]
    [InlineData("1.0.0.0")]
    [InlineData(null)]
    public void DeviceStateProblem_DriverChangedOutsideDriverLift(string? current)
    {
        var problem = Rollback.DeviceStateProblem(Entry("1", InstallResult.Installed), present: true, current);

        Assert.NotNull(problem);
        Assert.True(problem.InvalidRequest);
        Assert.Contains("changed outside DriverLift", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("32.0.15.6140", true)]
    [InlineData("32.0.15.5000", false)]
    [InlineData("32.0.15.4000", false)]
    public void DeviceStateProblem_GpuPackageActiveAfterTheRestartHasNoVersionYet(string current, bool allowed)
    {
        // A vendor package that needed a restart before Windows showed the new driver: the entry has no new version.
        var entry = Entry("1", InstallResult.RebootRequired, oldVersion: "32.0.15.5000") with { New = new HistoryDriver(null, null, null, null) };

        var problem = Rollback.DeviceStateProblem(entry, present: true, current);

        Assert.Equal(allowed, problem is null);
    }

    [Fact]
    public void DeviceStateProblem_UpdateWaitingForARestart()
    {
        var problem = Rollback.DeviceStateProblem(Entry("1", InstallResult.RebootRequired), present: true, "1.0.0.0");

        Assert.NotNull(problem);
        Assert.Contains("Restart Windows first", problem.Message, StringComparison.Ordinal);
    }
}
