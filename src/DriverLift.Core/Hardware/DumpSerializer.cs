using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DriverLift.Core.Hardware;

/// <summary>JSON for hardware dumps. Source-generated (no reflection), camelCase, LF line endings.</summary>
public static class DumpSerializer
{
    /// <summary>A real dump is well under 1 MB. The limit guards against reading something that isn't a dump.</summary>
    public const long MaxDumpBytes = 32 * 1024 * 1024;

    /// <summary>
    /// WHY the relaxed encoder: the default one writes '&amp;' as & and every non-ASCII letter as \uXXXX,
    /// so dumps couldn't be read or grepped for IDs like "VEN_8086&amp;DEV_". Relaxed escaping is only unsafe
    /// when JSON is embedded in HTML, which dumps never are. JSON-mandatory escapes (quotes, control
    /// characters) still apply.
    /// </summary>
    private static readonly DumpJsonContext _context = new(new JsonSerializerOptions(DumpJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static string Serialize(HardwareDump dump) =>
        JsonSerializer.Serialize(dump, _context.HardwareDump);

    public static HardwareDump Deserialize(string json)
    {
        var dump = JsonSerializer.Deserialize(json, _context.HardwareDump)
            ?? throw new InvalidDataException("The dump is empty.");

        if (dump.SchemaVersion != HardwareDump.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Unsupported dump schema version {dump.SchemaVersion} (expected {HardwareDump.CurrentSchemaVersion}).");
        }

        return dump;
    }

    public static HardwareDump ReadFile(string path)
    {
        var length = new FileInfo(path).Length;
        if (length > MaxDumpBytes)
        {
            throw new InvalidDataException($"'{path}' is {length} bytes, larger than the {MaxDumpBytes} byte limit for a dump.");
        }

        return Deserialize(File.ReadAllText(path));
    }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    NewLine = "\n",
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HardwareDump))]
internal sealed partial class DumpJsonContext : JsonSerializerContext;
