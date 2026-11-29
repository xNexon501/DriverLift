using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Com;
using Windows.Win32.System.Restore;

namespace DriverLift.Windows;

public enum RestorePointResult
{
    Created,

    /// <summary>System Restore is turned off (STATEMGRSTATUS ERROR_SERVICE_DISABLED).</summary>
    Disabled,

    Failed,
}

/// <summary>An open restore point (BEGIN_SYSTEM_CHANGE sent); end it once the installs are done.</summary>
public sealed record RestorePointHandle(long SequenceNumber);

/// <summary>
/// System Restore points through <c>SRSetRestorePointW</c> (srclient.dll, as the docs say; loaded on first use).
/// WHY the frequency setting: by default Windows silently reuses a restore point from the last 24 hours (the call
/// still succeeds), so a second update on the same day would have no restore point of its own. For the call,
/// <c>SystemRestorePointCreationFrequency</c> is set to 0 and put back afterwards.
/// </summary>
public static unsafe class RestorePoint
{
    private const string SystemRestoreKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";

    /// <summary>
    /// Sets up process-wide COM security the way System Restore needs it: the docs require that NetworkService,
    /// LocalService and System may call back into a process that uses SRSetRestorePoint. Must run before anything in
    /// the process uses COM (the Windows Update search does), because COM sets default security on first use.
    /// </summary>
    /// <returns>False when COM security was already set (then restore points may fail with an access error).</returns>
    public static bool InitializeComSecurity()
    {
        var hr = PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED);
        if (hr.Failed && hr != HRESULT.RPC_E_CHANGED_MODE)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        // CoInitializeSecurity wants an absolute descriptor with owner and group set, and keeps using it: the
        // memory is allocated once and never freed (a few hundred bytes for the life of the process).
        byte[] admins = Sid(WellKnownSidType.BuiltinAdministratorsSid);
        var acl = new RawAcl(GenericAcl.AclRevision, 5);
        foreach (var type in (WellKnownSidType[])[
            WellKnownSidType.BuiltinAdministratorsSid,
            WellKnownSidType.LocalServiceSid,
            WellKnownSidType.NetworkServiceSid,
            WellKnownSidType.SelfSid,
            WellKnownSidType.LocalSystemSid])
        {
            acl.InsertAce(acl.Count, new CommonAce(
                AceFlags.None,
                AceQualifier.AccessAllowed,
                (int)(PInvoke.COM_RIGHTS_EXECUTE | PInvoke.COM_RIGHTS_EXECUTE_LOCAL),
                new SecurityIdentifier(type, null),
                isCallback: false,
                opaque: null));
        }

        byte* pOwner = Copy(admins);
        byte* pAcl = (byte*)NativeMemory.AllocZeroed((nuint)acl.BinaryLength);
        byte[] aclBytes = new byte[acl.BinaryLength];
        acl.GetBinaryForm(aclBytes, 0);
        aclBytes.CopyTo(new Span<byte>(pAcl, aclBytes.Length));

