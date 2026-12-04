using Dydus.Core.Drivers;

namespace Dydus.Core.Hardware;

/// <summary>What the user can do about a device that reports a problem code.</summary>
public enum DeviceFix
{
    /// <summary>Turn a disabled device (code 22) back on.</summary>
    Enable,

    /// <summary>Stop and start the device again, keeping its driver.</summary>
    RestartDevice,

    /// <summary>Uninstall the device and let Windows find it again and install the best driver it has.</summary>
    ReinstallDriver,

    /// <summary>Windows itself asks for a restart (code 14).</summary>
    RestartWindows,
}

/// <summary>
/// Which fixes are offered for a device with a problem code. Pure logic: the actions themselves are in the Windows
/// project. Source for the codes: Microsoft Learn, "Device Manager error messages" and the per-code pages.
/// </summary>
public static class DeviceFixes
{
    /// <summary>Every device that reports a problem code, hidden ones too, by name.</summary>
    public static IReadOnlyList<Device> Problems(IEnumerable<Device> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return [.. devices.Where(d => d.ProblemCode is not null).OrderBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// The fixes offered for <paramref name="device"/>, in the order they are shown. Empty for a device without a
    /// problem code (nothing to fix) and for code 29 (disabled in the firmware: only the firmware setup can turn it
    /// on).
    /// </summary>
    public static IReadOnlyList<DeviceFix> For(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.ProblemCode switch
        {
            null => [],
            ProblemCodes.Disabled => [DeviceFix.Enable],
            ProblemCodes.RestartRequired => [DeviceFix.RestartWindows],
            ProblemCodes.DisabledInFirmware => [],
            _ when !CanReinstall(device) => [DeviceFix.RestartDevice],
            _ => [DeviceFix.RestartDevice, DeviceFix.ReinstallDriver],
        };
    }

    /// <summary>
    /// Whether the device may be uninstalled and found again. Not for root-enumerated devices (<c>ROOT\...</c>): no
    /// bus reports them, so re-enumeration does not bring them back once uninstalled; only the software that made
    /// them could. Not for storage controllers (the boot-critical classes that are never updated automatically
    /// either): uninstalling the controller of the system disk can leave Windows unable to boot.
    /// </summary>
    public static bool CanReinstall(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        bool rootEnumerated = device.InstanceId.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase);
        bool bootCritical = device.ClassGuid is { } cls && DriverRanker.BootCriticalClasses.Contains(cls);
        return !rootEnumerated && !bootCritical;
    }

    /// <summary>The device's problem is fixed by a (new) driver, so the Drivers tab may have one for it.</summary>
    public static bool SuggestDriverCheck(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ProblemCodes.IsDriverProblem(device.ProblemCode);
    }
}
