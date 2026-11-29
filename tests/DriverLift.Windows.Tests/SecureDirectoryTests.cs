using System.Security.AccessControl;
using System.Security.Principal;

namespace DriverLift.Windows.Tests;

public class SecureDirectoryTests
{
    private static readonly SecurityIdentifier _users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier _administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    [Fact]
    public void AdminOnly_IsTrusted() => Assert.Null(SecureDirectory.Untrusted(SecureDirectory.AdminOnly()));

    [Fact]
    public void OwnedByAUser_IsNotTrusted()
    {
        var security = SecureDirectory.AdminOnly();
        security.SetOwner(_users);

        Assert.NotNull(SecureDirectory.Untrusted(security));
    }

    [Theory]
    [InlineData(FileSystemRights.ReadAndExecute)]
    [InlineData(FileSystemRights.CreateDirectories)]
    [InlineData(FileSystemRights.Modify)]
    public void AnyAllowRuleForOthers_IsNotTrusted(FileSystemRights rights)
    {
        var security = SecureDirectory.AdminOnly();
        security.AddAccessRule(new FileSystemAccessRule(_users, rights, AccessControlType.Allow));

        Assert.NotNull(SecureDirectory.Untrusted(security));
    }

    [Fact]
    public void DenyRuleForOthers_IsFine()
    {
        var security = SecureDirectory.AdminOnly();
        security.AddAccessRule(new FileSystemAccessRule(_users, FileSystemRights.FullControl, AccessControlType.Deny));

        Assert.Null(SecureDirectory.Untrusted(security));
    }

    [Fact]
    public void AdminOnly_IsProtectedAndOwnedByAdministrators()
    {
        var security = SecureDirectory.AdminOnly();

        Assert.True(security.AreAccessRulesProtected);
        Assert.Equal(_administrators, security.GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public void UserFolderUnderTemp_IsNotTrusted()
    {
        // A folder a standard user creates gets the user's own ACL: exactly what must be refused.
        var dir = Directory.CreateTempSubdirectory("driverlift-test-");
        try
        {
            Assert.NotNull(SecureDirectory.Untrusted(dir.GetAccessControl()));
        }
        finally
        {
            dir.Delete();
        }
    }

    [Theory]
    [InlineData("..")]
    [InlineData("work\\..\\..")]
    [InlineData("C:\\Windows")]
    [InlineData("work\\\\x")]
    public void Ensure_RejectsPathsThatLeaveTheRoot(string relativePath) =>
        Assert.Throws<ArgumentException>(() => SecureDirectory.Ensure(relativePath));
}