        var sd = new PSECURITY_DESCRIPTOR(NativeMemory.AllocZeroed(64));
        if (!PInvoke.InitializeSecurityDescriptor(sd, PInvoke.SECURITY_DESCRIPTOR_REVISION)
            || !PInvoke.SetSecurityDescriptorOwner(sd, new PSID(pOwner), false)
            || !PInvoke.SetSecurityDescriptorGroup(sd, new PSID(pOwner), false)
            || !PInvoke.SetSecurityDescriptorDacl(sd, true, (ACL*)pAcl, false))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }

        hr = PInvoke.CoInitializeSecurity(
            sd,
            -1,
            null,
            null,
            RPC_C_AUTHN_LEVEL.RPC_C_AUTHN_LEVEL_PKT_PRIVACY,
            RPC_C_IMP_LEVEL.RPC_C_IMP_LEVEL_IDENTIFY,
            null,
            EOLE_AUTHENTICATION_CAPABILITIES.EOAC_DISABLE_AAA | EOLE_AUTHENTICATION_CAPABILITIES.EOAC_NO_CUSTOM_MARSHAL);
        if (hr == HRESULT.RPC_E_TOO_LATE)
        {
            return false;
        }

        Marshal.ThrowExceptionForHR(hr);
        return true;
    }

    /// <summary>Creates a restore point before driver installs (BEGIN_SYSTEM_CHANGE, DEVICE_DRIVER_INSTALL).</summary>
    public static (RestorePointResult Result, RestorePointHandle? Handle, string? Error) Begin(string description)
    {
        ArgumentException.ThrowIfNullOrEmpty(description);
        var info = new RESTOREPOINTINFOW
        {
            dwEventType = RESTOREPOINTINFO_EVENT_TYPE.BEGIN_SYSTEM_CHANGE,
            dwRestorePtType = RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL,
            llSequenceNumber = 0,
        };
        SetDescription(ref info, description);

        STATEMGRSTATUS status;
        bool ok;
        using (new FrequencyOverride())
        {
            ok = SRSetRestorePointW(&info, &status);
        }

        if (ok && status.nStatus == WIN32_ERROR.ERROR_SUCCESS)
        {
            return (RestorePointResult.Created, new RestorePointHandle(status.llSequenceNumber), null);
        }

        return status.nStatus == WIN32_ERROR.ERROR_SERVICE_DISABLED
            ? (RestorePointResult.Disabled, null, "System Restore is turned off")
            : (RestorePointResult.Failed, null, $"System Restore error {(uint)status.nStatus}");
    }

    /// <summary>
    /// Closes the restore point (END_SYSTEM_CHANGE). With <paramref name="nothingChanged"/> it is cancelled instead
    /// (CANCELLED_OPERATION), so a run that installed nothing leaves no restore point behind.
    /// </summary>
    public static bool End(RestorePointHandle handle, bool nothingChanged)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var info = new RESTOREPOINTINFOW
        {
            dwEventType = RESTOREPOINTINFO_EVENT_TYPE.END_SYSTEM_CHANGE,
            dwRestorePtType = nothingChanged ? RESTOREPOINTINFO_TYPE.CANCELLED_OPERATION : RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL,
            llSequenceNumber = handle.SequenceNumber,
        };
        STATEMGRSTATUS status;
        return SRSetRestorePointW(&info, &status) && status.nStatus == WIN32_ERROR.ERROR_SUCCESS;
    }

    private static void SetDescription(ref RESTOREPOINTINFOW info, string description)
    {
        var span = info.szDescription.AsSpan();
        int length = Math.Min(description.Length, span.Length - 1);
        description.AsSpan(0, length).CopyTo(span);
        span[length] = '\0';
    }

    private static byte[] Sid(WellKnownSidType type)
    {
        var sid = new SecurityIdentifier(type, null);
        byte[] bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static byte* Copy(byte[] bytes)
    {
        byte* p = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(p, bytes.Length));
        return p;
    }

    /// <summary>Sets the creation frequency to 0 and restores the previous value (or its absence) on dispose.</summary>
    private sealed class FrequencyOverride : IDisposable
    {
        private readonly object? _previous;

        public FrequencyOverride()
        {
            using var key = Registry.LocalMachine.CreateSubKey(SystemRestoreKey, writable: true);
            _previous = key.GetValue(FrequencyValue);
            key.SetValue(FrequencyValue, 0, RegistryValueKind.DWord);
        }

        public void Dispose()
        {
            using var key = Registry.LocalMachine.CreateSubKey(SystemRestoreKey, writable: true);
            if (_previous is int previous)
            {
                key.SetValue(FrequencyValue, previous, RegistryValueKind.DWord);
            }
            else
            {
                key.DeleteValue(FrequencyValue, throwOnMissingValue: false);
            }
        }
    }

    // WHY hand-written: the documentation names srclient.dll for SRSetRestorePointW. Structs are the generated ones
    // (packed to 1 byte, as in srrestoreptapi.h).
    [DllImport("srclient.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern BOOL SRSetRestorePointW(RESTOREPOINTINFOW* pRestorePtSpec, STATEMGRSTATUS* pSMgrStatus);
}
