using System.Security.AccessControl;
using System.Security.Principal;

namespace DriverLift.Windows;

/// <summary>
/// Folders under <c>%ProgramData%\DriverLift</c> that only SYSTEM and Administrators can change. Everything that
/// gets installed (downloads, extracted packages, backups) lives there.
/// WHY: the install runs elevated. A file a standard user (or malware running as one) could replace between
/// verification and installation would turn DriverLift into a privilege escalation. <c>%ProgramData%</c> itself
/// lets users create folders, so a pre-created <c>DriverLift</c> folder owned by a user must be refused, not reused.
/// </summary>
public static class SecureDirectory
{
    private static readonly SecurityIdentifier _system = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier _administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>NT SERVICE\TrustedInstaller, owner of many system folders.</summary>
    private static readonly SecurityIdentifier _trustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary><c>%ProgramData%\DriverLift</c>.</summary>
    public static string Root =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify), "DriverLift");

    /// <summary>
    /// Creates <paramref name="relativePath"/> under <see cref="Root"/> (and the root itself) with an admin-only ACL
    /// when missing, then checks every level. Needs an elevated process.
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">A level exists but others could change it, or it is a link.</exception>
    public static DirectoryInfo Ensure(string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        if (Path.IsPathRooted(relativePath) || relativePath.Split('\\', '/').Any(p => p is "" or "." or ".."))
        {
            throw new ArgumentException($"Not a plain relative path: {relativePath}", nameof(relativePath));
        }

        var dir = EnsureLevel(new DirectoryInfo(Root));
        foreach (string part in relativePath.Split('\\', '/'))
        {
            dir = EnsureLevel(new DirectoryInfo(Path.Combine(dir.FullName, part)));
        }

        return dir;
    }

    /// <summary>
    /// A new, empty folder with a random name under <see cref="Ensure"/>(<paramref name="relativeParent"/>),
    /// e.g. one per run for downloads.
    /// </summary>
    public static DirectoryInfo CreateUnique(string relativeParent)
    {
        var parent = Ensure(relativeParent);
        var dir = new DirectoryInfo(Path.Combine(parent.FullName, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8]));
        if (dir.Exists)
        {
            throw new IOException($"Folder already exists: {dir.FullName}");
        }

        return EnsureLevel(dir);
    }

    /// <summary>The ACL every DriverLift folder gets: owner Administrators, full control for SYSTEM and Administrators, nothing inherited.</summary>
    internal static DirectorySecurity AdminOnly()
    {
        var security = new DirectorySecurity();
        security.SetOwner(_administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(_system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(_administrators, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    /// <summary>
    /// Null when only SYSTEM, Administrators or TrustedInstaller own the folder or are allowed anything on it;
    /// otherwise why not. WHY so strict (even read for others is refused): DriverLift creates these folders
    /// itself with exactly that ACL, so anything else means someone else made or changed them.
    /// </summary>
    internal static string? Untrusted(FileSystemSecurity security)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (security.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !IsTrustedSid(owner))
        {
            return $"owned by {security.GetOwner(typeof(SecurityIdentifier))?.Value ?? "nobody"}";
        }

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow && (rule.IdentityReference is not SecurityIdentifier sid || !IsTrustedSid(sid)))
            {
                return $"{rule.IdentityReference.Value} is allowed {rule.FileSystemRights}";
            }
        }

        return null;
    }

    internal static bool IsTrustedSid(SecurityIdentifier sid) =>
        sid == _system || sid == _administrators || sid == _trustedInstaller;

    private static DirectoryInfo EnsureLevel(DirectoryInfo dir)
    {
        // Create with the ACL in one step, so the folder never exists with an inherited (user-writable) ACL.
        // An existing folder is left as it is and checked below.
        if (!dir.Exists)
        {
            dir.Create(AdminOnly());
        }

        dir.Refresh();
        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // WHY: a junction or symlink would send our writes (and installs) somewhere else.
            throw new UnauthorizedAccessException($"Refusing {dir.FullName}: it is a link, not a folder.");
        }

        if (Untrusted(dir.GetAccessControl()) is { } reason)
        {
            throw new UnauthorizedAccessException(
                $"Refusing {dir.FullName}: {reason}. DriverLift only uses folders that just SYSTEM and Administrators can change. Delete the folder and run again.");
        }

        return dir;
    }
}
