using System.Xml;
using System.Xml.Linq;

namespace DriverLift.Sources.Oem;

/// <summary>Loads an OEM catalog: no DTD, no external resources, a size limit. The encoding comes from the BOM or the XML declaration.</summary>
internal static class SafeXml
{
    /// <exception cref="SourceException">Not well-formed, a DTD, or larger than <paramref name="maxCharacters"/>.</exception>
    public static XDocument Load(Stream xml, long maxCharacters, string what)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maxCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false,
        };

        try
        {
            using var reader = XmlReader.Create(xml, settings);
            return XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new SourceException($"{what} can't be read: {ex.Message}", ex);
        }
    }
}
