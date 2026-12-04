using Dydus.Core.Hardware;

namespace Dydus.Core.Tests.Hardware;

public class DeviceFixesTests
{
    private static readonly Guid _usbClass = new("36fc9e60-c465-11cf-8056-444553540000");
    private static readonly Guid _scsiAdapterClass = new("4d36e97b-e325-11ce-bfc1-08002be10318");
    private static readonly Guid _hdcClass = new("4d36e96a-e325-11ce-bfc1-08002be10318");

    private static readonly Guid _diskDriveClass = new("4d36e967-e325-11ce-bfc1-08002be10318");

    /// <summary>The fixes for a device that is alone in the tree (nothing below it).</summary>
    private static IReadOnlyList<DeviceFix> For(Device device) => DeviceFixes.For(device, [device]);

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
        Assert.Empty(For(UsbDevice(null)));
    }

    [Fact]
    public void For_Disabled_OffersEnableOnly()
    {
        Assert.Equal([DeviceFix.Enable], For(UsbDevice(22)));
    }

    [Fact]
    public void For_RestartRequired_OffersWindowsRestartOnly()
    {
        Assert.Equal([DeviceFix.RestartWindows], For(UsbDevice(14)));
    }

    [Fact]
    public void For_DisabledInFirmware_OffersNothing()
    {
        Assert.Empty(For(UsbDevice(29)));
    }

    [Theory]
    [InlineData(10u)]
    [InlineData(28u)]
    [InlineData(31u)]
    [InlineData(43u)]
    [InlineData(999u)]
    public void For_OtherCodes_OffersRestartThenReinstall(uint code)
    {
        Assert.Equal([DeviceFix.RestartDevice, DeviceFix.ReinstallDriver], For(UsbDevice(code)));
    }

    [Theory]
    [InlineData(21u)]
    [InlineData(47u)]
    [InlineData(54u)]
    public void For_CodesFixedByAWindowsRestart_OfferWindowsRestartOnly(uint code)
    {
        Assert.Equal([DeviceFix.RestartWindows], For(UsbDevice(code)));
        Assert.False(DeviceFixes.HasNoFix(UsbDevice(code)));
    }

    [Theory]
    [InlineData(29u)]
    [InlineData(46u)]
    [InlineData(51u)]
    [InlineData(53u)]
    [InlineData(55u)]
    [InlineData(56u)]
    [InlineData(57u)]
    public void For_CodesNothingCanFix_OfferNothing(uint code)
    {
        Assert.Empty(For(UsbDevice(code)));
        Assert.True(DeviceFixes.HasNoFix(UsbDevice(code)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(43u)]
    [InlineData(22u)]
    public void HasNoFix_FalseForFixableOrWorking(uint? code)
    {
        Assert.False(DeviceFixes.HasNoFix(UsbDevice(code)));
    }

    [Theory]
    [InlineData(@"ROOT\SYSTEM\0001")]
    [InlineData(@"root\net\0000")]
    [InlineData(@"SWD\MMDEVAPI\{0.0.0.00000000}.{abc}")]
    [InlineData(@"swd\printenum\{123}")]
    [InlineData(@"HTREE\ROOT\0")]
    public void For_SoftwareEnumerated_NoReinstall(string instanceId)
    {
        var device = UsbDevice(43) with { InstanceId = instanceId };

        Assert.Equal([DeviceFix.RestartDevice], For(device));
        Assert.False(DeviceFixes.CanReinstall(device, [device]));
    }

    [Fact]
    public void For_RootEnumeratedDisabled_StillOffersEnable()
    {
        var device = UsbDevice(22) with { InstanceId = @"ROOT\SYSTEM\0001" };

        Assert.Equal([DeviceFix.Enable], For(device));
    }

    [Fact]
    public void For_EnumeratorNamedLikeRoot_IsNotRootEnumerated()
    {
        var device = UsbDevice(43) with { InstanceId = @"ROOTHUB\X\0" };

        Assert.True(DeviceFixes.CanReinstall(device, [device]));
    }

    [Fact]
    public void For_StorageControllers_NoReinstall()
    {
        Assert.Equal([DeviceFix.RestartDevice], For(UsbDevice(10) with { ClassGuid = _scsiAdapterClass }));
        Assert.Equal([DeviceFix.RestartDevice], For(UsbDevice(10) with { ClassGuid = _hdcClass }));
    }

    [Fact]
    public void For_DiskBelowTheDevice_NoReinstall()
    {
        // A USB controller with a hub, a USB storage device and a disk below it: uninstalling it removes the disk.
        var controller = UsbDevice(43) with { InstanceId = @"PCI\VEN_8086&DEV_A36D\3&1&0&A0" };
        Device[] tree =
        [
            controller,
            UsbDevice(null) with { InstanceId = @"USB\ROOT_HUB30\4&1&0&0", ParentInstanceId = controller.InstanceId },
            UsbDevice(null) with { InstanceId = @"USB\VID_0781&PID_5581\1", ParentInstanceId = @"usb\root_hub30\4&1&0&0" },
            UsbDevice(null) with { InstanceId = @"USBSTOR\DISK&VEN_SANDISK\1&0", ParentInstanceId = @"USB\VID_0781&PID_5581\1", ClassGuid = _diskDriveClass },
        ];

        Assert.Equal([DeviceFix.RestartDevice], DeviceFixes.For(controller, tree));
    }

    [Fact]
    public void For_StorageControllerBelowTheDevice_NoReinstall()
    {
        var port = UsbDevice(10) with { InstanceId = @"PCI\VEN_8086&DEV_7AB8\3&1&0&E0" };
        var nvme = UsbDevice(null) with { InstanceId = @"PCI\VEN_144D&DEV_A80A\4&1&0&0", ParentInstanceId = port.InstanceId, ClassGuid = _scsiAdapterClass };

        Assert.False(DeviceFixes.CanReinstall(port, [port, nvme]));
    }

    [Fact]
    public void For_OnlyOtherDevicesBelow_ReinstallOffered()
    {
        // A graphics card with a monitor below it, and a disk elsewhere in the tree.
        var gpu = UsbDevice(43) with { InstanceId = @"PCI\VEN_10DE&DEV_2484\4&1&0&8" };
        Device[] tree =
        [
            gpu,
            UsbDevice(null) with { InstanceId = @"DISPLAY\GSM5B7F\5&1&0&UID4352", ParentInstanceId = gpu.InstanceId },
            UsbDevice(null) with { InstanceId = @"SCSI\DISK&VEN_NVME\5&2&0&0", ParentInstanceId = @"PCI\OTHER\1", ClassGuid = _diskDriveClass },
        ];

        Assert.Equal([DeviceFix.RestartDevice, DeviceFix.ReinstallDriver], DeviceFixes.For(gpu, tree));
    }

    [Fact]
    public void CanReinstall_ParentLoop_Ends()
    {
        // Two devices that name each other as parent (a broken read): the walk must still end.
        var a = UsbDevice(43) with { InstanceId = @"USB\A\1", ParentInstanceId = @"USB\B\1" };
        var b = UsbDevice(null) with { InstanceId = @"USB\B\1", ParentInstanceId = @"USB\A\1" };

        Assert.True(DeviceFixes.CanReinstall(a, [a, b]));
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
