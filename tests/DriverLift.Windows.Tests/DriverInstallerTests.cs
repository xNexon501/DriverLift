using DriverLift.Core.Drivers;

namespace DriverLift.Windows.Tests;

public class DriverInstallerTests
{
    [Fact]
    public void Pack_PutsTheMajorPartInTheHighWord() =>
        // 1.46.2024.221 as Windows stores it in SP_DRVINFO_DATA.DriverVersion.
        Assert.Equal(0x0001_002E_07E8_00DDUL, DriverInstaller.Pack(new DriverVersion(1, 46, 2024, 221)));
}
