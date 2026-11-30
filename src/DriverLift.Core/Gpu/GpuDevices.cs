using DriverLift.Core.Hardware;

namespace DriverLift.Core.Gpu;

/// <summary>A graphics adapter from NVIDIA, AMD or Intel, with the PCI IDs its vendor's lookup needs.</summary>
public sealed record GpuDevice(Device Device, PciDeviceId Id)
{
    public GpuVendor Vendor => Id.Vendor!.Value;
}

public static class GpuDevices
{
    /// <summary>
    /// The display adapters in <paramref name="devices"/> that are PCI devices of a known GPU vendor, in scan order.
    /// WHY the Display class: a vendor's other PCI functions (HDMI audio, USB-C controller) share its vendor ID but
    /// are not GPUs, and a virtual display adapter (Hyper-V, remote desktop) is not a PCI device at all.
    /// </summary>
    public static IReadOnlyList<GpuDevice> Find(IEnumerable<Device> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var gpus = new List<GpuDevice>();
        foreach (var device in devices)
        {
            if (string.Equals(device.ClassName, "Display", StringComparison.OrdinalIgnoreCase)
                && PciDeviceId.FromHardwareIds(device.HardwareIds) is { Vendor: not null } id)
            {
                gpus.Add(new GpuDevice(device, id));
            }
        }

        return gpus;
    }
}
