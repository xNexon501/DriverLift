using System.Runtime.InteropServices;
using global::Windows.Win32;
using global::Windows.Win32.System.Power;

namespace DriverLift.Windows;

public static class PowerInfo
{
    /// <summary>
    /// Whether this PC looks like a laptop: it has a lid switch, or a battery that isn't a UPS. WHY not
    /// <c>GetSystemPowerStatus</c>: its battery flag doesn't tell a laptop battery from a UPS on a desktop, while
    /// <c>SYSTEM_POWER_CAPABILITIES</c> marks UPS batteries as short-term. False when Windows can't say.
    /// </summary>
    public static unsafe bool IsLaptop()
    {
        SYSTEM_POWER_CAPABILITIES caps = default;
        var status = PInvoke.CallNtPowerInformation(
            POWER_INFORMATION_LEVEL.SystemPowerCapabilities,
            default,
            new Span<byte>(&caps, Marshal.SizeOf<SYSTEM_POWER_CAPABILITIES>()));
        if (status.Value != 0)
        {
            return false;
        }

        return caps.LidPresent || (caps.SystemBatteriesPresent && !caps.BatteriesAreShortTerm);
    }
}
