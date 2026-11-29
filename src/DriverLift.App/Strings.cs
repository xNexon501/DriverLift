using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace DriverLift.App;

/// <summary>UI strings from <c>Strings/&lt;language&gt;/Resources.resw</c>. XAML uses x:Uid for the same file.</summary>
internal static class Strings
{
    private static readonly ResourceLoader _loader = new();

    public static string Get(string key) => _loader.GetString(key) is { Length: > 0 } value ? value : key;

    public static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Get(key), args);
}
