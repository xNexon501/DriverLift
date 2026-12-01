using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DriverLift.Core.Drivers;
using DriverLift.Core.Gpu;

namespace DriverLift.Core.Settings;

public enum UiLanguage
{
    /// <summary>Polish when the Windows UI language is Polish, English otherwise.</summary>
    Windows,

    English,

    Polish,
}

/// <summary>An update the user does not want offered: every update for a device, or one offered version on it.</summary>
/// <param name="DeviceInstanceId">The device the rule is for.</param>
/// <param name="DeviceName">Shown in the settings list, also when the device is gone.</param>
/// <param name="Version">Null: every update for the device. Otherwise only an offer with exactly this version.</param>
public sealed record IgnoredUpdate(string DeviceInstanceId, string DeviceName, string? Version)
{
    public bool Matches(DeviceUpdateCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return string.Equals(check.Device.InstanceId, DeviceInstanceId, StringComparison.OrdinalIgnoreCase)
            && (Version is null || (check.Best is { } best && best.Candidate.Version.ToString() == Version));
    }
}

/// <summary>Settings shared by the app and the CLI.</summary>
/// <param name="SelectStorageDrivers">
/// Storage controller updates are selected like the others (by default, by "Select all" and by a CLI update
/// without a device list). Off by default: a wrong storage driver can stop Windows from starting.
/// </param>
/// <param name="NvidiaChannel">NVIDIA release channel on the Graphics card tab: Game Ready or Studio.</param>
/// <param name="AmdChannel">AMD release channel on the Graphics card tab: Recommended or Optional.</param>
public sealed record AppSettings(
    int SchemaVersion,
    UiLanguage Language,
    bool SelectStorageDrivers,
    IReadOnlyList<IgnoredUpdate> Ignored,
    GpuChannel NvidiaChannel = GpuChannel.GameReady,
    GpuChannel AmdChannel = GpuChannel.Recommended)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>WHY a limit: the file is read by an elevated process; a huge file is not ours.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    private static readonly SettingsJsonContext _context = new(new JsonSerializerOptions(SettingsJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static AppSettings Default { get; } = new(CurrentSchemaVersion, UiLanguage.Windows, false, []);

    /// <summary>The rule that hides this update, or null. Only updates can be ignored.</summary>
    public IgnoredUpdate? IgnoreRuleFor(DeviceUpdateCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check is { Status: UpdateStatus.UpdateAvailable, Best: not null }
            ? Ignored.FirstOrDefault(r => r.Matches(check))
            : null;
    }

    /// <summary>
    /// Adds <paramref name="rule"/>. A rule for the whole device replaces the device's version rules (they say less);
    /// a version rule is not added when the whole device is already ignored.
    /// </summary>
    public AppSettings Ignore(IgnoredUpdate rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        bool SameDevice(IgnoredUpdate r) => string.Equals(r.DeviceInstanceId, rule.DeviceInstanceId, StringComparison.OrdinalIgnoreCase);
        if (Ignored.Any(r => SameDevice(r) && (r.Version is null || r.Version == rule.Version)))
        {
            return this;
        }

        var rest = rule.Version is null ? Ignored.Where(r => !SameDevice(r)) : Ignored;
        return this with { Ignored = [.. rest, rule] };
    }

    public AppSettings StopIgnoring(IgnoredUpdate rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return this with
        {
            Ignored = [.. Ignored.Where(r => !(string.Equals(r.DeviceInstanceId, rule.DeviceInstanceId, StringComparison.OrdinalIgnoreCase) && r.Version == rule.Version))],
        };
    }

    public string Serialize() => JsonSerializer.Serialize(this, _context.AppSettings);

    public static AppSettings Deserialize(string json)
    {
        var settings = JsonSerializer.Deserialize(json, _context.AppSettings) ?? throw new InvalidDataException("The settings file is empty.");
        if (settings.SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Unsupported settings schema version {settings.SchemaVersion}.");
        }

        if (!Enum.IsDefined(settings.Language)
            || settings.NvidiaChannel is not (GpuChannel.GameReady or GpuChannel.Studio)
            || settings.AmdChannel is not (GpuChannel.Recommended or GpuChannel.Optional)
            || settings.Ignored is null
            || settings.Ignored.Any(r => string.IsNullOrEmpty(r?.DeviceInstanceId)))
        {
            throw new InvalidDataException("The settings file has invalid values.");
        }

        return settings;
    }

    /// <summary>The settings in <paramref name="path"/>, or the defaults when the file doesn't exist yet.</summary>
    public static AppSettings Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return Default;
        }

        return info.Length > MaxFileBytes
            ? throw new InvalidDataException($"'{path}' is larger than {MaxFileBytes} bytes, not a settings file.")
            : Deserialize(File.ReadAllText(path));
    }

    /// <summary>Writes to a temporary file next to <paramref name="path"/> and replaces it, so a crash never leaves half a file.</summary>
    public void Save(string path)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, Serialize());
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
