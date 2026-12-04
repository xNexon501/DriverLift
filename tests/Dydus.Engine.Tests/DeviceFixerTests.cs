using Dydus.Core.Hardware;
using Dydus.Windows;

namespace Dydus.Engine.Tests;

public class DeviceFixerTests
{
    private static readonly DeviceActionResult _ok = new(true, false, null);

    private static Device Device(uint? problem) => new() { InstanceId = @"USB\X\1", FriendlyName = "X", StatusFlags = 0, ProblemCode = problem };

    [Fact]
    public void Interpret_NoProblemAfterwards_Works()
    {
        var outcome = DeviceFixer.Interpret(_ok, Device(null), false);

        Assert.Equal(DeviceFixResult.Works, outcome.Result);
        Assert.Null(outcome.Message);
    }

    [Fact]
    public void Interpret_ProblemLeft_StillProblemWithStatus()
    {
        var outcome = DeviceFixer.Interpret(_ok, Device(43), false);

        Assert.Equal(DeviceFixResult.StillProblem, outcome.Result);
        Assert.Equal("Code 43: device reported a problem", outcome.Message);
    }

    [Fact]
    public void Interpret_RebootFromTheAction_RestartWindows()
    {
        var outcome = DeviceFixer.Interpret(_ok with { RebootRequired = true }, Device(null), false);

        Assert.Equal(DeviceFixResult.RestartWindows, outcome.Result);
    }

    [Fact]
    public void Interpret_DeviceNeedsRestart_RestartWindowsEvenWithAProblemCode()
    {
        var outcome = DeviceFixer.Interpret(_ok, Device(14), true);

        Assert.Equal(DeviceFixResult.RestartWindows, outcome.Result);
    }

    [Fact]
    public void Interpret_DeviceGone_NotBack()
    {
        var outcome = DeviceFixer.Interpret(_ok, null, false);

        Assert.Equal(DeviceFixResult.NotBack, outcome.Result);
        Assert.Null(outcome.Device);
    }

    [Fact]
    public void Interpret_DeviceGoneButRebootPending_RestartWindows()
    {
        // An uninstall that Windows finishes only at restart: the device comes back then.
        var outcome = DeviceFixer.Interpret(_ok with { RebootRequired = true }, null, false);

        Assert.Equal(DeviceFixResult.RestartWindows, outcome.Result);
    }

    [Fact]
    public void Interpret_Failed_KeepsErrorAndCurrentDevice()
    {
        var device = Device(43);
        var outcome = DeviceFixer.Interpret(new DeviceActionResult(false, false, "SetupDiCallClassInstaller failed"), device, false);

        Assert.Equal(DeviceFixResult.Failed, outcome.Result);
        Assert.Equal("SetupDiCallClassInstaller failed", outcome.Message);
        Assert.Same(device, outcome.Device);
    }
}
