using System.Xml;
using System.Xml.Linq;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// The root element of inbound XML, read with a streaming reader over at most the first <see cref="MaxPrefixBytes"/>
/// bytes (spec IN45, IN46): never a whole document, never a DTD (prohibited, so no entity is ever expanded). Classifiers
/// and formats call it before anything else. Pure.
/// </summary>
public static class InboundXml
{
    /// <summary>How much of the start of a file is read to find its root: 64 KiB (the prolog and the root's start tag).</summary>
    public const int MaxPrefixBytes = 64 * 1024;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        MaxCharactersInDocument = 0,
        MaxCharactersFromEntities = 1024,
    };

    /// <summary>True when the first character after a UTF-8 byte-order mark and whitespace is <c>&lt;</c>.</summary>
    /// <param name="content">The bytes.</param>
    public static bool LooksLikeXml(ReadOnlySpan<byte> content)
    {
        var text = content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? content[3..] : content;
        var start = text.IndexOfAnyExcept(" \t\r\n"u8);
        return start >= 0 && text[start] == (byte)'<';
    }

    /// <summary>
    /// The name of the root element, or null when the start of the content is not XML whose root element starts within
    /// <see cref="MaxPrefixBytes"/> (not XML, malformed before the root, or with a document type declaration).
    /// </summary>
    /// <param name="content">The bytes.</param>
    public static XName? RootOf(ReadOnlySpan<byte> content)
    {
        if (!LooksLikeXml(content))
        {
            return null;
        }

        using var stream = new MemoryStream(content[..Math.Min(content.Length, MaxPrefixBytes)].ToArray(), writable: false);
        try
        {
            using var reader = XmlReader.Create(stream, Settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    return XName.Get(reader.LocalName, reader.NamespaceURI);
                }
            }

            return null;
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
