using DriverLift.Core;

namespace DriverLift.Core.Tests;

public class ProductInfoTests
{
    [Fact]
    public void Version_HasNoSourceRevisionSuffix()
    {
        Assert.DoesNotContain('+', ProductInfo.Version);
        Assert.True(System.Version.TryParse(ProductInfo.Version, out _), $"Not a plain version: '{ProductInfo.Version}'");
    }

    [Fact]
    public void Tagline_UsesOnlyAsciiDashes()
    {
        // Project rule: no em-dash or en-dash in anything the user sees.
        // Code points, so the source file itself stays free of these characters.
        Assert.DoesNotContain((char)0x2014, ProductInfo.Tagline); // em-dash
        Assert.DoesNotContain((char)0x2013, ProductInfo.Tagline); // en-dash
    }
}
