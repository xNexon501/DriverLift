using System.Text;

namespace DriverLift.Core.Inf;

/// <summary>
/// Low-level INF reader: sections and entries, following the Microsoft Learn "General Syntax Rules for INF Files".
/// Values are kept raw (quotes removed, <c>%strkey%</c> tokens untouched); <see cref="Expand"/> substitutes them.
/// Input may come from the internet (downloaded packages), so the parser never evaluates anything and enforces a size limit.
/// </summary>
public sealed class InfFile
{
    /// <summary>
    /// The largest INF on the dev PC is about 5 MB (UTF-16). Anything far beyond that is not a real driver INF.
    /// </summary>
    public const int MaxFileBytes = 32 * 1024 * 1024;

    private readonly Dictionary<string, List<InfLine>> _sections;
    private readonly Dictionary<string, string> _strings;

    private InfFile(Dictionary<string, List<InfLine>> sections)
    {
        _sections = sections;
        _strings = BuildStrings(sections);
    }

    public static InfFile Load(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
        {
            throw new InfFormatException($"INF file is larger than {MaxFileBytes} bytes: {path}");
        }

        return Parse(File.ReadAllBytes(path));
    }

    public static InfFile Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxFileBytes)
        {
            throw new InfFormatException($"INF data is larger than {MaxFileBytes} bytes.");
        }

        return Parse(Decode(bytes));
    }

    public static InfFile Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxFileBytes)
        {
            throw new InfFormatException($"INF text is longer than {MaxFileBytes} characters.");
        }

        var sections = new Dictionary<string, List<InfLine>>(StringComparer.OrdinalIgnoreCase);
        List<InfLine>? current = null;
        string currentName = "";

        var logical = new StringBuilder();
        int logicalStart = 0;
        int lineNumber = 0;
        bool continuing = false;

        foreach (string physical in SplitLines(text))
        {
            lineNumber++;
            if (!continuing)
            {
                logical.Clear();
                logicalStart = lineNumber;
            }

            continuing = StripComment(physical, out string content);
            logical.Append(content);
            if (continuing)
            {
                continue;
            }

            string line = logical.ToString().Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line[0] == '[')
            {
                currentName = ParseSectionHeader(line, logicalStart);
                if (!sections.TryGetValue(currentName, out current))
                {
                    // WHY merge: duplicate section names are legal, Windows merges their entries into one section.
                    current = [];
                    sections[currentName] = current;
                }

                continue;
            }

            // Entries before the first section header are ignored, as Windows does.
            current?.Add(ParseEntry(line, currentName, logicalStart));
        }

        return new InfFile(sections);
    }

    public bool HasSection(string name) => _sections.ContainsKey(name);

    /// <summary>Every entry of every section.</summary>
    public IEnumerable<InfLine> AllLines => _sections.Values.SelectMany(s => s);

    /// <summary>Entries of a section (duplicate sections merged). Empty when the section doesn't exist.</summary>
    public IReadOnlyList<InfLine> GetSection(string name) =>
        _sections.TryGetValue(name, out var lines) ? lines : [];

    /// <summary>First entry with the given key in a section, or null.</summary>
    public InfLine? GetEntry(string section, string key) =>
        GetSection(section).FirstOrDefault(l => string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Substitutes <c>%strkey%</c> tokens from the Strings section and turns <c>%%</c> into <c>%</c>.
    /// An undefined token is left as written. String values are inserted literally (no recursive expansion,
    /// so a malicious INF can't build an expansion bomb).
    /// </summary>
    public string Expand(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!raw.Contains('%', StringComparison.Ordinal))
        {
            return raw;
        }

        var sb = new StringBuilder(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            char c = raw[i];
            if (c != '%')
            {
                sb.Append(c);
                i++;
                continue;
            }

            if (i + 1 < raw.Length && raw[i + 1] == '%')
            {
                sb.Append('%');
                i += 2;
                continue;
            }

            int end = raw.IndexOf('%', i + 1);
            if (end < 0)
            {
                sb.Append(raw, i, raw.Length - i);
                break;
            }

            string key = raw.Substring(i + 1, end - i - 1);
            if (_strings.TryGetValue(key, out string? value))
            {
                sb.Append(value);
            }
            else
            {
                sb.Append(raw, i, end - i + 1);
            }

            i = end + 1;
        }

        return sb.ToString();
    }

    /// <summary>
    /// WHY this order: real INFs are UTF-16LE with a BOM (about 94% of the inbox ones) or plain ASCII.
    /// Without a BOM we try strict UTF-8 and fall back to Latin-1, which never fails; non-ASCII text only
    /// appears in display strings, never in hardware IDs or section names.
    /// </summary>
    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        // INF entries end at CR or LF; CRLF counts as one line break.
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n')
            {
                yield return text[start..i];
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    /// <summary>
    /// Cuts the comment (<c>;</c> outside quotes) and detects a trailing <c>\</c> continuator outside quotes.
    /// Returns true when the logical line continues on the next physical line.
    /// </summary>
    private static bool StripComment(string line, out string content)
    {
        bool inQuote = false;
        int end = line.Length;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuote && i + 1 < line.Length && line[i + 1] == '"')
                {
                    i++;
                    continue;
                }

                inQuote = !inQuote;
            }
            else if (c == ';' && !inQuote)
            {
                end = i;
                break;
            }
        }

        if (inQuote)
        {
            // WHY lenient: inbox INFs (hidspi_km.inf, usbcciddriver.inf, ...) contain unterminated quotes and
            // Windows accepts them. The quoted string simply ends at the end of the line; no continuation.
            content = line;
            return false;
        }

        string kept = line[..end].TrimEnd();
        if (kept.EndsWith('\\'))
        {
            content = kept[..^1];
            return true;
        }

        content = line[..end];
        return false;
    }

    private static string ParseSectionHeader(string line, int lineNumber)
    {
        bool inQuote = false;
        for (int i = 1; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                inQuote = !inQuote;
            }
            else if (c == ']' && !inQuote)
            {
                return Unquote(line[1..i]);
            }
        }

        throw new InfFormatException($"Section header without ']' on line {lineNumber}.");
    }

    private static InfLine ParseEntry(string line, string section, int lineNumber)
    {
        int eq = IndexOutsideQuotes(line, '=', 0);
        string? key = eq < 0 ? null : Unquote(line[..eq]);
        string rawValue = eq < 0 ? line : line[(eq + 1)..];

        var values = new List<string>();
        int start = 0;
        while (true)
        {
            int comma = IndexOutsideQuotes(rawValue, ',', start);
            if (comma < 0)
            {
                values.Add(Unquote(rawValue[start..]));
                break;
            }

            values.Add(Unquote(rawValue[start..comma]));
            start = comma + 1;
        }

        // A bare "key=" has one empty value; keep it so positions stay meaningful.
        return new InfLine(section, key, values, Unquote(rawValue), lineNumber);
    }

    private static int IndexOutsideQuotes(string s, char target, int start)
    {
        bool inQuote = false;
        for (int i = start; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '"')
            {
                inQuote = !inQuote;
            }
            else if (c == target && !inQuote)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Trims whitespace outside quotes, strips the quotes and turns <c>""</c> inside them into <c>"</c>.</summary>
    internal static string Unquote(string field)
    {
        string s = field.Trim();
        if (!s.Contains('"', StringComparison.Ordinal))
        {
            return s;
        }

        var sb = new StringBuilder(s.Length);
        bool inQuote = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '"')
            {
                sb.Append(c);
            }
            else if (inQuote && i + 1 < s.Length && s[i + 1] == '"')
            {
                sb.Append('"');
                i++;
            }
            else
            {
                inQuote = !inQuote;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// WHY [Strings] first: it is what Windows falls back to and what most INFs define. Language-specific
    /// sections only change display names, which don't affect matching.
    /// </summary>
    private static Dictionary<string, string> BuildStrings(Dictionary<string, List<InfLine>> sections)
    {
        List<InfLine>? chosen = null;
        if (!sections.TryGetValue("Strings", out chosen) && !sections.TryGetValue("Strings.0409", out chosen))
        {
            chosen = sections
                .Where(s => s.Key.StartsWith("Strings.", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Value)
                .FirstOrDefault();
        }

        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in chosen ?? [])
        {
            if (line.Key is { Length: > 0 } key)
            {
                // First definition wins, like a duplicate key in the merged section.
                strings.TryAdd(key, line.RawValue);
            }
        }

        return strings;
    }
}
