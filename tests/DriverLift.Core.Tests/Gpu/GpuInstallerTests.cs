using DriverLift.Core.Drivers;
using DriverLift.Core.Gpu;

namespace DriverLift.Core.Tests.Gpu;

public class GpuInstallerTests
{
    private static readonly DriverVersion _old = new(32, 0, 21045, 29003);
    private static readonly DriverVersion _new = new(32, 0, 21046, 1000);

    private static readonly GpuInstallerReport _ok = new(GpuInstallStatus.Installed, null);

    [Fact]
    public void Nvidia_arguments_install_only_the_display_and_hdmi_audio_drivers_silently_without_restart()
    {
        Assert.Equal(["-s", "-n", "Display.Driver", "HDAudio.Driver"], GpuInstaller.Arguments(GpuVendor.Nvidia));
    }

    [Fact]
    public void Amd_arguments_install_silently_and_never_restart()
    {
        var args = GpuInstaller.Arguments(GpuVendor.Amd);

        Assert.Equal(["-INSTALL"], args);
        Assert.DoesNotContain(args, a => a.Contains("boot", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Intel_has_no_silent_install_yet()
    {
        Assert.Throws<ArgumentException>(() => GpuInstaller.Arguments(GpuVendor.Intel));
        Assert.Throws<ArgumentException>(() => GpuInstaller.Interpret(GpuVendor.Intel, 0));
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
        // 621.40's self-extractor reports its own version, 1.0.16.
        Assert.Null(GpuInstaller.InstallerVersionMatches(GpuVendor.Nvidia, "1.0.16", "621.40"));
    }

    [Theory]
    [InlineData(0, GpuInstallStatus.Installed)]
    [InlineData(1, GpuInstallStatus.RebootRequired)]
    [InlineData(2, GpuInstallStatus.Failed)]
    [InlineData(-436207360, GpuInstallStatus.Failed)]
    public void Nvidia_result_comes_from_the_exit_code(int exitCode, GpuInstallStatus expected)
    {
        Assert.Equal(expected, GpuInstaller.Interpret(GpuVendor.Nvidia, exitCode).Status);
    }

    [Fact]
    public void Nvidia_large_codes_are_shown_in_hex()
    {
        // The code the 621.40 installer returned in a VM without an NVIDIA GPU.
        Assert.Equal("the NVIDIA installer ended with code 0xE6000100", GpuInstaller.Interpret(GpuVendor.Nvidia, -436207360).Message);
    }

    [Fact]
    public void Amd_exit_code_0_is_installed()
    {
        Assert.Equal(_ok, GpuInstaller.Interpret(GpuVendor.Amd, 0));
    }

    [Fact]
    public void Amd_error_links_amds_help_page()
    {
        // 173 = no AMD graphics hardware, as returned in the VM.
        var report = GpuInstaller.Interpret(GpuVendor.Amd, 173);

        Assert.Equal(GpuInstallStatus.Failed, report.Status);
        Assert.Equal("the AMD installer stopped with error 173 (https://www.amd.com/en/resources/support-articles/faqs/gpu-kb173.html)", report.Message);
    }

    [Fact]
    public void Amd_unknown_error_has_no_link()
    {
        Assert.Equal("the AMD installer stopped with error 4242", GpuInstaller.Interpret(GpuVendor.Amd, 4242).Message);
    }

    [Theory]
    [InlineData(205)]
    [InlineData(207)]
    public void Amd_completed_with_a_warning_counts_as_installed_with_the_warning(int code)
    {
        var report = GpuInstaller.Interpret(GpuVendor.Amd, code);

        Assert.Equal(GpuInstallStatus.Installed, report.Status);
        Assert.Contains($"warning {code}", report.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_keeps_a_clean_install_when_the_driver_changed()
    {
        Assert.Equal(_ok, GpuInstaller.Decide(_ok, _old, _new, restartPending: false));
    }

    [Fact]
    public void Decide_counts_the_driver_as_installed_when_only_another_part_failed()
    {
        var decided = GpuInstaller.Decide(new GpuInstallerReport(GpuInstallStatus.Failed, "the AMD installer stopped with error 1603"), _old, _new, restartPending: false);

        Assert.Equal(GpuInstallStatus.Installed, decided.Status);
        Assert.Equal("the driver is installed, but the AMD installer stopped with error 1603", decided.Message);
    }

    [Fact]
    public void Decide_asks_for_a_restart_when_windows_flags_the_device()
    {
        Assert.Equal(GpuInstallStatus.RebootRequired, GpuInstaller.Decide(_ok, _old, _new, restartPending: true).Status);
    }

    [Fact]
    public void Decide_refuses_a_success_while_the_device_runs_the_old_driver()
    {
        var decided = GpuInstaller.Decide(_ok, _old, _old, restartPending: false);

        Assert.Equal(GpuInstallStatus.Failed, decided.Status);
        Assert.Contains(_old.ToString(), decided.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_keeps_the_vendor_warning_when_windows_reverted_the_driver()
    {
        var decided = GpuInstaller.Decide(GpuInstaller.Interpret(GpuVendor.Amd, 205), _old, _old, restartPending: false);

        Assert.Equal(GpuInstallStatus.Failed, decided.Status);
        Assert.Contains("warning 205", decided.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decide_trusts_a_pending_restart_while_the_old_driver_still_runs()
    {
        Assert.Equal(GpuInstallStatus.RebootRequired, GpuInstaller.Decide(new GpuInstallerReport(GpuInstallStatus.RebootRequired, null), _old, _old, restartPending: false).Status);
        Assert.Equal(GpuInstallStatus.RebootRequired, GpuInstaller.Decide(_ok, _old, _old, restartPending: true).Status);
    }

    [Fact]
    public void Decide_does_not_take_an_older_driver_for_an_install()
    {
        Assert.Equal(GpuInstallStatus.Failed, GpuInstaller.Decide(_ok, _new, _old, restartPending: false).Status);
    }

    [Fact]
    public void Decide_counts_a_first_driver_on_a_device_without_one()
    {
        Assert.Equal(_ok, GpuInstaller.Decide(_ok, before: null, _new, restartPending: false));
    }

    [Fact]
    public void Decide_keeps_a_failure_when_nothing_changed_even_with_a_restart_flag()
    {
        var report = new GpuInstallerReport(GpuInstallStatus.Failed, "the NVIDIA installer ended with code 5");

        Assert.Equal(report, GpuInstaller.Decide(report, _old, after: null, restartPending: true));
    }
}
