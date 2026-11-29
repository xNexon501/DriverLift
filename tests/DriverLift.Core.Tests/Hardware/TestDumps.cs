using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Hardware;

/// <summary>Small hand-made dumps. IDs are shaped like real ones; serials and MAC addresses are made up.</summary>
internal static class TestDumps
{
    public const string BluetoothMac = "A1B2C3D4E5F6";

    public static Device Gpu { get; } = new()
    {
        InstanceId = @"PCI\VEN_1002&DEV_73BF&SUBSYS_0E3A1002&REV_C1\6&2A6D13B6&0&00000019",
        Description = "AMD Radeon RX 6800 XT",
        Manufacturer = "Advanced Micro Devices, Inc.",
        Enumerator = "PCI",
        ClassGuid = new Guid("4d36e968-e325-11ce-bfc1-08002be10318"),
        ClassName = "Display",
        ClassDescription = "Display adapters",
        HardwareIds = [@"PCI\VEN_1002&DEV_73BF&SUBSYS_0E3A1002&REV_C1", @"PCI\VEN_1002&DEV_73BF&SUBSYS_0E3A1002"],
        CompatibleIds = [@"PCI\VEN_1002&DEV_73BF&REV_C1", @"PCI\VEN_1002&CC_030000"],
        StatusFlags = 0x180200A,
        Driver = new InstalledDriver
        {
            Version = "32.0.21045.29003",
            Date = new DateOnly(2026, 11, 17),
            Provider = "Advanced Micro Devices, Inc.",
            InfPath = "oem12.inf",
            InfSection = "ati2mtag_Navi21",
            MatchingDeviceId = @"PCI\VEN_1002&DEV_73BF&SUBSYS_0E3A1002&REV_C1",
            Rank = 0xFF0000,
        },
    };

    public static Device UsbStick { get; } = new()
    {
        InstanceId = @"USBSTOR\DISK&VEN_SANDISK&PROD_CRUZER&REV_1.00\4C530001234567891234&0",
        Description = "SanDisk Cruzer USB Device",
        Enumerator = "USBSTOR",
        ClassName = "DiskDrive",
        ClassDescription = "Disk drives",
        HardwareIds = [@"USBSTOR\DiskSanDisk_Cruzer_________1.00"],
        StatusFlags = 0x180200A,
    };

    public static Device BluetoothHeadphones { get; } = new()
    {
        InstanceId = $@"BTHENUM\{{0000110B-0000-1000-8000-00805F9B34FB}}_VID&0001004C_PID&2024\7&211DF7B1&0&{BluetoothMac}_C00000000",
        FriendlyName = "Anna's AirPods Pro",
        Description = "Anna's AirPods Pro",
        Enumerator = "BTHENUM",
        ClassName = "Bluetooth",
        ClassDescription = "Bluetooth",
        HardwareIds = [@"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&2024"],
        StatusFlags = 0x180200A,
    };

    public static Device BluetoothLe { get; } = new()
    {
        InstanceId = $@"BTHLE\DEV_{BluetoothMac}\8&3A1B2C3D&0&{BluetoothMac}",
        FriendlyName = "Anna's Mouse",
        Enumerator = "BTHLE",
        ClassName = "Bluetooth",
        HardwareIds = [$@"BTHLE\DEV_{BluetoothMac}"],
        Driver = new InstalledDriver { MatchingDeviceId = $@"BTHLE\DEV_{BluetoothMac}" },
        StatusFlags = 0x180200A,
    };

    public static Device MissingDriver { get; } = new()
    {
        InstanceId = @"PCI\VEN_8086&DEV_43E8&SUBSYS_D0001458&REV_11\3&11583659&0&A8",
        Description = "PCI Device",
        Enumerator = "PCI",
        HardwareIds = [@"PCI\VEN_8086&DEV_43E8&SUBSYS_D0001458&REV_11"],
        StatusFlags = 0x1802400,
        ProblemCode = ProblemCodes.FailedInstall,
    };

    public static HardwareDump Create() => new()
    {
        CreatedUtc = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero),
        ToolVersion = "0.1.0",
        System = new SystemInfo
        {
            OsVersion = "10.0.26100",
            OsBuild = 26100,
            OsRevision = 4061,
            OsDisplayVersion = "24H2",
            OsEdition = "Professional",
            Architecture = "X64",
            SystemManufacturer = "Gigabyte Technology Co., Ltd.",
            SystemProductName = "Z590 D",
            BiosVersion = "F11b",
        },
        Devices = [Gpu, UsbStick, BluetoothHeadphones, BluetoothLe, MissingDriver],
    };
}
