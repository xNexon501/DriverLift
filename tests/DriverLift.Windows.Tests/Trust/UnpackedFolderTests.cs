using DriverLift.Windows.Trust;

namespace DriverLift.Windows.Tests.Trust;

public sealed class UnpackedFolderTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("dl-unpacked-");

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void List_RelativeNames_InTheExtractorsForm()
    {
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "Drivers", "x64"));
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "empty"));
        File.WriteAllText(Path.Combine(_dir.FullName, "Drivers", "x64", "b.sys"), "b");
        File.WriteAllText(Path.Combine(_dir.FullName, "Drivers", "a.inf"), "a");
        File.WriteAllText(Path.Combine(_dir.FullName, "readme.txt"), "r");

        // Same form as SelfExtractingArchive.ExtractAll: relative, backslashes, sorted, files only.
        Assert.Equal(["Drivers\\a.inf", "Drivers\\x64\\b.sys", "readme.txt"], UnpackedFolder.List(_dir.FullName + "\\", "pkg.exe"));
        Assert.Equal(["Drivers\\a.inf", "Drivers\\x64\\b.sys", "readme.txt"], UnpackedFolder.List(_dir.FullName, "pkg.exe"));
    }

    [Fact]
    public void List_HiddenAndSystemFiles_AreListedToo()
    {
        string hidden = Path.Combine(_dir.FullName, "hidden.inf");
        File.WriteAllText(hidden, "h");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

        Assert.Equal(["hidden.inf"], UnpackedFolder.List(_dir.FullName, "pkg.exe"));
        File.SetAttributes(hidden, FileAttributes.Normal);
    }

    [Fact]
    public void List_Empty_IsEmpty()
    {
        Assert.Empty(UnpackedFolder.List(_dir.FullName, "pkg.exe"));
    }
}
