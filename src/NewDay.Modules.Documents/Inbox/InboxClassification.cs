using System.Globalization;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>What an inbound file is by its structure (spec IN40).</summary>
/// <param name="Kind">The kind (<see cref="InboundKinds"/>).</param>
/// <param name="Format">The recognizing format's code; null for <see cref="InboundKinds.Other"/>.</param>
public sealed record InboundClassification(string Kind, string? Format)
{
    /// <summary>Not recognized: kind <see cref="InboundKinds.Other"/>, no format.</summary>
    public static InboundClassification Other { get; } = new(InboundKinds.Other, null);
}

/// <summary>
/// Recognizes inbound files of one format by their structure only (the root element of an XML, a statement a format
/// reads); pure and deterministic, never reads text into a decision (design rule 7).
/// </summary>
public interface IInboundClassifier
{
    /// <summary>The classification when the content is of this classifier's format; null otherwise. Should never throw.</summary>
    /// <param name="content">The file's bytes.</param>
    InboundClassification? Classify(ReadOnlySpan<byte> content);
}

/// <summary>A module that offers inbound classifiers (e-invoicing for its formats, bank for its statement formats).</summary>
public interface IInboundClassifierSource
{
    /// <summary>The module's classifiers given the installed modules (which bring the formats).</summary>
    /// <param name="installed">The installed modules, in order.</param>
    IReadOnlyList<IInboundClassifier> InboundClassifiers(IReadOnlyList<IModule> installed);
}

/// <summary>The installed classifiers, asked in order; the first answer wins.</summary>
public sealed class InboxClassifiers
{
    private readonly IInboundClassifier[] _classifiers;

    /// <summary>Creates the set.</summary>
    /// <param name="classifiers">The classifiers, in order.</param>
    public InboxClassifiers(IReadOnlyList<IInboundClassifier> classifiers)
    {
        ArgumentNullException.ThrowIfNull(classifiers);
        _classifiers = [.. classifiers];
    }

    /// <summary>The classifiers every <see cref="IInboundClassifierSource"/> among <paramref name="modules"/> offers, in module order.</summary>
    /// <param name="modules">The installed modules.</param>
    public static InboxClassifiers Of(IReadOnlyList<IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return new InboxClassifiers([.. modules.OfType<IInboundClassifierSource>().SelectMany(s => s.InboundClassifiers(modules))]);
    }

    /// <summary>
    /// The first classifier's answer, or <see cref="InboundClassification.Other"/>; a classifier that throws counts as no
    /// answer. Bounded (spec IN45, IN46): content above <see cref="InboxLimits.MaxClassifyBytes"/> is never shown to a
    /// classifier, and XML whose root a streaming reader cannot reach (malformed, or with a DTD) is not either.
    /// </summary>
    /// <param name="content">The file's bytes.</param>
    public InboundClassification Classify(ReadOnlySpan<byte> content)
    {
        if (content.Length > InboxLimits.MaxClassifyBytes || (InboundXml.LooksLikeXml(content) && InboundXml.RootOf(content) is null))
        {
            return InboundClassification.Other;
        }

        foreach (var classifier in _classifiers)
        {
            InboundClassification? answer;
            try
            {
                answer = classifier.Classify(content);
            }
#pragma warning disable CA1031 // A broken classifier (any exception) must never stop a file from arriving: it counts as no answer.
            catch (Exception)
#pragma warning restore CA1031
            {
                continue;
            }

            // An answer the receive command would refuse (a malformed kind, a format that does not fit) is no answer.
            if (answer is not null && !InboxRules.IsReservedKind(answer.Kind) && InboxRules.ClassificationError(answer.Kind, answer.Format) is null)
            {
                return answer;
            }
        }

        return InboundClassification.Other;
    }
}

/// <summary>The media types the inbox accepts, decided from the bytes, never from a declared type or name (spec IN41).</summary>
public static class InboundMediaTypes
{
    /// <summary>PDF.</summary>
    public const string Pdf = "application/pdf";

    /// <summary>XML (also e-invoices and camt.053).</summary>
    public const string Xml = "application/xml";

    /// <summary>CSV: any UTF-8 text without control characters that is not XML.</summary>
    public const string Csv = "text/csv";

    /// <summary>PNG.</summary>
    public const string Png = "image/png";

    /// <summary>JPEG.</summary>
    public const string Jpeg = "image/jpeg";

    /// <summary>TIFF.</summary>
    public const string Tiff = "image/tiff";

    /// <summary>A raw e-mail message: only for the mailbox channel, when a mail brings no allowed attachment.</summary>
    public const string Message = "message/rfc822";

    /// <summary>The types allowed on every channel.</summary>
    public static IReadOnlyList<string> Allowed { get; } = [Pdf, Xml, Csv, Png, Jpeg, Tiff];

    /// <summary>The allowed media type of <paramref name="content"/> by its signature, or null when it is none of them.</summary>
    /// <param name="content">The bytes.</param>
    public static string? Detect(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty)
        {
            return null;
        }

        if (content.StartsWith("%PDF-"u8))
        {
            return Pdf;
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return Png;
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            return Jpeg;
        }

        if (content.StartsWith("II*\0"u8) || content.StartsWith("MM\0*"u8))
        {
            return Tiff;
        }

        // Anything else must be text: valid UTF-8 without control characters but tab, line feed and carriage return.
        var text = content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? content[3..] : content;
        var rest = text;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf8(rest, out var rune, out var consumed) != System.Buffers.OperationStatus.Done
                || (Rune.IsControl(rune) && rune.Value is not ('\t' or '\n' or '\r')))
            {
                return null;
            }

            rest = rest[consumed..];
        }

        var start = text.IndexOfAnyExcept(" \t\r\n"u8);
        return start >= 0 && text[start] == (byte)'<' ? Xml : start >= 0 ? Csv : null;
    }
}

/// <summary>Cleans file names that come from outside (spec IN42).</summary>
public static class InboxFileNames
{
    /// <summary>
    /// The last path segment of <paramref name="name"/> without control characters, trimmed, at most 255 characters
    /// (keeping the extension); <paramref name="fallback"/> when nothing usable is left (blank, <c>.</c>, <c>..</c>).
    /// </summary>
    /// <param name="name">The name as given; may be null.</param>
    /// <param name="fallback">The name to use instead.</param>
    public static string Clean(string? name, string fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (name is null)
        {
            return fallback;
        }

        var segment = name[(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1)..];
        var kept = new StringBuilder(segment.Length);
        foreach (var rune in segment.EnumerateRunes())
        {
            // Control and format characters (also the bidirectional overrides that disguise an extension) are dropped.
            if (!Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format)
            {
                kept.Append(rune.ToString());
            }
        }

        var cleaned = kept.ToString().Trim();
        while (cleaned.Contains("..", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("..", ".", StringComparison.Ordinal);
        }

        if (cleaned.Length > MaxLength)
        {
            cleaned = Cut(cleaned);
        }

        return cleaned.Length == 0 || cleaned == "." ? fallback : cleaned;
    }

    /// <summary>The longest file name: 255 characters.</summary>
    public const int MaxLength = 255;

    /// <summary>A name cut to <see cref="MaxLength"/>, keeping a short extension and never splitting a surrogate pair.</summary>
    private static string Cut(string name)
    {
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 16 ? name[dot..] : "";
        var stem = extension.Length > 0 ? name[..dot] : name;
        var length = MaxLength - extension.Length;
        if (char.IsHighSurrogate(stem[length - 1]))
        {
            length--;
        }

        return stem[..length].TrimEnd('.', ' ') + extension;
    }
}
