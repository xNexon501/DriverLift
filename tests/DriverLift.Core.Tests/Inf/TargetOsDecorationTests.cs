using DriverLift.Core.Inf;

namespace DriverLift.Core.Tests.Inf;

public class TargetOsDecorationTests
{
    private static readonly TargetPlatform _win11X64 = new("amd64", 10, 0, 26100);

    [Fact]
    public void TryParse_FullDecoration()
    {
        var d = TargetOsDecoration.TryParse("NTamd64.10.0.1.0x80.19041")!;

        Assert.Equal("amd64", d.Architecture);
        Assert.Equal(10, d.MajorVersion);
        Assert.Equal(0, d.MinorVersion);
        Assert.Equal(1, d.ProductType);
        Assert.Equal(0x80u, d.SuiteMask);
        Assert.Equal(19041, d.BuildNumber);
    }

    [Fact]
    public void TryParse_EmptyFields()
    {
        var d = TargetOsDecoration.TryParse("NTAMD64.10.0...16299")!;

        Assert.Equal("amd64", d.Architecture);
        Assert.Null(d.ProductType);
        Assert.Null(d.SuiteMask);
        Assert.Equal(16299, d.BuildNumber);
        Assert.Equal("NTAMD64.10.0...16299", d.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("amd64")]
    [InlineData("NTmips")]
    [InlineData("NTamd64.ten")]
    [InlineData("NTamd64.10.0.1.0x80.19041.7")]
    public void TryParse_Invalid_ReturnsNull(string text) => Assert.Null(TargetOsDecoration.TryParse(text));

    [Theory]
    [InlineData("NTamd64", true)]
    [InlineData("NTamd64.10.0", true)]
    [InlineData("NTamd64.6.3", true)]
    [InlineData("NTamd64.10.0...26100", true)]
    [InlineData("NTamd64.10.0...26200", false)]
    [InlineData("NTamd64.10.1", false)]
    [InlineData("NTamd64.11.0", false)]
    [InlineData("NTarm64", false)]
    [InlineData("NT", false)]
    [InlineData("NTx86", false)]
    [InlineData("NTamd64.10.0.1", true)]
    [InlineData("NTamd64.10.0.3", false)]
    [InlineData("NTamd64.10.0..0x80", false)]
    [InlineData("NTamd64.10.0..0", true)]
    public void AppliesTo_Windows11X64(string text, bool expected) =>
        Assert.Equal(expected, TargetOsDecoration.TryParse(text)!.AppliesTo(_win11X64));

    [Fact]
    public void AppliesTo_BuildIsIgnoredWhenOsIsNewerMajorMinor()
    {
        // Build checks only apply when major.minor match exactly; a newer OS is always applicable.
        var d = TargetOsDecoration.TryParse("NTamd64.6.3...99999")!;

        Assert.True(d.AppliesTo(_win11X64));
    }

    [Fact]
    public void AppliesTo_ArchitectureLessDecorationOnlyOnX86()
    {
        var d = TargetOsDecoration.TryParse("NT.10.0")!;

        Assert.True(d.AppliesTo(new TargetPlatform("x86", 10, 0, 19045)));
        Assert.False(d.AppliesTo(_win11X64));
    }
}
