using DriverLift.Core.Gpu;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Gpu;

/// <summary>Device tree modeled on the dev PC (RX 6800 XT behind a PCIe switch, Intel UHD 750 on the root bus), read 2026-11-30.</summary>
public class GpuPackageComponentsTests
{
    private const string AmdSwitchPort = @"PCI\VEN_1002&DEV_1479&SUBSYS_14791002&REV_00\5&266BBD08&1&000008";
    private const string IntelRootBus = @"ACPI\PNP0A08\0";
    private const string RootTree = @"HTREE\ROOT\0";

    private static readonly Device _radeon = Pci(@"PCI\VEN_1002&DEV_73BF&SUBSYS_52011849&REV_C1", "6&42AAD26&0&00000008", AmdSwitchPort, 0, 0, "Display");
    private static readonly Device _radeonAudioBus = Pci(@"PCI\VEN_1002&DEV_AB28&SUBSYS_AB281002&REV_00", "6&42AAD26&0&01000008", AmdSwitchPort, 0, 1, "System");
    private static readonly Device _radeonUsb = Pci(@"PCI\VEN_1002&DEV_73A6&SUBSYS_73A61002&REV_00", "6&42AAD26&0&02000008", AmdSwitchPort, 0, 2, "USB");
    private static readonly Device _radeonUcsi = Pci(@"PCI\VEN_1002&DEV_73A4&SUBSYS_04081002&REV_00", "6&42AAD26&0&03000008", AmdSwitchPort, 0, 3, "UCM");
    private static readonly Device _uhd750 = Pci(@"PCI\VEN_8086&DEV_4C8A&SUBSYS_D0001458&REV_04", "3&11583659&0&10", IntelRootBus, 2, 0, "Display");
    private static readonly Device _intelMei = Pci(@"PCI\VEN_8086&DEV_43E0&SUBSYS_1C3A1458&REV_11", "3&11583659&0&B0", IntelRootBus, 22, 0, "System");

