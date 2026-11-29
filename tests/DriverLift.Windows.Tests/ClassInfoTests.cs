namespace DriverLift.Windows.Tests;

public class ClassInfoTests
{
    [Fact]
    public void LegacyDriverClass_IsNoDisplayClass()
    {
        // LegacyDriver ships with Windows and has NoDisplayClass=1, so Device Manager never shows it.
        var info = DeviceScanner.GetClassInfo(new Guid("8ecc055d-047f-11d1-a537-0000f8753ed1"), []);

        Assert.True(info.NoDisplayClass);
    }

    [Fact]
    public void DisplayClass_IsShownAndHasName()
    {
        var info = DeviceScanner.GetClassInfo(new Guid("4d36e968-e325-11ce-bfc1-08002be10318"), []);

        Assert.False(info.NoDisplayClass);
        Assert.False(string.IsNullOrWhiteSpace(info.Description));
    }
}
