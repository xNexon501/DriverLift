using DriverLift.Core.Gpu;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Gpu;

public class GpuDevicesTests
{
    [Fact]
    public void Dev_pc_has_the_radeon_and_the_intel_igpu_but_not_their_audio_functions()
    {
        var gpus = GpuDevices.Find(FixtureDumps.Load(FixtureDumps.DevPc).Devices);

        Assert.Equal(
            [(GpuVendor.Amd, (ushort)0x73BF), (GpuVendor.Intel, (ushort)0x4C8A)],
            gpus.Select(g => (g.Vendor, g.Id.DeviceId)).OrderBy(g => g.Vendor));
        Assert.All(gpus, g => Assert.Equal("Display", g.Device.ClassName));
    }

    [Fact]
    public void Hyper_v_vm_has_no_vendor_gpu()
    {
        Assert.Empty(GpuDevices.Find(FixtureDumps.Load(FixtureDumps.HyperVVm).Devices));
    }

    [Fact]
    public void A_display_adapter_of_another_vendor_is_left_out()
    {
        var other = new Device
        {
            InstanceId = @"PCI\VEN_1234&DEV_1111&SUBSYS_00000000&REV_02\3&1",
            ClassName = "Display",
            HardwareIds = [@"PCI\VEN_1234&DEV_1111&SUBSYS_00000000&REV_02"],
        };

        Assert.Empty(GpuDevices.Find([other]));
    }
}
