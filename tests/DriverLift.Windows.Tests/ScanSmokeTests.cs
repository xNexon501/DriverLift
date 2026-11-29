namespace DriverLift.Windows.Tests;

/// <summary>
/// Runs a real, read-only scan on whatever machine runs the tests (dev PC or CI runner).
/// Catches interop mistakes (struct sizes, buffer handling) that unit tests can't see.
/// </summary>
public class ScanSmokeTests
{
    [Fact]
    public void Scan_FindsDevicesWithUniqueInstanceIds()
    {
        var devices = DeviceScanner.Scan();

        Assert.NotEmpty(devices);
        Assert.All(devices, d => Assert.False(string.IsNullOrWhiteSpace(d.InstanceId)));
        Assert.Equal(devices.Count, devices.Select(d => d.InstanceId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Scan_ReadsClassesStatusAndDrivers()
    {
        var devices = DeviceScanner.Scan();

        // Every Windows machine has at least a computer node and some devices with drivers and hardware IDs.
        Assert.Contains(devices, d => d.ClassName == "Computer");
        Assert.Contains(devices, d => d.HardwareIds.Count > 0);
        Assert.Contains(devices, d => d.Driver is { Version: not null, InfPath: not null, Date: not null });
        Assert.Contains(devices, d => d.ClassDescription is not null);
        Assert.All(devices, d => Assert.NotNull(d.StatusFlags));
    }

    [Fact]
    public void SystemInfo_ReportsWindowsBuild()
    {
        var system = SystemInfoReader.Read();

        Assert.True(system.OsBuild >= 10240, $"Unexpected build {system.OsBuild}");
        Assert.StartsWith("10.0.", system.OsVersion, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(system.Architecture));
    }

    [Fact]
    public void WindowsAssembly_DoesNotReferenceWmi()
    {
        // Hard rule: hardware data comes from SetupAPI/CfgMgr32, never WMI.
        var references = typeof(DeviceScanner).Assembly.GetReferencedAssemblies().Select(a => a.Name);

        Assert.DoesNotContain("System.Management", references);
        Assert.DoesNotContain("Microsoft.Management.Infrastructure", references);
    }
}
