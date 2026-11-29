using System.Text;

namespace DriverLift.Windows.Tests;

public class PropertyDecoderTests
{
    private static byte[] Utf16(string value) => Encoding.Unicode.GetBytes(value);

    [Fact]
    public void DecodeString_StopsAtNul()
    {
        Assert.Equal("Realtek Audio", PropertyDecoder.DecodeString(Utf16("Realtek Audio\0garbage")));
    }

    [Theory]
    [InlineData("\0")]
    [InlineData("  \0")]
    [InlineData("")]
    public void DecodeString_EmptyIsNull(string value)
    {
        Assert.Null(PropertyDecoder.DecodeString(Utf16(value)));
    }

    [Fact]
    public void DecodeStringList_SplitsMultiSz()
    {
        var raw = Utf16("PCI\\VEN_1&DEV_2\0PCI\\VEN_1\0\0");

        Assert.Equal(["PCI\\VEN_1&DEV_2", "PCI\\VEN_1"], PropertyDecoder.DecodeStringList(raw));
    }

    [Fact]
    public void DecodeStringList_EmptyBuffer_IsEmpty()
    {
        Assert.Empty(PropertyDecoder.DecodeStringList([]));
    }

    [Fact]
    public void DecodeUInt32_LittleEndian()
    {
        Assert.Equal(0xFF0000u, PropertyDecoder.DecodeUInt32([0x00, 0x00, 0xFF, 0x00]));
        Assert.Null(PropertyDecoder.DecodeUInt32([0x01]));
    }

    [Fact]
    public void DecodeFileTimeDate_UsesUtcDay()
    {
        // Midnight UTC, the way Windows stores the INF DriverVer date.
        var fileTime = new DateTime(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

        Assert.Equal(new DateOnly(2026, 3, 3), PropertyDecoder.DecodeFileTimeDate(BitConverter.GetBytes(fileTime)));
    }

    [Fact]
    public void DecodeFileTimeDate_InvalidValues_AreNull()
    {
        Assert.Null(PropertyDecoder.DecodeFileTimeDate(BitConverter.GetBytes(0L)));
        Assert.Null(PropertyDecoder.DecodeFileTimeDate(BitConverter.GetBytes(long.MaxValue)));
        Assert.Null(PropertyDecoder.DecodeFileTimeDate([1, 2, 3]));
    }

    [Fact]
    public void DecodeGuid()
    {
        var guid = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");

        Assert.Equal(guid, PropertyDecoder.DecodeGuid(guid.ToByteArray()));
    }

    [Fact]
    public void DecodeBoolean_DevpropTrueIsFF()
    {
        Assert.True(PropertyDecoder.DecodeBoolean([0xFF]));
        Assert.False(PropertyDecoder.DecodeBoolean([0x00]));
        Assert.Null(PropertyDecoder.DecodeBoolean([]));
    }
}
