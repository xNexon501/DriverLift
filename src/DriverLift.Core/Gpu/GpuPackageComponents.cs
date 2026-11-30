using DriverLift.Core.Hardware;

namespace DriverLift.Core.Gpu;

/// <summary>
/// Devices whose driver ships in a graphics card vendor's package rather than on its own: the card's software
/// components, its other PCI functions (HDMI/DP audio controller, USB-C controller) and the audio devices under them,
/// and the vendor's root-enumerated helpers (AMD Crash Defender, AMD Controller Emulation and the like).
/// WHY they are never offered a driver from Windows Update or the catalog: such a driver gets out of step with the
/// vendor's package, exactly like an INF-only display driver, and most of these are add-ons nobody asked for.
/// </summary>
public static class GpuPackageComponents
{
    /// <summary>The package components among <paramref name="devices"/>, in scan order. GPUs themselves are not included.</summary>
    public static IReadOnlyList<Device> Find(IReadOnlyCollection<Device> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var gpus = GpuDevices.Find(devices);
        if (gpus.Count == 0)
        {
            return [];
        }

        var gpuIds = new HashSet<string>(gpus.Select(g => g.Device.InstanceId), StringComparer.OrdinalIgnoreCase);
        var cardFunctionIds = new HashSet<string>(
            devices.Where(d => !gpuIds.Contains(d.InstanceId) && gpus.Any(g => IsOtherFunctionOf(d, g))).Select(d => d.InstanceId),
            StringComparer.OrdinalIgnoreCase);
        var vendors = gpus.Select(g => g.Vendor).ToHashSet();

        return [.. devices.Where(d =>
            !gpuIds.Contains(d.InstanceId)
            && (cardFunctionIds.Contains(d.InstanceId)
                || IsChildOf(d, "SWD", gpuIds)
                || IsChildOf(d, "HDAUDIO", cardFunctionIds)
                || IsVendorRootDevice(d, vendors)))];
    }

    /// <summary>
    /// The HDMI/DP audio devices of one card: HDAUDIO devices under the card's other PCI functions, in scan order. The
    /// vendor's package carries their driver next to the display driver.
    /// </summary>
    public static IReadOnlyList<Device> AudioOf(GpuDevice gpu, IReadOnlyCollection<Device> devices)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(devices);
        var functionIds = new HashSet<string>(
            devices.Where(d => !string.Equals(d.InstanceId, gpu.Device.InstanceId, StringComparison.OrdinalIgnoreCase) && IsOtherFunctionOf(d, gpu)).Select(d => d.InstanceId),
            StringComparer.OrdinalIgnoreCase);
        return [.. devices.Where(d => IsChildOf(d, "HDAUDIO", functionIds))];
    }

    /// <summary>
    /// Another function of the same PCI card: same parent (so the same bus), same PCI device number, same vendor.
    /// WHY the device number and not just the parent: an integrated GPU sits on the root bus next to every chipset
    /// device of the same vendor (Intel iGPU and Intel SMBus, LPC, ME ...); only the functions of one PCI device
    /// share its device number. The PCI address keeps the device number in its high word.
    /// </summary>
    private static bool IsOtherFunctionOf(Device device, GpuDevice gpu) =>
        device.ParentInstanceId is { } parent
        && string.Equals(parent, gpu.Device.ParentInstanceId, StringComparison.OrdinalIgnoreCase)
        && device.Address is { } address
        && gpu.Device.Address is { } gpuAddress
        && address >> 16 == gpuAddress >> 16
        && PciDeviceId.FromHardwareIds(device.HardwareIds)?.VendorId == gpu.Id.VendorId;

    /// <summary>
    /// A child of one of <paramref name="parentIds"/> created by <paramref name="enumerator"/>.
    /// WHY SWD under a GPU: a driver's INF adds software components (OpenCL, support services) with AddComponent, and
    /// Windows creates each one as a software device under that device. Monitors are children of the GPU too, but come
    /// from the DISPLAY enumerator and keep their own drivers. WHY HDAUDIO under a card function: that is the card's
    /// HDMI/DP audio; USB devices plugged into a USB-C port on the card sit under its USB controller and stay.
    /// </summary>
    private static bool IsChildOf(Device device, string enumerator, HashSet<string> parentIds) =>
        string.Equals(EnumeratorOf(device), enumerator, StringComparison.OrdinalIgnoreCase)
        && device.ParentInstanceId is { } parent
        && parentIds.Contains(parent);

    /// <summary>
    /// A root-enumerated device whose driver comes from the vendor of a GPU in this PC. WHY: the graphics package
    /// creates these itself (AMD Crash Defender is <c>ROOT\AMDLOG</c>), no bus reports them.
    /// </summary>
    private static bool IsVendorRootDevice(Device device, HashSet<GpuVendor> vendors) =>
        string.Equals(EnumeratorOf(device), "ROOT", StringComparison.OrdinalIgnoreCase)
        && device.Driver?.Provider is { } provider
        && vendors.Any(v => IsVendorName(provider, v));

    /// <summary>Driver provider names as the vendors write them in their INF files, e.g. "Advanced Micro Devices, Inc." or "AMD".</summary>
    internal static bool IsVendorName(string provider, GpuVendor vendor) => vendor switch
    {
        GpuVendor.Amd => StartsWithWord(provider, "AMD") || StartsWithWord(provider, "Advanced Micro Devices") || StartsWithWord(provider, "ATI Technologies"),
        GpuVendor.Nvidia => StartsWithWord(provider, "NVIDIA"),
        GpuVendor.Intel => StartsWithWord(provider, "Intel"),
        _ => false,
    };

    private static bool StartsWithWord(string text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase)
        && (text.Length == word.Length || !char.IsLetterOrDigit(text[word.Length]));

    private static string EnumeratorOf(Device device)
    {
        if (!string.IsNullOrEmpty(device.Enumerator))
        {
            return device.Enumerator;
        }

        int slash = device.InstanceId.IndexOf('\\', StringComparison.Ordinal);
        return slash > 0 ? device.InstanceId[..slash] : device.InstanceId;
    }
}
