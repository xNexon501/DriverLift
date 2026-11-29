namespace DriverLift.Windows.Tests;

public class DriverBackupTests
{
    [Fact]
    public void DriverStoreInf_ResolvesEveryInstalledOemInf()
    {
        // Read-only: every device with a third-party driver must map to a DriverStore folder holding its INF.
        var infs = DeviceScanner.Scan()
            .Select(d => d.Driver?.InfPath)
            .OfType<string>()
            .Where(i => i.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.SkipWhen(infs.Count == 0, "No third-party drivers on this machine.");

        foreach (string inf in infs)
        {
            string store = DriverBackup.DriverStoreInf(inf);

            Assert.True(File.Exists(store), $"{inf} -> {store}");
            Assert.Contains("\\DriverStore\\FileRepository\\", store, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void DriverStoreInf_UnknownInf_Throws() =>
        Assert.Throws<System.ComponentModel.Win32Exception>(() => DriverBackup.DriverStoreInf("oem99999.inf"));

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("..\\..\\Users\\Public\\x")]
    [InlineData("a\\b")]
    [InlineData("a/b")]
    [InlineData("C:\\Temp")]
    [InlineData(" entry")]
    public void OpenEntry_NotAPlainFolderName_IsRefused(string name) =>
        Assert.Throws<UnauthorizedAccessException>(() => DriverBackup.OpenEntry(name));
}
