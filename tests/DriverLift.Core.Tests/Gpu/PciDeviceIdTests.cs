using DriverLift.Core.Gpu;

namespace DriverLift.Core.Tests.Gpu;

public class PciDeviceIdTests
{
    [Fact]
    public void FromHardwareIds_ReadsTheMostSpecificId()
    {
        // RX 6800 XT on the dev PC, IDs in the order Windows lists them.
        var gpu = FixtureDumps.DeviceWithHardwareId(FixtureDumps.Load(FixtureDumps.DevPc), @"PCI\VEN_1002&DEV_73BF&SUBSYS_52011849&REV_C1");

        var id = PciDeviceId.FromHardwareIds(gpu.HardwareIds);

        Assert.Equal(new PciDeviceId(0x1002, 0x73BF, 0x5201, 0x1849, 0xC1), id);
        Assert.Equal(GpuVendor.Amd, id!.Vendor);
    }

    [Theory]
    [InlineData(@"PCI\VEN_10DE&DEV_2786", 0x10DE, 0x2786, null, null, null)]
    [InlineData(@"pci\ven_8086&dev_4c8a&rev_04", 0x8086, 0x4C8A, null, null, 0x04)]
    [InlineData(@"PCI\VEN_8086&DEV_4C8A&SUBSYS_D0001458", 0x8086, 0x4C8A, 0xD000, 0x1458, null)]
    public void TryParse_AcceptsTheShorterForms(string hardwareId, int ven, int dev, int? ss, int? sv, int? rev)
    {
        Assert.True(PciDeviceId.TryParse(hardwareId, out var id));
        Assert.Equal(new PciDeviceId((ushort)ven, (ushort)dev, (ushort?)ss, (ushort?)sv, (byte?)rev), id);
    }

    [Theory]
    [InlineData(@"PCI\VEN_1002&DEV_73BF&CC_030000")]
    [InlineData(@"PCI\VEN_1002&DEV_73BF&REV_C1&SUBSYS_52011849")]
    [InlineData(@"PCI\VEN_1002")]
    [InlineData(@"PCI\VEN_10G2&DEV_73BF")]
    [InlineData(@"USB\VID_1002&PID_73BF")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_RefusesOtherIds(string? hardwareId) =>
        Assert.False(PciDeviceId.TryParse(hardwareId, out _));

    [Fact]
    public void Vendor_IsNullForOtherVendors() =>
        Assert.Null(new PciDeviceId(0x1234, 1, null, null, null).Vendor);
}
