namespace DriverLift.Core.Inf;

/// <summary>
/// One logical INF entry: <c>key = value1, value2, ...</c> or just <c>value1, value2, ...</c>.
/// Quotes are already removed; <c>%strkey%</c> tokens are not expanded (see <see cref="InfFile.Expand"/>).
/// </summary>
/// <param name="Section">Section the entry belongs to.</param>
/// <param name="Key">Text before the first unquoted <c>=</c>, or null when the entry has none.</param>
/// <param name="Values">Comma-separated fields after the <c>=</c>. Omitted fields are empty strings.</param>
/// <param name="RawValue">Everything after the <c>=</c> as one string (used for [Strings], whose values may contain commas).</param>
/// <param name="LineNumber">1-based physical line where the entry starts.</param>
public sealed record InfLine(string Section, string? Key, IReadOnlyList<string> Values, string RawValue, int LineNumber)
{
    /// <summary>Field at <paramref name="index"/>, or null when it is missing or empty.</summary>
    public string? Value(int index) => index < Values.Count && Values[index].Length > 0 ? Values[index] : null;
}
