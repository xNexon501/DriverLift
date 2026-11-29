using System.Diagnostics;
using DriverLift.Windows.Trust;

namespace DriverLift.Windows.Tests.Trust;

/// <summary>
/// WinVerifyTrust and SetupIterateCabinet against real files that exist on every Windows machine (the .NET runtime's
/// own signed DLLs, packages in the DriverStore) and a CAB built with makecab. Read-only apart from temp folders.
/// </summary>
public sealed class TrustSmokeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("driverlift-test-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void VerifyFile_SignedRuntimeDll_IsTrusted()
    {
        var check = SignatureVerifier.VerifyFile(typeof(object).Assembly.Location);

        Assert.True(check.IsTrusted, check.Describe());
        Assert.Contains("Microsoft Corporation", check.Chain[0].Subject, StringComparison.Ordinal);
        Assert.Equal(check.Chain[^1].Subject, check.Chain[^1].Issuer);
    }

    [Fact]
    public void VerifyFile_UnsignedFile_IsNotTrusted()
    {
        string path = Path.Combine(_dir, "plain.txt");
        File.WriteAllText(path, "not signed");

        var check = SignatureVerifier.VerifyFile(path);

        Assert.False(check.IsTrusted);
        Assert.Empty(check.Chain);
    }

    [Fact]
    public void VerifyCatalogMember_DriverStoreInf_IsTrusted_AndATamperedCopyIsNot()
    {
        // Any package in the DriverStore: its INF is a member of its own catalog, signed by Microsoft (WHQL or inbox).
        string repository = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "DriverStore", "FileRepository");
        var package = Directory.EnumerateDirectories(repository)
            .Select(d => (Inf: Directory.EnumerateFiles(d, "*.inf").FirstOrDefault(), Cat: Directory.EnumerateFiles(d, "*.cat").FirstOrDefault()))
            .First(p => p.Inf is not null && p.Cat is not null);

        var check = SignatureVerifier.VerifyCatalogMember(package.Cat!, package.Inf!);
        Assert.True(check.IsTrusted, $"{package.Inf}: {check.Describe()}");

        string tampered = Path.Combine(_dir, Path.GetFileName(package.Inf!));
        File.WriteAllBytes(tampered, [.. File.ReadAllBytes(package.Inf!), (byte)'\n']);
        Assert.False(SignatureVerifier.VerifyCatalogMember(package.Cat!, tampered).IsTrusted);
    }

    [Fact]
    public void Extract_CabBuiltWithMakecab_ExtractsEveryFile()
    {
        string source = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        File.WriteAllText(Path.Combine(source, "a.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\n");
        File.WriteAllBytes(Path.Combine(source, "b.sys"), [.. Enumerable.Range(0, 50_000).Select(i => (byte)i)]);
        string cab = MakeCab((Path.Combine(source, "a.inf"), "a.inf"), (Path.Combine(source, "b.sys"), "b.sys"));

        string target = Directory.CreateDirectory(Path.Combine(_dir, "out")).FullName;
        var files = CabinetExtractor.Extract(cab, target);

        Assert.Equal(["a.inf", "b.sys"], files);
        Assert.Equal(File.ReadAllBytes(Path.Combine(source, "b.sys")), File.ReadAllBytes(Path.Combine(target, "b.sys")));
    }

    [Fact]
    public void Extract_FileAndFolderWithTheSameName_IsRefusedWithoutCrashing()
    {
        string source = Directory.CreateDirectory(Path.Combine(_dir, "src")).FullName;
        string file = Path.Combine(source, "x.txt");
        File.WriteAllText(file, "x");

        // "a" as a file and as a folder can't both exist. Whichever side notices (SetupAPI or the callback), the
        // result must be a refused package, not a crashed process.
        string cab = MakeCab((file, "a"), (file, "a\\b.inf"));
        string target = Directory.CreateDirectory(Path.Combine(_dir, "out")).FullName;

        Assert.Throws<PackageVerificationException>(() => CabinetExtractor.Extract(cab, target));
    }

    private string MakeCab(params (string Source, string NameInCab)[] files)
    {
        string cab = Path.Combine(_dir, "pkg.cab");
        string ddf = Path.Combine(_dir, "pkg.ddf");
        File.WriteAllLines(ddf,
        [
            ".OPTION EXPLICIT",
            $".Set CabinetNameTemplate={Path.GetFileName(cab)}",
            $".Set DiskDirectoryTemplate={_dir}",
            ".Set Cabinet=on",
            ".Set Compress=on",
            .. files.Select(f => $"\"{f.Source}\" \"{f.NameInCab}\""),
        ]);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "makecab.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            WorkingDirectory = _dir,
        };
        start.ArgumentList.Add("/F");
        start.ArgumentList.Add(ddf);
        using var makecab = Process.Start(start)!;
        makecab.StandardOutput.ReadToEnd();
        makecab.WaitForExit();
        Assert.Equal(0, makecab.ExitCode);
        return cab;
    }

    [Fact]
    public void Extract_IntoANonEmptyFolder_IsRefused()
    {
        File.WriteAllText(Path.Combine(_dir, "already-here.txt"), "x");

        Assert.Throws<PackageVerificationException>(() => CabinetExtractor.Extract(Path.Combine(_dir, "missing.cab"), _dir));
    }

    [Theory]
    [InlineData("driver.sys", true)]
    [InlineData("sub\\driver.sys", true)]
    [InlineData("..\\driver.sys", false)]
    [InlineData("sub\\..\\..\\driver.sys", false)]
    [InlineData("C:\\Windows\\driver.sys", false)]
    [InlineData("\\driver.sys", false)]
    [InlineData("driver.sys:stream", false)]
    [InlineData("sub\\\\driver.sys", false)]
    [InlineData("driver.sys.", false)]
    [InlineData("...", false)]
    [InlineData("", false)]
    public void TargetPath_OnlyNamesInsideTheFolder(string name, bool allowed)
    {
        string root = Path.TrimEndingDirectorySeparator(_dir) + "\\";

        string? target = CabinetExtractor.TargetPath(root, name, out string? reason);

        Assert.Equal(allowed, target is not null);
        Assert.Equal(allowed, reason is null);
        if (target is not null)
        {
            Assert.StartsWith(root, target, StringComparison.OrdinalIgnoreCase);
        }
    }
}
