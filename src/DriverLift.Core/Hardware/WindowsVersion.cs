namespace DriverLift.Core.Hardware;

public static class WindowsVersion
{
    /// <summary>First Windows 11 build (21H2).</summary>
    public const int FirstWindows11Build = 22000;

    /// <summary>
    /// WHY the build number: the registry <c>ProductName</c> still says "Windows 10" on Windows 11,
    /// and the major version is 10 on both.
    /// </summary>
    public static string NameFromBuild(int build) =>
        build >= FirstWindows11Build ? "Windows 11" : "Windows 10";
}
