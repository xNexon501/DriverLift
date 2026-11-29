using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Hardware;

public class DeviceTests
{
    [Fact]
    public void DisplayName_PrefersFriendlyName()
    {
        var device = new Device { InstanceId = "X\\Y\\0", FriendlyName = "Speakers (Realtek(R) Audio)", Description = "Speakers" };

        Assert.Equal("Speakers (Realtek(R) Audio)", device.DisplayName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DisplayName_FallsBackToDescription(string? friendlyName)
    {
        var device = new Device { InstanceId = "X\\Y\\0", FriendlyName = friendlyName, Description = "PCI Device" };

        Assert.Equal("PCI Device", device.DisplayName);
    }

    [Fact]
    public void DisplayName_WithoutAnyName_IsUnknownDevice()
    {
        Assert.Equal("Unknown device", new Device { InstanceId = "X\\Y\\0" }.DisplayName);
    }

    [Fact]
    public void StatusText_WithProblem_DescribesCode()
    {
        var device = new Device { InstanceId = "X\\Y\\0", StatusFlags = 0x400, ProblemCode = ProblemCodes.FailedInstall };

        Assert.Equal("Code 28: drivers are not installed", device.StatusText);
    }

    [Fact]
    public void StatusText_WithoutProblem_IsOk()
    {
        Assert.Equal("OK", new Device { InstanceId = "X\\Y\\0", StatusFlags = 0x180200A }.StatusText);
    }

    [Fact]
    public void StatusText_WithoutStatus_IsUnknown()
    {
        Assert.Equal("Unknown", new Device { InstanceId = "X\\Y\\0" }.StatusText);
    }
}
