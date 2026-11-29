using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.Com;
using Windows.Win32.System.Restore;

namespace DriverLift.Windows;

public enum RestorePointResult
{
    /// <summary>A new restore point was created for this run.</summary>
    Created,

    /// <summary>
    /// Windows kept an existing restore point instead of creating one. By default it creates at most one per 24 hours;
    /// a skipped call still succeeds and returns the existing point's sequence number.
    /// </summary>
    Reused,

    /// <summary>System Restore is turned off (STATEMGRSTATUS ERROR_SERVICE_DISABLED); <see cref="RestorePoint.EnableOnSystemDrive"/> can turn it on.</summary>
    Disabled,

    /// <summary>
    /// Turned off by the "Turn off System Restore" policy (ERROR_ACCESS_DISABLED_BY_POLICY). An administrator or the
    /// organization chose this, so DriverLift never turns it back on.
    /// </summary>
    DisabledByPolicy,

    Failed,
}

/// <summary>
/// The restore point a run relies on. <see cref="CreatedHere"/> is false for a point Windows reused: that point
/// belongs to someone else and is never ended or changed.
/// </summary>
public sealed record RestorePointHandle(long SequenceNumber, bool CreatedHere, DateTimeOffset? CreationTime = null);

/// <summary>One existing restore point, as WMI lists it.</summary>
public sealed record RestorePointInfo(long SequenceNumber, string Description, DateTimeOffset? CreationTime);

/// <summary>
/// System Restore points through <c>SRSetRestorePointW</c> (srclient.dll, as the docs say; loaded on first use).
/// WHY no workaround for the 24 hour limit: setting <c>SystemRestorePointCreationFrequency</c> around the call was
/// tried and has no effect (tested in a VM: System Restore reads the value when its service starts, points were only
/// created after a reboot). Instead a reused point is detected and reported, and the app never writes that value.
/// </summary>
public static unsafe class RestorePoint
{
    /// <summary>Local WMI query; generous, but a broken WMI service must not hang an update run.</summary>
    private static readonly TimeSpan _listTimeout = TimeSpan.FromSeconds(60);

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

    /// <summary>
    /// Creates a restore point before driver installs (BEGIN_SYSTEM_CHANGE, DEVICE_DRIVER_INSTALL), or reports the
    /// existing point Windows reused instead.
    /// </summary>
    public static (RestorePointResult Result, RestorePointHandle? Handle, string? Error) Begin(string description)
    {
        ArgumentException.ThrowIfNullOrEmpty(description);
        IReadOnlyList<RestorePointInfo> before;
        try
        {
            before = List();
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // WHY not call System Restore anyway: without the list a reused point would look like a new one, and
            // ending it would touch a point this run didn't make.
            return (RestorePointResult.Failed, null, $"could not read the list of restore points: {ex.Message}");
        }

        var info = new RESTOREPOINTINFOW
        {
            dwEventType = RESTOREPOINTINFO_EVENT_TYPE.BEGIN_SYSTEM_CHANGE,
            dwRestorePtType = RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL,
            llSequenceNumber = 0,
        };
        SetDescription(ref info, description);

        STATEMGRSTATUS status;
        bool ok = SRSetRestorePointW(&info, &status);
        if (ok && status.nStatus == WIN32_ERROR.ERROR_SUCCESS)
        {
            var reused = FindReused(status.llSequenceNumber, before);
            return reused is null
                ? (RestorePointResult.Created, new RestorePointHandle(status.llSequenceNumber, CreatedHere: true), null)
                : (RestorePointResult.Reused, new RestorePointHandle(reused.SequenceNumber, CreatedHere: false, reused.CreationTime), null);
        }

        // WHY 1260: not in the SRSetRestorePoint error list, but it is what the call returns when the
        // "Turn off System Restore" policy (Policies\Microsoft\Windows NT\SystemRestore DisableSR = 1) is set.
        return status.nStatus switch
        {
            WIN32_ERROR.ERROR_SERVICE_DISABLED => (RestorePointResult.Disabled, null, "System Restore is turned off"),
            WIN32_ERROR.ERROR_ACCESS_DISABLED_BY_POLICY => (RestorePointResult.DisabledByPolicy, null, "System Restore is turned off by a policy"),
            _ => (RestorePointResult.Failed, null, $"System Restore error {(uint)status.nStatus}"),
        };
    }

