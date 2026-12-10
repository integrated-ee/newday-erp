using System.Text;
using System.Xml;
using NewDay.Modules.Documents.Inbox;

namespace NewDay.Modules.Documents;

/// <summary>
/// The rules of the attachment upload route <c>POST /attachments/content</c> (spec docs/specs/file-upload.md FU1–FU8):
/// the limit, the media type decided from the bytes and the cleaned file name. Pure.
/// </summary>
/// <remarks>
/// <see cref="AllowedMediaTypes"/> is the one list of what may be uploaded, linked as an upload and served under its own
/// type by a download (spec open questions 3 and 5, a security choice): change it here only.
/// </remarks>
public static class AttachmentUploads
{
    /// <summary>The route that stores an upload's bytes in the caller's company's content store.</summary>
    public const string Route = "/attachments/content";

    /// <summary>The operation the route authorizes like a command (scope <c>documents.write</c>).</summary>
    public const string Operation = "attachment.upload";

    /// <summary>The largest file, in bytes (50 MiB): the length <c>attachment.add</c> accepts.</summary>
    public const long MaxBytes = 52_428_800;

    /// <summary>The name of an upload whose own name leaves nothing usable.</summary>
    public const string FallbackName = "upload";

    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";

    private const string SvgNamespace = "http://www.w3.org/2000/svg";

    /// <summary>
    /// The media types an upload may have, each with the file name extensions that belong to it (the first is the one
    /// appended to a name without one).
    /// </summary>
    private static readonly (string MediaType, string[] Extensions)[] Types =
    [
        (InboundMediaTypes.Pdf, [".pdf"]),
        (InboundMediaTypes.Png, [".png"]),
        (InboundMediaTypes.Jpeg, [".jpg", ".jpeg"]),
        (InboundMediaTypes.Tiff, [".tif", ".tiff"]),
        (InboundMediaTypes.Xml, [".xml"]),
        (InboundMediaTypes.Csv, [".csv", ".txt"]),
    ];

    /// <summary>Names Windows reserves for devices, whatever the extension: a saved file must never be one.</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>The media types an upload may have: PDF, PNG, JPEG, TIFF, XML and CSV.</summary>
    public static IReadOnlyList<string> AllowedMediaTypes { get; } = [.. Types.Select(t => t.MediaType)];

    /// <summary>True when <paramref name="mediaType"/> (any case) is one of <see cref="AllowedMediaTypes"/>.</summary>
    /// <param name="mediaType">The media type.</param>
    public static bool IsAllowed(string? mediaType) =>
        mediaType is not null && AllowedMediaTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The media type of <paramref name="content"/> from its bytes: <c>application/pdf</c>, <c>image/png</c>,
    /// <c>image/jpeg</c>, <c>image/tiff</c>, <c>application/xml</c> or <c>text/csv</c>; null for anything else, for
    /// empty content, and for HTML and SVG. Never throws.
    /// </summary>
    /// <remarks>
    /// Text is judged by what follows any leading Unicode whitespace, U+FEFF and other format characters (spec FU4a):
    /// when that is <c>&lt;</c>, the text is XML or nothing, never CSV. XML is refused when it is not well-formed (HTML
    /// that is not XML), when it has a document type declaration (a DTD can default an <c>xmlns</c> to the XHTML or SVG
    /// namespace without the bytes naming it; no DTD is ever processed), when its root is named <c>html</c> or
    /// <c>svg</c> (any case, any prefix), and when any element, attribute or attribute value is the XHTML or SVG
    /// namespace. Not refused, because a download is always a sandboxed attachment that the browser never renders from
    /// our origin: an <c>&lt;?xml-stylesheet?&gt;</c> instruction (XSLT could make HTML if the file were opened as a
    /// page), MathML and XLink attributes.
    /// </remarks>
    /// <param name="content">The bytes.</param>
    public static string? Detect(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var type = InboundMediaTypes.Detect(content);
        if (type != InboundMediaTypes.Xml && type != InboundMediaTypes.Csv)
        {
            return IsAllowed(type) ? type : null;
        }

        return MarkupStart(content) is { } start
            ? IsSafeXml(content, start) ? InboundMediaTypes.Xml : null
            : type == InboundMediaTypes.Csv ? type : null;
    }

    /// <summary>As <see cref="Detect(byte[])"/> for bytes that are not an array (they are copied once).</summary>
    /// <param name="content">The bytes.</param>
    public static string? Detect(ReadOnlySpan<byte> content) => Detect(content.ToArray());

