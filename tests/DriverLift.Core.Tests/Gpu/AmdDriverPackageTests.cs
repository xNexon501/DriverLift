using DriverLift.Core.Gpu;
using DriverLift.Core.Inf;

namespace DriverLift.Core.Tests.Gpu;

public class AmdDriverPackageTests
{
    private const string Build = "25.10.45.29-261112a-206089C-AMD-Software-Adrenalin-Edition";

    // In the shape of the 26.11.2 display INF (u0206089.inf): the release sits in an AddReg section of the device install.
    private static InfFile Inf(params string[] releaseLines) => InfFile.Parse($$"""
        [Version]
        Signature = "$WINDOWS NT$"
        DriverVer = 11/17/2026, 32.0.21045.29003

        [ati2mtag_SoftwareDeviceSettings]
        HKR,,DDC2Disabled,%REG_DWORD%,0
        {{string.Join("\r\n", releaseLines)}}
        HKR,,BuildNumber,,"09700"

        [ati2mtag_Desktop_SoftwareDeviceSettings]
        HKR,,RadeonSoftwareVersion,,"26.11.2"

        [Strings]
        REG_DWORD = 0x00010001
        """);

    [Fact]
    public void The_offered_build_matches()
    {
        Assert.Null(AmdDriverPackage.ReleaseMismatch(Inf($"HKR,,ReleaseVersion,,\"{Build}\""), Build));
    }

    [Fact]
    public void Case_and_surrounding_spaces_do_not_matter()
    {
        Assert.Null(AmdDriverPackage.ReleaseMismatch(Inf($"hkr, ,releaseversion,,\" {Build.ToUpperInvariant()} \""), " " + Build));
    }

    [Fact]
    public void Another_build_is_refused()
    {
        string? reason = AmdDriverPackage.ReleaseMismatch(Inf("HKR,,ReleaseVersion,,\"26.20.29.02-261112a-206090C-AMD-Software-Adrenalin-Edition\""), Build);

        Assert.Equal($"the display driver is release 26.20.29.02-261112a-206090C-AMD-Software-Adrenalin-Edition, not the offered {Build}", reason);
    }

    [Fact]
    public void A_build_with_the_same_numbers_but_another_suffix_is_refused()
    {
        Assert.NotNull(AmdDriverPackage.ReleaseMismatch(Inf("HKR,,ReleaseVersion,,\"25.10.45.29-261112a-206089C-AMD-Software-PRO-Edition\""), Build));
    }

    [Fact]
    public void An_inf_without_a_release_is_refused()
    {
        Assert.Equal("the display driver names no AMD release", AmdDriverPackage.ReleaseMismatch(Inf(), Build));
    }

    [Fact]
    public void Two_different_releases_are_refused()
    {
        var inf = Inf($"HKR,,ReleaseVersion,,\"{Build}\"", "HKR,,ReleaseVersion,,\"25.10.45.30-x\"");

        Assert.Equal("the display driver names 2 different AMD releases", AmdDriverPackage.ReleaseMismatch(inf, Build));
    }

    [Fact]
    public void A_release_value_under_a_subkey_does_not_count()
    {
        Assert.Equal("the display driver names no AMD release", AmdDriverPackage.ReleaseMismatch(Inf($"HKR,UMD,ReleaseVersion,,\"{Build}\""), Build));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_offer_without_a_build_is_refused(string? build)
    {
        Assert.NotNull(AmdDriverPackage.ReleaseMismatch(Inf($"HKR,,ReleaseVersion,,\"{Build}\""), build));
    }

    [Fact]
    public void Only_the_display_and_hdmi_audio_folders_are_taken()
    {
        Assert.Equal(["Packages/Drivers/Display", "Packages/Drivers/Audio/hdmi"], AmdDriverPackage.Folders);
    }
}
