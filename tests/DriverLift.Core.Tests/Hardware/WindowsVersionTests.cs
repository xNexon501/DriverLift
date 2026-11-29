using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Hardware;

public class WindowsVersionTests
{
    [Theory]
    [InlineData(19045, "Windows 10")]
    [InlineData(21999, "Windows 10")]
    [InlineData(22000, "Windows 11")]
    [InlineData(26100, "Windows 11")]
    public void NameFromBuild(int build, string expected)
    {
        Assert.Equal(expected, WindowsVersion.NameFromBuild(build));
    }
}
