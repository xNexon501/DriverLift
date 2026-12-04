using System.Security.Principal;

namespace Dydus.Engine;

public static class Elevation
{
    /// <summary>True when the process runs with an administrator token (elevated).</summary>
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}
