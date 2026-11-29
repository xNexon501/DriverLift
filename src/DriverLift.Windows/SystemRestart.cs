using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Shutdown;

namespace DriverLift.Windows;

/// <summary>Restarts Windows after driver installs, only when the user asked for it.</summary>
public static unsafe class SystemRestart
{
    /// <summary>
    /// Asks Windows to restart now (<c>InitiateShutdownW</c>, local computer). WHY no grace period and no force
    /// flags: the countdown happens in the app, where the user can cancel it; without force flags applications
    /// may still ask to save their work (documented: a non-zero grace period without SHUTDOWN_FORCE_SELF is
    /// refused). The call only starts the restart; Windows may still not restart.
    /// </summary>
    /// <returns>Null when Windows accepted the request, otherwise why not.</returns>
    public static string? Restart()
    {
        if (EnableShutdownPrivilege() is { } error)
        {
            return error;
        }

        // "Hardware: Installation (Planned)": documented as a planned restart to begin or complete hardware
        // installation, the closest match for driver installs.
        uint result = PInvoke.InitiateShutdown(
            null,
            null,
            0,
            SHUTDOWN_FLAGS.SHUTDOWN_RESTART,
            SHUTDOWN_REASON.SHTDN_REASON_MAJOR_HARDWARE | SHUTDOWN_REASON.SHTDN_REASON_MINOR_INSTALLATION | SHUTDOWN_REASON.SHTDN_REASON_FLAG_PLANNED);
        return result == (uint)WIN32_ERROR.ERROR_SUCCESS ? null : $"Windows refused to restart (error {result})";
    }

    /// <summary>
    /// The shutdown privilege is in an administrator's token but disabled; a privilege has to be enabled before a
    /// call that needs it.
    /// </summary>
    private static string? EnableShutdownPrivilege()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        if (!PInvoke.OpenProcessToken(self.SafeHandle, TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES | TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
        {
            return $"could not open the process token (error {Marshal.GetLastPInvokeError()})";
        }

        using (token)
        {
            if (!PInvoke.LookupPrivilegeValue(null, PInvoke.SE_SHUTDOWN_NAME, out var luid))
            {
                return $"could not look up the shutdown privilege (error {Marshal.GetLastPInvokeError()})";
            }

            var privileges = new TOKEN_PRIVILEGES { PrivilegeCount = 1 };
            privileges.Privileges[0] = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED };

            // WHY check the last error too: AdjustTokenPrivileges succeeds even when the token lacks the privilege
            // and then sets ERROR_NOT_ALL_ASSIGNED.
            // The raw handle stays valid: the token is only disposed after this block.
            bool ok = PInvoke.AdjustTokenPrivileges((HANDLE)token.DangerousGetHandle(), false, &privileges, 0, null, null);
            int lastError = Marshal.GetLastPInvokeError();
            if (!ok || lastError == (int)WIN32_ERROR.ERROR_NOT_ALL_ASSIGNED)
            {
                return $"could not enable the shutdown privilege (error {lastError})";
            }
        }

        return null;
    }
}
