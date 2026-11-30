using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace DriverLift.Windows;

/// <summary>
/// The folder AMD's installer unpacks itself into before it runs its setup with our (elevated) rights:
/// <c>%SystemDrive%\AMD\AMD-Software-Installer</c>. It can't be redirected (the installer ignores TEMP, seen with
/// Adrenalin 26.11.2). WHY this class: <c>C:\</c> gives Authenticated Users "Modify" on every new subfolder, so the
/// <c>C:\AMD</c> folder AMD's installer creates is writable by every user, and a standard user (or malware running as
/// one) could plant files or a link where the elevated setup is about to run from. AMD protects the subfolder it
/// creates, but not one that is already there.
/// </summary>
public sealed class AmdInstallerFolder : IDisposable
{
    public const string ExtractFolderName = "AMD-Software-Installer";

    private static readonly SecurityIdentifier _users = new(WellKnownSidType.BuiltinUsersSid, null);

    private readonly SafeFileHandle _pin;

    private AmdInstallerFolder(SafeFileHandle pin) => _pin = pin;

    /// <summary><c>%SystemDrive%\AMD</c>.</summary>
    public static string Root => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "AMD");

    /// <summary>
    /// Makes <see cref="Root"/> admin-only (Users may read and run, nobody else may change it) and deletes an old
    /// <see cref="ExtractFolderName"/> (leftovers of an earlier install), so the installer unpacks into a fresh folder
    /// under a parent only administrators can change. Keep the returned object until the installer has finished: it
    /// holds the folder open so that nobody can rename or delete it meanwhile. Needs an elevated process.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The folder is a link, belongs to someone else, or another program has it open for changes.</exception>
    /// <exception cref="IOException">The old extract folder could not be deleted (files in use).</exception>
    public static AmdInstallerFolder Secure()
    {
        string root = Root;
        if (!Directory.Exists(root))
        {
            // Someone may create it in between; Create then leaves it as it was, and the checks below decide.
            new DirectoryInfo(root).Create(Acl());
        }

        var pin = Pin(root);
        try
        {
            // WHY after pinning: from here on the folder at this path can't be swapped (renaming needs delete access,
            // which the pin doesn't share), so the path-based checks below look at the folder that will be used.
            var dir = new DirectoryInfo(root);
            if (dir.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !SecureDirectory.IsTrustedSid(owner))
            {
                // WHY refuse another owner: the owner can always change the folder's permissions back, whatever we set.
                throw new UnauthorizedAccessException($"{root} does not belong to the administrators. Delete it as an administrator and run the update again.");
            }

            dir.SetAccessControl(Acl());
            if (Untrusted(dir.GetAccessControl()) is { } reason)
            {
                throw new UnauthorizedAccessException($"{root} could not be made admin-only ({reason}).");
            }

            DeleteOldExtract(Path.Combine(root, ExtractFolderName));
            return new AmdInstallerFolder(pin);
        }
        catch
        {
            pin.Dispose();
            throw;
        }
    }

    public void Dispose() => _pin.Dispose();

    /// <summary>
    /// Opens the folder itself (a link is opened as the link, not followed) and shares it for reading only. WHY:
    /// "delete access allows both delete and rename operations" (CreateFileW docs), so while this handle is open
    /// nobody can rename or delete the folder; and the open fails with a sharing violation when another program
    /// already holds it open with write or delete access, which a handle taken before our ACL change would keep.
    /// WHY FILE_LIST_DIRECTORY: a handle that asks only for attributes or the security descriptor takes no part in
    /// share checks ("access requests to attributes ... are not affected by this flag", CreateFileW docs), so its
    /// share mode restricts nobody. Seen in a VM: with READ_ATTRIBUTES | READ_CONTROL alone the folder could still be
    /// renamed while "pinned". Listing access is a data access and makes the share mode count.
    /// </summary>
    private static unsafe SafeFileHandle Pin(string root)
    {
        var handle = PInvoke.CreateFile(
            root,
            (uint)(FILE_ACCESS_RIGHTS.FILE_LIST_DIRECTORY | FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES | FILE_ACCESS_RIGHTS.READ_CONTROL),
            FILE_SHARE_MODE.FILE_SHARE_READ,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT,
            null);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error == (int)WIN32_ERROR.ERROR_SHARING_VIOLATION
                ? new UnauthorizedAccessException($"Another program has {root} open for changes. Close it (or restart Windows) and run the update again.")
                : new UnauthorizedAccessException($"{root} could not be opened: {new Win32Exception(error).Message}");
        }

        if (!PInvoke.GetFileInformationByHandle(handle, out var info))
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new UnauthorizedAccessException($"{root} could not be read: {new Win32Exception(error).Message}");
        }

        var attributes = (FileAttributes)info.dwFileAttributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || !attributes.HasFlag(FileAttributes.Directory))
        {
            handle.Dispose();
            throw new UnauthorizedAccessException($"{root} is a link or a file, not a folder. Delete it as an administrator and run the update again.");
        }

        return handle;
    }

    /// <summary>Removes whatever is at <paramref name="path"/>: a folder with its files, a link (as a link), or a file.</summary>
    private static void DeleteOldExtract(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists && !Directory.Exists(path))
        {
            return;
        }

        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // A link is removed as a link, never what it points to (attributes are left alone: setting them could
            // reach the target).
            if (info.Attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(path);
            }
            else
            {
                File.Delete(path);
            }

            return;
        }

        if (!info.Attributes.HasFlag(FileAttributes.Directory))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return;
        }

        // WHY clear read-only first: Windows refuses to delete a read-only file, and one planted file would otherwise
        // block every AMD update. Links inside are not followed.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string file in Directory.EnumerateFiles(path, "*", options))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }

    /// <summary>Null when only SYSTEM, Administrators, TrustedInstaller own or may change the folder and Users may at most read it.</summary>
    private static string? Untrusted(DirectorySecurity security)
    {
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !SecureDirectory.IsTrustedSid(owner))
        {
            return "owned by someone else";
        }

        const FileSystemRights read = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || rule.IdentityReference is SecurityIdentifier sid && SecureDirectory.IsTrustedSid(sid))
            {
                continue;
            }

            if (rule.IdentityReference is not SecurityIdentifier users || users != _users || (rule.FileSystemRights & ~read) != 0)
            {
                return $"{rule.IdentityReference.Value} is allowed {rule.FileSystemRights}";
            }
        }

        return null;
    }

    /// <summary>Owner Administrators; SYSTEM and Administrators full control, Users read and execute; nothing inherited.</summary>
    private static DirectorySecurity Acl()
    {
        var security = SecureDirectory.AdminOnly();
        security.AddAccessRule(new FileSystemAccessRule(
            _users,
            FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        return security;
    }
}
