using DriverLift.Core.Drivers;

namespace DriverLift.Core.Tests.Drivers;

public class DriverVersionTests
{
    [Theory]
    [InlineData("31.0.101.5186", 31, 0, 101, 5186)]
    [InlineData("10.0", 10, 0, 0, 0)]
    [InlineData(" 1.2.3 ", 1, 2, 3, 0)]
    [InlineData("65535.65535.65535.65535", 65535, 65535, 65535, 65535)]
    public void TryParse_Valid(string text, int a, int b, int c, int d)
    {
        Assert.True(DriverVersion.TryParse(text, out var v));
        Assert.Equal(new DriverVersion((ushort)a, (ushort)b, (ushort)c, (ushort)d), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.x")]
    [InlineData("65536.0.0.0")]
    [InlineData("-1.0")]
    [InlineData("1..2")]
    public void TryParse_Invalid(string? text) => Assert.False(DriverVersion.TryParse(text, out _));

    [Fact]
    public void Compare_IsNumericPerPart()
    {
        // WHY a test: a string compare would say 24.9 > 24.10.
        Assert.True(DriverVersion.ParseOrNull("24.10.0.4") > DriverVersion.ParseOrNull("24.9.0.4"));
        Assert.True(DriverVersion.ParseOrNull("1.0.0.1") > DriverVersion.ParseOrNull("1.0"));
        Assert.Equal(0, DriverVersion.ParseOrNull("1.0")!.Value.CompareTo(DriverVersion.ParseOrNull("1.0.0.0")!.Value));
    }

    [Fact]
    public void ToString_AlwaysFourParts() =>
        Assert.Equal("10.0.0.0", DriverVersion.ParseOrNull("10.0")!.Value.ToString());
}
