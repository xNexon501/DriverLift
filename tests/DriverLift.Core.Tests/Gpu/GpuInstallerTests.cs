using DriverLift.Core.Drivers;
using DriverLift.Core.Gpu;

namespace DriverLift.Core.Tests.Gpu;

public class GpuInstallerTests
{
    // The layout from the AMD Command Line Installation User Guide.
    private const string AmdLogAllInstalled = """
        [ResponseResult]
        ResultCode = 0

        [Details]
        Package Name = AMD Display Driver
        Package PID = 1
        Version = 32.0.21045.29003
        ErrorCode = 0
        Package Name = AMD Software
        Package PID = 2
        Version = 26.11.2
        ErrorCode = 0
        """;

    private static readonly DriverVersion _old = new(32, 0, 21045, 29003);
    private static readonly DriverVersion _new = new(32, 0, 21046, 1000);

    [Fact]
    public void Nvidia_arguments_are_silent_without_restart()
    {
        Assert.Equal(["-s", "-n"], GpuInstaller.Arguments(GpuVendor.Nvidia, @"C:\x\log"));
    }

    [Fact]
    public void Amd_arguments_install_with_a_result_file_and_never_restart()
    {
        var args = GpuInstaller.Arguments(GpuVendor.Amd, @"C:\work\run 1\amd-install.log");

        // The path stays one element even with a space: it goes to ArgumentList, not into a joined string.
        Assert.Equal(["-INSTALL", "-LOG", @"C:\work\run 1\amd-install.log"], args);
        Assert.DoesNotContain(args, a => a.Contains("boot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Intel_has_no_silent_install_yet()
    {
        Assert.Throws<ArgumentException>(() => GpuInstaller.Arguments(GpuVendor.Intel, "x"));
    }

    [Theory]
    [InlineData("26.11.2.0", "26.11.2", true)]
    [InlineData("26.11.2", "26.11.2", true)]
    [InlineData(" 26.11.2.0 ", "26.11.2", true)]
    [InlineData("26.11.1.0", "26.11.2", false)]
    [InlineData("26.11.2.1", "26.11.2", false)]
    [InlineData(null, "26.11.2", false)]
    [InlineData("", "26.11.2", false)]
    [InlineData("26.11.2.0", "not a version", false)]
    public void Amd_installer_file_version_must_be_the_offered_release(string? fileVersion, string offered, bool expected)
    {
        Assert.Equal(expected, GpuInstaller.InstallerVersionMatches(GpuVendor.Amd, fileVersion, offered));
    }

    [Fact]
    public void Nvidia_installer_file_version_is_not_checked()
    {
        Assert.Null(GpuInstaller.InstallerVersionMatches(GpuVendor.Nvidia, "1.0.0.0", "621.40"));
    }

    [Theory]
    [InlineData(0, GpuInstallStatus.Installed)]
    [InlineData(1, GpuInstallStatus.RebootRequired)]
    [InlineData(2, GpuInstallStatus.Failed)]
    [InlineData(-1, GpuInstallStatus.Failed)]
    public void Nvidia_result_comes_from_the_exit_code(int exitCode, GpuInstallStatus expected)
    {
        Assert.Equal(expected, GpuInstaller.Interpret(GpuVendor.Nvidia, exitCode, amdLog: null).Status);
    }

    [Fact]
    public void Amd_result_code_0_is_installed()
    {
        var report = GpuInstaller.Interpret(GpuVendor.Amd, 0, AmdLogAllInstalled);

        Assert.Equal(new GpuInstallerReport(GpuInstallStatus.Installed, null), report);
    }

    [Fact]
    public void Amd_package_error_code_3_means_a_restart_is_needed()
    {
        string log = AmdLogAllInstalled.Replace("Version = 26.11.2\nErrorCode = 0", "Version = 26.11.2\nErrorCode = 3", StringComparison.Ordinal);

        Assert.Equal(GpuInstallStatus.RebootRequired, GpuInstaller.Interpret(GpuVendor.Amd, 0, log).Status);
    }

    [Fact]
    public void Amd_result_code_1_names_the_failed_packages()
    {
        const string log = """
            [ResponseResult]
            ResultCode = 1
            [Details]
            Package Name = AMD Display Driver
            ErrorCode = 0
            Package Name = AMD Audio Bus
            ErrorCode = 1
            """;

        var report = GpuInstaller.Interpret(GpuVendor.Amd, 0, log);

        Assert.Equal(GpuInstallStatus.Failed, report.Status);
        Assert.Contains("AMD Audio Bus", report.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Display", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Amd_result_code_2_fails_and_mentions_the_restart()
    {
        var report = GpuInstaller.Interpret(GpuVendor.Amd, 0, "[ResponseResult]\r\nResultCode = 2\r\n");

        Assert.Equal(GpuInstallStatus.Failed, report.Status);
        Assert.Contains("restart", report.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[Details]\nPackage Name = x\nErrorCode = 0\n")]
    [InlineData("[ResponseResult]\nResultCode = pass\n")]
    [InlineData("ResultCode = 0\n")]
    public void Amd_without_a_readable_result_is_a_failure(string? log)
    {
        var report = GpuInstaller.Interpret(GpuVendor.Amd, 0, log);

        Assert.Equal(GpuInstallStatus.Failed, report.Status);
        Assert.Contains("no readable result", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Amd_log_parser_reads_packages_and_ignores_a_bom_and_crlf()
    {
        Assert.True(AmdInstallLog.TryParse("\uFEFF" + AmdLogAllInstalled.ReplaceLineEndings("\r\n"), out var log));

        Assert.Equal(0, log.ResultCode);
        Assert.Equal(
            [new AmdInstalledPackage("AMD Display Driver", "32.0.21045.29003", 0), new AmdInstalledPackage("AMD Software", "26.11.2", 0)],
            log.Packages);
    }

    [Fact]
    public void Amd_log_parser_refuses_a_huge_file()
    {
        string huge = AmdLogAllInstalled + new string(' ', (int)GpuInstaller.MaxAmdLogBytes);

        Assert.False(AmdInstallLog.TryParse(huge, out _));
    }

    [Fact]
    public void Decide_keeps_a_clean_install_when_the_driver_changed()
    {
        var report = new GpuInstallerReport(GpuInstallStatus.Installed, null);

        Assert.Equal(report, GpuInstaller.Decide(report, _old, _new));
    }

    [Fact]
    public void Decide_counts_the_driver_as_installed_when_only_another_part_failed()
    {
        var decided = GpuInstaller.Decide(new GpuInstallerReport(GpuInstallStatus.Failed, "the AMD installer reported failed packages: AMD Audio Bus"), _old, _new);

        Assert.Equal(GpuInstallStatus.Installed, decided.Status);
        Assert.Contains("AMD Audio Bus", decided.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_refuses_a_success_while_the_device_runs_the_old_driver()
    {
        var decided = GpuInstaller.Decide(new GpuInstallerReport(GpuInstallStatus.Installed, null), _old, _old);

        Assert.Equal(GpuInstallStatus.Failed, decided.Status);
        Assert.Contains(_old.ToString(), decided.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_trusts_a_pending_restart_while_the_old_driver_still_runs()
    {
        var report = new GpuInstallerReport(GpuInstallStatus.RebootRequired, null);

        Assert.Equal(report, GpuInstaller.Decide(report, _old, _old));
    }

    [Fact]
    public void Decide_does_not_take_an_older_driver_for_an_install()
    {
        var decided = GpuInstaller.Decide(new GpuInstallerReport(GpuInstallStatus.Installed, null), _new, _old);

        Assert.Equal(GpuInstallStatus.Failed, decided.Status);
    }

    [Fact]
    public void Decide_counts_a_first_driver_on_a_device_without_one()
    {
        var report = new GpuInstallerReport(GpuInstallStatus.Installed, null);

        Assert.Equal(report, GpuInstaller.Decide(report, before: null, _new));
    }

    [Fact]
    public void Decide_keeps_a_failure_when_nothing_changed()
    {
        var report = new GpuInstallerReport(GpuInstallStatus.Failed, "the NVIDIA installer ended with code 5");

        Assert.Equal(report, GpuInstaller.Decide(report, _old, after: null));
    }
}
