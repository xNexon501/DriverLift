using DriverLift.Core.Hardware;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace DriverLift.Windows;

public static class DeviceRestart
{
    /// <summary>
    /// Whether Windows says the device needs a restart to work as installed: the devnode status flag
    /// <c>DN_NEED_RESTART</c> or the problem code <c>CM_PROB_NEED_RESTART</c> (14, "restart your computer"). WHY this
    /// and not a vendor's own signal: it is the same for every vendor, and it is Windows that loads the new driver.
    /// </summary>
    public static bool Needed(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return (device.StatusFlags is { } flags && (flags & (uint)CM_DEVNODE_STATUS_FLAGS.DN_NEED_RESTART) != 0)
            || device.ProblemCode == (uint)CM_PROB.CM_PROB_NEED_RESTART;
    }
}