    [Fact]
    public void Dev_pc_components_of_the_radeon_package_are_found()
    {
        Device[] devices =
        [
            _radeon, _radeonAudioBus, _radeonUsb, _radeonUcsi, _uhd750, _intelMei,
            Child(@"SWD\DRIVERENUM\AMDOCL&7&7CA0005&0", @"SWC\AMDOCL-25.10", _radeon, "SWD", "SoftwareComponent", "Advanced Micro Devices, Inc."),
            Child(@"SWD\DRIVERENUM\AMDWIN&7&7CA0005&0", @"SWC\AMDWIN-25.10", _radeon, "SWD", "SoftwareComponent", "Advanced Micro Devices, Inc."),
            Child(@"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008\7&28FCBBD1&0&0001", @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008", _radeonAudioBus, "HDAUDIO", "MEDIA", "Advanced Micro Devices"),
            Root(@"ROOT\AMDLOG\0000", @"ROOT\AMDLOG", "System", "Advanced Micro Devices, Inc."),
            Root(@"ROOT\AMDXE\0000", @"ROOT\AMDXE", "System", "AMD"),
        ];

        var found = GpuPackageComponents.Find(devices).Select(d => d.InstanceId).ToList();

        Assert.Equal(
            [
                _radeonAudioBus.InstanceId, _radeonUsb.InstanceId, _radeonUcsi.InstanceId,
                @"SWD\DRIVERENUM\AMDOCL&7&7CA0005&0", @"SWD\DRIVERENUM\AMDWIN&7&7CA0005&0",
                @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008\7&28FCBBD1&0&0001",
                @"ROOT\AMDLOG\0000", @"ROOT\AMDXE\0000",
            ],
            found);
    }

    [Fact]
    public void Gpus_themselves_are_not_components()
    {
        Assert.Empty(GpuPackageComponents.Find([_radeon, _uhd750]));
    }

    [Fact]
    public void Chipset_devices_next_to_an_integrated_gpu_are_not_card_functions()
    {
        // Same parent (root bus) and same vendor as the UHD 750, but another PCI device number.
        Assert.Empty(GpuPackageComponents.Find([_uhd750, _intelMei]));
    }

    [Fact]
    public void A_function_of_another_vendor_in_the_same_slot_is_left_alone()
    {
        var other = Pci(@"PCI\VEN_1B21&DEV_2142&SUBSYS_00000000&REV_00", "6&42AAD26&0&04000008", AmdSwitchPort, 0, 4, "USB");

        Assert.Empty(GpuPackageComponents.Find([_radeon, other]));
    }

    [Fact]
    public void Monitors_and_usb_devices_on_the_card_keep_their_own_drivers()
    {
        var monitor = Child(@"DISPLAY\GSM5BBF\7&1&0&UID4353", @"MONITOR\GSM5BBF", _radeon, "DISPLAY", "Monitor", "Microsoft");
        var usbHub = Child(@"USB\ROOT_HUB30\7&2&0", @"USB\ROOT_HUB30&VID1002&PID73A6", _radeonUsb, "USB", "USB", "Microsoft");

        var found = GpuPackageComponents.Find([_radeon, _radeonUsb, monitor, usbHub]);

        Assert.Equal([_radeonUsb.InstanceId], found.Select(d => d.InstanceId));
    }

    [Fact]
    public void Root_devices_count_only_for_the_vendor_of_a_gpu_in_this_pc()
    {
        var amdHelper = Root(@"ROOT\AMDLOG\0000", @"ROOT\AMDLOG", "System", "Advanced Micro Devices, Inc.");
        var otherRoot = Root(@"ROOT\VMS_VSMP\0000", @"ROOT\VMS_VSMP", "Net", "Microsoft");

        Assert.Empty(GpuPackageComponents.Find([_uhd750, amdHelper, otherRoot]));
        Assert.Equal([amdHelper.InstanceId], GpuPackageComponents.Find([_radeon, amdHelper, otherRoot]).Select(d => d.InstanceId));
    }

    [Fact]
    public void No_gpu_no_components()
    {
        Assert.Empty(GpuPackageComponents.Find([Root(@"ROOT\AMDLOG\0000", @"ROOT\AMDLOG", "System", "AMD")]));
    }

    [Fact]
    public void Old_dumps_without_parent_or_address_find_only_root_helpers()
    {
        var radeon = _radeon with { ParentInstanceId = null, Address = null };
        var audioBus = _radeonAudioBus with { ParentInstanceId = null, Address = null };
        var helper = Root(@"ROOT\AMDLOG\0000", @"ROOT\AMDLOG", "System", "AMD") with { ParentInstanceId = null };

        Assert.Equal([helper.InstanceId], GpuPackageComponents.Find([radeon, audioBus, helper]).Select(d => d.InstanceId));
    }

    [Fact]
    public void Parent_ids_match_case_insensitively()
    {
        // Windows reports DEVPKEY_Device_Parent with a lower-case instance part ("6&42aad26&0&00000008").
        var component = Child(@"SWD\DRIVERENUM\AMDOCL&7&7CA0005&0", @"SWC\AMDOCL-25.10", _radeon, "SWD", "SoftwareComponent", "AMD") with
        {
            ParentInstanceId = _radeon.InstanceId.ToLowerInvariant(),
        };

        Assert.Single(GpuPackageComponents.Find([_radeon, component]));
    }

    [Fact]
    public void Audio_of_a_card_is_the_hdaudio_device_under_its_audio_function()
    {
        var hdmi = Child(@"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008\7&28FCBBD1&0&0001", @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008", _radeonAudioBus, "HDAUDIO", "MEDIA", "Advanced Micro Devices");
        var ocl = Child(@"SWD\DRIVERENUM\AMDOCL&7&7CA0005&0", @"SWC\AMDOCL-25.10", _radeon, "SWD", "SoftwareComponent", "AMD");
        var usbHub = Child(@"USB\ROOT_HUB30\7&2&0", @"USB\ROOT_HUB30&VID1002&PID73A6", _radeonUsb, "USB", "USB", "Microsoft");
        Device[] devices = [_radeon, _radeonAudioBus, _radeonUsb, _uhd750, hdmi, ocl, usbHub];

        Assert.Equal([hdmi.InstanceId], GpuPackageComponents.AudioOf(GpuDevices.From(_radeon)!, devices).Select(d => d.InstanceId));
        Assert.Empty(GpuPackageComponents.AudioOf(GpuDevices.From(_uhd750)!, devices));
    }

    [Fact]
    public void Audio_of_another_card_is_not_included()
    {
        // A second Radeon in another slot (other switch port), with its own HDMI audio.
        const string otherPort = @"PCI\VEN_1002&DEV_1479&SUBSYS_14791002&REV_00\5&266BBD08&1&000010";
        var second = Pci(@"PCI\VEN_1002&DEV_744C&SUBSYS_0E3B1002&REV_C8", "6&1111&0&00000010", otherPort, 0, 0, "Display");
        var secondBus = Pci(@"PCI\VEN_1002&DEV_AB30&SUBSYS_AB301002&REV_00", "6&1111&0&01000010", otherPort, 0, 1, "System");
        var secondHdmi = Child(@"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008\7&2&0&0001", @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008", secondBus, "HDAUDIO", "MEDIA", "AMD");
        var hdmi = Child(@"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008\7&1&0&0001", @"HDAUDIO\FUNC_01&VEN_1002&DEV_AA01&SUBSYS_00AA0100&REV_1008", _radeonAudioBus, "HDAUDIO", "MEDIA", "AMD");

        var audio = GpuPackageComponents.AudioOf(GpuDevices.From(second)!, [_radeon, _radeonAudioBus, hdmi, second, secondBus, secondHdmi]);

        Assert.Equal([secondHdmi.InstanceId], audio.Select(d => d.InstanceId));
    }

    [Theory]
    [InlineData("AMD", GpuVendor.Amd, true)]
    [InlineData("Advanced Micro Devices, Inc.", GpuVendor.Amd, true)]
    [InlineData("ATI Technologies Inc.", GpuVendor.Amd, true)]
    [InlineData("AMDX Software", GpuVendor.Amd, false)]
    [InlineData("NVIDIA", GpuVendor.Nvidia, true)]
    [InlineData("NVIDIA Corporation", GpuVendor.Nvidia, true)]
    [InlineData("Intel", GpuVendor.Intel, true)]
    [InlineData("Intel(R) Corporation", GpuVendor.Intel, true)]
    [InlineData("Intelligent Devices", GpuVendor.Intel, false)]
    [InlineData("Microsoft", GpuVendor.Amd, false)]
    public void Vendor_names(string provider, GpuVendor vendor, bool expected)
    {
        Assert.Equal(expected, GpuPackageComponents.IsVendorName(provider, vendor));
    }

    private static Device Pci(string hardwareId, string instance, string parent, uint deviceNumber, uint function, string className) => new()
    {
        InstanceId = hardwareId + "\\" + instance,
        Enumerator = "PCI",
        ParentInstanceId = parent,
        Address = (deviceNumber << 16) | function,
        ClassName = className,
        HardwareIds = [hardwareId],
    };

    private static Device Child(string instanceId, string hardwareId, Device parent, string enumerator, string className, string provider) => new()
    {
        InstanceId = instanceId,
        Enumerator = enumerator,
        ParentInstanceId = parent.InstanceId,
        ClassName = className,
        HardwareIds = [hardwareId],
        Driver = new InstalledDriver { Provider = provider, Version = "1.0.0.0" },
    };

    private static Device Root(string instanceId, string hardwareId, string className, string provider) => new()
    {
        InstanceId = instanceId,
        Enumerator = "ROOT",
        ParentInstanceId = RootTree,
        ClassName = className,
        HardwareIds = [hardwareId],
        Driver = new InstalledDriver { Provider = provider, Version = "1.0.0.0" },
    };
}