    /// <summary>
    /// The existing point a successful BEGIN call returned, or null when the returned number is new. WHY by number:
    /// a new point gets a sequence number above every existing one (seen in the VM: 1, 2, 4, 5, numbers are never
    /// handed out again), while a skipped call returns an existing point's number.
    /// </summary>
    internal static RestorePointInfo? FindReused(long returnedSequenceNumber, IReadOnlyList<RestorePointInfo> before)
    {
        if (before.Count == 0 || returnedSequenceNumber > before.Max(p => p.SequenceNumber))
        {
            return null;
        }

        return before.FirstOrDefault(p => p.SequenceNumber == returnedSequenceNumber)
            ?? new RestorePointInfo(returnedSequenceNumber, "", null);
    }

    /// <summary>
    /// Closes a restore point this run created (END_SYSTEM_CHANGE). WHY never cancelled (CANCELLED_OPERATION), even
    /// when nothing got installed: in a VM test a cancelled point stayed while the next point vanished, and an extra
    /// restore point is harmless.
    /// </summary>
    public static bool End(RestorePointHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (!handle.CreatedHere)
        {
            throw new ArgumentException("Only a restore point this run created can be ended.", nameof(handle));
        }

        var info = new RESTOREPOINTINFOW
        {
            dwEventType = RESTOREPOINTINFO_EVENT_TYPE.END_SYSTEM_CHANGE,
            dwRestorePtType = RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL,
            llSequenceNumber = handle.SequenceNumber,
        };
        STATEMGRSTATUS status;
        return SRSetRestorePointW(&info, &status) && status.nStatus == WIN32_ERROR.ERROR_SUCCESS;
    }

    /// <summary>
    /// Turns System Restore on for the system drive through WMI (<c>SystemRestore.Enable</c> in <c>root\default</c>,
    /// the documented way). Returns null on success, or why it failed. Documented: it returns once the service and
    /// filter driver are started, before protection is fully on, so the first restore point may still fail for a
    /// short while; it fails in safe mode. Only ever called after the user agreed.
    /// </summary>
    public static string? EnableOnSystemDrive()
    {
        // The drive must look like "C:\"; for the system drive the docs say all drives are then monitored.
        string drive = Path.GetPathRoot(Environment.SystemDirectory)
            ?? throw new InvalidOperationException("No system drive.");
        try
        {
            using var restore = new ManagementClass(
                new ManagementScope(@"\\.\root\default"),
                new ManagementPath("SystemRestore"),
                new ObjectGetOptions { Timeout = _listTimeout });
            using var input = restore.GetMethodParameters("Enable");
            input["Drive"] = drive;
            using var output = restore.InvokeMethod("Enable", input, new InvokeMethodOptions { Timeout = _listTimeout });
            uint code = Convert.ToUInt32(output["ReturnValue"], CultureInfo.InvariantCulture);
            return code == 0 ? null : $"turning System Restore on failed (error 0x{code:X8})";
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return $"turning System Restore on failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Existing restore points. WHY WMI: the <c>SystemRestore</c> class in <c>root\default</c> is the only documented
    /// way to list them (the hardware scan never uses WMI; this is a separate, small read).
    /// </summary>
    public static IReadOnlyList<RestorePointInfo> List()
    {
        var options = new System.Management.EnumerationOptions { Timeout = _listTimeout, ReturnImmediately = true, Rewindable = false };
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"\\.\root\default"),
            new ObjectQuery("SELECT SequenceNumber, Description, CreationTime FROM SystemRestore"),
            options);
        using var results = searcher.Get();
        var list = new List<RestorePointInfo>();
        foreach (var item in results)
        {
            using (item)
            {
                list.Add(new RestorePointInfo(
                    Convert.ToInt64(item["SequenceNumber"], CultureInfo.InvariantCulture),
                    item["Description"] as string ?? "",
                    ParseCimTime(item["CreationTime"] as string)));
            }
        }

        return list;
    }

    /// <summary>CIM DATETIME (e.g. <c>20261129172613.138037-000</c>), or null when missing or malformed.</summary>
    internal static DateTimeOffset? ParseCimTime(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(value));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return null;
        }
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

    // WHY hand-written: the documentation names srclient.dll for SRSetRestorePointW. Structs are the generated ones
    // (packed to 1 byte, as in srrestoreptapi.h).
    [DllImport("srclient.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern BOOL SRSetRestorePointW(RESTOREPOINTINFOW* pRestorePtSpec, STATEMGRSTATUS* pSMgrStatus);
}