    /// <summary>
    /// The stored name of an upload: <paramref name="declared"/> cleaned (path parts, control and format characters
    /// dropped, dot runs folded, at most 255 characters keeping the extension; <c>upload</c> when nothing is left), with
    /// <paramref name="mediaType"/>'s extension appended when the name does not already end with one of its extensions.
    /// A name that starts with a dot gets <c>upload</c> in front, and one whose first part is a name Windows reserves for
    /// a device (<c>CON</c>, <c>NUL</c>, <c>COM1</c>, …) gets <c>upload-</c> in front.
    /// </summary>
    /// <param name="declared">The name the browser sent; may be null.</param>
    /// <param name="mediaType">The media type decided from the bytes.</param>
    public static string FileName(string? declared, string mediaType)
    {
        var name = InboxFileNames.Clean(declared, FallbackName);
        if (name.StartsWith('.'))
        {
            name = FallbackName + name;
        }

        if (ReservedNames.Contains(name.Split('.')[0].TrimEnd(' ')))
        {
            name = FallbackName + "-" + name;
        }

        var extensions = Types.FirstOrDefault(t => string.Equals(t.MediaType, mediaType, StringComparison.OrdinalIgnoreCase)).Extensions;
        if (extensions is null || extensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            return Fit(name, "");
        }

        // Appended, never replaced (open question 11): "report.html" holding a PDF is "report.html.pdf".
        name = name.TrimEnd('.', ' ');
        return Fit(name.Length == 0 ? FallbackName : name, extensions[0]);
    }

    /// <summary>
    /// <paramref name="name"/> followed by <paramref name="appended"/>, at most 255 characters: a longer one keeps the
    /// name's own short extension and the appended one and cuts the stem (never between a surrogate pair).
    /// </summary>
    private static string Fit(string name, string appended)
    {
        if (name.Length + appended.Length <= InboxFileNames.MaxLength)
        {
            return name + appended;
        }

        var dot = name.LastIndexOf('.');
        var own = dot > 0 && name.Length - dot <= 16 ? name[dot..] : "";
        var stem = own.Length > 0 ? name[..dot] : name;
        var suffix = own + appended;
        var length = InboxFileNames.MaxLength - suffix.Length;
        if (char.IsHighSurrogate(stem[length - 1]))
        {
            length--;
        }

        stem = stem[..length].TrimEnd('.', ' ');
        return (stem.Length == 0 ? FallbackName : stem) + suffix;
    }

    /// <summary>
    /// The index of the first <c>&lt;</c> when only Unicode whitespace, U+FEFF and other format characters come before
    /// it; null when the text starts with anything else (or is not UTF-8, which InboundMediaTypes already refused).
    /// </summary>
    private static int? MarkupStart(byte[] content)
    {
        var index = 0;
        while (index < content.Length)
        {
            if (Rune.DecodeFromUtf8(content.AsSpan(index), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                return null;
            }

            if (rune.Value == '<')
            {
                return index;
            }

            if (!Rune.IsWhiteSpace(rune) && Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
            {
                return null;
            }

            index += consumed;
        }

        return null;
    }

    /// <summary>
    /// True when the text from <paramref name="start"/> (a <c>&lt;</c>) is well-formed XML without a document type
    /// declaration that is neither HTML nor SVG (see <see cref="Detect(byte[])"/>). Reads the bytes in place.
    /// </summary>
    private static bool IsSafeXml(byte[] content, int start)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
        };
        try
        {
            using var stream = new MemoryStream(content, start, content.Length - start, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var root = true;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if ((root && IsHtmlOrSvgName(reader.LocalName)) || IsHtmlOrSvgNamespace(reader.NamespaceURI))
                {
                    return false;
                }

                root = false;
                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        // Covers xmlns="…" and xmlns:p="…" (by their value) and attributes in such a namespace.
                        if (IsHtmlOrSvgNamespace(reader.NamespaceURI) || IsHtmlOrSvgNamespace(reader.Value.Trim()))
                        {
                            return false;
                        }
                    }
                    while (reader.MoveToNextAttribute());

                    reader.MoveToElement();
                }
            }

            return !root;
        }
        catch (Exception e) when (e is XmlException or ArgumentException or DecoderFallbackException or NotSupportedException)
        {
            // Not well-formed, a DTD, or an encoding the declaration names but the bytes are not.
            return false;
        }
    }

    private static bool IsHtmlOrSvgName(string name) =>
        name.Equals("html", StringComparison.OrdinalIgnoreCase) || name.Equals("svg", StringComparison.OrdinalIgnoreCase);

    private static bool IsHtmlOrSvgNamespace(string uri) =>
        uri.Equals(XhtmlNamespace, StringComparison.OrdinalIgnoreCase) || uri.Equals(SvgNamespace, StringComparison.OrdinalIgnoreCase);
}
