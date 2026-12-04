using Dydus.Core.Hardware;

namespace Dydus.Core.Tests.Hardware;

public class DeviceFixesTests
{
    private static readonly Guid _usbClass = new("36fc9e60-c465-11cf-8056-444553540000");
    private static readonly Guid _scsiAdapterClass = new("4d36e97b-e325-11ce-bfc1-08002be10318");
    private static readonly Guid _hdcClass = new("4d36e96a-e325-11ce-bfc1-08002be10318");

    private static Device UsbDevice(uint? problem) =>
        new() { InstanceId = @"USB\VID_046D&PID_C52B\5&1A2B3C4D&0&2", ClassGuid = _usbClass, ProblemCode = problem };

    [Fact]
    public void Problems_OnlyDevicesWithACode_HiddenToo_ByName()
    {
        Device[] devices =
        [
            UsbDevice(null) with { FriendlyName = "A working" },
            UsbDevice(43) with { FriendlyName = "C broken" },
            UsbDevice(28) with { FriendlyName = "b hidden", IsHidden = true },
        ];

        Assert.Equal(["b hidden", "C broken"], DeviceFixes.Problems(devices).Select(d => d.DisplayName));
    }

    [Fact]
    public void For_WorkingDevice_OffersNothing()
    {
        Assert.Empty(DeviceFixes.For(UsbDevice(null)));
    }

    [Fact]
    public void For_Disabled_OffersEnableOnly()
    {
        Assert.Equal([DeviceFix.Enable], DeviceFixes.For(UsbDevice(22)));
    }

    [Fact]
    public void For_RestartRequired_OffersWindowsRestartOnly()
    {
        Assert.Equal([DeviceFix.RestartWindows], DeviceFixes.For(UsbDevice(14)));
    }

    [Fact]
    public void For_DisabledInFirmware_OffersNothing()
    {
        Assert.Empty(DeviceFixes.For(UsbDevice(29)));
    }

    [Theory]
    [InlineData(10u)]
    [InlineData(28u)]
    [InlineData(31u)]
    [InlineData(43u)]
    [InlineData(999u)]
    public void For_OtherCodes_OffersRestartThenReinstall(uint code)
    {
        Assert.Equal([DeviceFix.RestartDevice, DeviceFix.ReinstallDriver], DeviceFixes.For(UsbDevice(code)));
    }

    [Theory]
    [InlineData(@"ROOT\SYSTEM\0001")]
    [InlineData(@"root\net\0000")]
    public void For_RootEnumerated_NoReinstall(string instanceId)
    {
        var device = UsbDevice(43) with { InstanceId = instanceId };

        Assert.Equal([DeviceFix.RestartDevice], DeviceFixes.For(device));
        Assert.False(DeviceFixes.CanReinstall(device));
    }

    [Fact]
    public void For_RootEnumeratedDisabled_StillOffersEnable()
    {
        var device = UsbDevice(22) with { InstanceId = @"ROOT\SYSTEM\0001" };

        Assert.Equal([DeviceFix.Enable], DeviceFixes.For(device));
    }

    [Fact]
    public void For_EnumeratorNamedLikeRoot_IsNotRootEnumerated()
    {
        var device = UsbDevice(43) with { InstanceId = @"ROOTHUB\X\0" };

        Assert.True(DeviceFixes.CanReinstall(device));
    }

    [Fact]
    public void For_StorageControllers_NoReinstall()
    {
        Assert.Equal([DeviceFix.RestartDevice], DeviceFixes.For(UsbDevice(10) with { ClassGuid = _scsiAdapterClass }));
        Assert.Equal([DeviceFix.RestartDevice], DeviceFixes.For(UsbDevice(10) with { ClassGuid = _hdcClass }));
    }

    [Theory]
    [InlineData(28u, true)]
    [InlineData(10u, true)]
    [InlineData(43u, false)]
    [InlineData(22u, false)]
    [InlineData(null, false)]
    public void SuggestDriverCheck_OnlyForDriverProblems(uint? code, bool expected)
    {
        Assert.Equal(expected, DeviceFixes.SuggestDriverCheck(UsbDevice(code)));
    }
}
