using System.Reflection;

namespace DriverLift.Core;

/// <summary>Product name and version shown by the CLI and, later, the GUI.</summary>
public static class ProductInfo
{
    public const string Name = "DriverLift";

    public const string Tagline = "Open-source driver updater for Windows. No ads, no tracking.";

    /// <summary>
    /// Version from <c>AssemblyInformationalVersion</c>, without the "+commit" suffix the SDK appends
    /// when building from a git repository.
    /// </summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var informational = typeof(ProductInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (string.IsNullOrEmpty(informational))
        {
            return "0.0.0";
        }

        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}
