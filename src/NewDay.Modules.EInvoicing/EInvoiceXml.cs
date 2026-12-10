using System.Xml;
using System.Xml.Linq;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>Safe XML for received documents (design rule 7, spec N43): no DTD, no entities, no resolver, a size limit.</summary>
public static class EInvoiceXml
{
    /// <summary>The largest file read: 10 MB (the operator's limit for a request).</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>Loads received bytes as XML.</summary>
    /// <param name="content">The bytes.</param>
    /// <exception cref="EInvoiceParseException">Too large (<see cref="EInvoiceErrors.TooLarge"/>), a DTD or entity (<see cref="EInvoiceErrors.XmlDtd"/>), or not well-formed (<see cref="EInvoiceErrors.NotXml"/>).</exception>
    public static XDocument Load(ReadOnlySpan<byte> content)
    {
        if (content.Length > MaxBytes)
        {
            throw new EInvoiceParseException(EInvoiceErrors.TooLarge, $"The file has {content.Length} bytes; at most {MaxBytes} are read.");
        }

        using var stream = new MemoryStream(content.ToArray(), writable: false);
        try
        {
            using var reader = XmlReader.Create(stream, Settings());
            return XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException e)
        {
            throw HasDtd(content)
                ? new EInvoiceParseException(EInvoiceErrors.XmlDtd, "The file has a document type declaration (DTD) or entities, which are never read.")
                : new EInvoiceParseException(EInvoiceErrors.NotXml, "The file is not well-formed XML (line " + e.LineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").");
        }
    }

    /// <summary>The root element's name, read with a streaming reader over the start of the bytes only (spec inbound channels IN45); null when the bytes are not XML, too large or have a DTD. Never throws.</summary>
    /// <param name="content">The bytes.</param>
    public static XName? RootOf(ReadOnlySpan<byte> content) =>
        content.IsEmpty || content.Length > MaxBytes ? null : NewDay.Modules.Documents.Inbox.InboundXml.RootOf(content);

    /// <summary>
    /// Every text of the model that XML 1.0 cannot carry (control characters such as U+000B, unpaired surrogates), as
    /// <see cref="EInvoiceErrors.BusinessRule"/> errors with <paramref name="rule"/>: an XML format refuses them in its
    /// <see cref="IEInvoiceFormat.Validate"/>, so a send is refused instead of failing in the worker.
    /// </summary>
    /// <param name="invoice">The model.</param>
    /// <param name="rule">The format's rule id.</param>
    public static IReadOnlyList<TypedError> CheckText(EInvoice invoice, string rule)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var errors = new List<TypedError>();
        foreach (var (field, text) in Texts(invoice))
        {
            if (text is not null && !IsXmlText(text))
            {
                errors.Add(new TypedError(EInvoiceErrors.BusinessRule, rule + ": The text has characters XML cannot carry.", field, rule));
            }
        }

        return errors;
    }

    /// <summary>True when every character of <paramref name="text"/> is allowed in XML 1.0.</summary>
    /// <param name="text">The text.</param>
    public static bool IsXmlText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (!XmlConvert.IsXmlChar(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<(string Field, string? Text)> Texts(EInvoice invoice)
    {
        yield return ("invoice.number", invoice.Number);
        yield return ("invoice.currency", invoice.Currency);
        yield return ("invoice.taxCurrency", invoice.TaxCurrency);
        yield return ("invoice.buyerReference", invoice.BuyerReference);
        yield return ("invoice.paymentReference", invoice.PaymentReference);
        yield return ("invoice.precedingInvoice.number", invoice.PrecedingInvoice?.Number);
        foreach (var (role, party) in new[] { ("seller", invoice.Seller), ("buyer", invoice.Buyer) })
        {
            yield return ($"invoice.{role}.name", party.Name);
            yield return ($"invoice.{role}.registrationNumber", party.RegistrationNumber);
            yield return ($"invoice.{role}.vatNumber", party.VatNumber);
            yield return ($"invoice.{role}.address.line1", party.Address?.Line1);
            yield return ($"invoice.{role}.address.city", party.Address?.City);
            yield return ($"invoice.{role}.address.postalCode", party.Address?.PostalCode);
            yield return ($"invoice.{role}.address.countryCode", party.Address?.CountryCode);
            yield return ($"invoice.{role}.electronicAddress.scheme", party.ElectronicAddress?.Scheme);
            yield return ($"invoice.{role}.electronicAddress.value", party.ElectronicAddress?.Value);
        }

        for (var i = 0; i < invoice.PaymentAccounts.Count; i++)
        {
            var at = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"invoice.paymentAccounts[{i}]");
            yield return (at + ".iban", invoice.PaymentAccounts[i].Iban);
            yield return (at + ".bic", invoice.PaymentAccounts[i].Bic);
            yield return (at + ".accountName", invoice.PaymentAccounts[i].AccountName);
        }

        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            var at = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"invoice.lines[{i}]");
            yield return (at + ".id", invoice.Lines[i].Id);
            yield return (at + ".itemName", invoice.Lines[i].ItemName);
            yield return (at + ".unitCode", invoice.Lines[i].UnitCode);
            yield return (at + ".vat.code", invoice.Lines[i].Vat.Code);
        }

        for (var i = 0; i < invoice.VatBreakdown.Count; i++)
        {
            var at = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"invoice.vatBreakdown[{i}]");
            yield return (at + ".categoryCode", invoice.VatBreakdown[i].CategoryCode);
            yield return (at + ".exemptionReasonCode", invoice.VatBreakdown[i].ExemptionReasonCode);
            yield return (at + ".exemptionReason", invoice.VatBreakdown[i].ExemptionReason);
        }

        for (var i = 0; i < invoice.Notes.Count; i++)
        {
            yield return (string.Create(System.Globalization.CultureInfo.InvariantCulture, $"invoice.notes[{i}]"), invoice.Notes[i]);
        }
    }

    /// <summary>True when the bytes declare a document type or an entity (ASCII markup, as UTF-8 writes it).</summary>
    /// <param name="content">The bytes.</param>
    internal static bool HasDtd(ReadOnlySpan<byte> content) =>
        content.IndexOf("<!DOCTYPE"u8) >= 0 || content.IndexOf("<!ENTITY"u8) >= 0;

    /// <summary>No DTD (refused, never expanded), no resolver (nothing is fetched), nothing external.</summary>
    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 0,
        MaxCharactersInDocument = MaxBytes,
        IgnoreProcessingInstructions = true,
        CloseInput = false,
    };
}

/// <summary>Picks the format of received bytes.</summary>
public static class EInvoiceFormats
{
    /// <summary>The first format that recognizes <paramref name="content"/>, or null.</summary>
    /// <param name="content">The bytes.</param>
    /// <param name="formats">The installed formats, in order.</param>
    public static IEInvoiceFormat? Detect(ReadOnlySpan<byte> content, IEnumerable<IEInvoiceFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        foreach (var format in formats)
        {
            if (format.Recognizes(content))
            {
                return format;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads received bytes (spec N43): too large → <see cref="EInvoiceErrors.TooLarge"/> without parsing; no format
    /// recognizes them → <see cref="EInvoiceErrors.UnknownFormat"/>; otherwise the format's parse result.
    /// </summary>
    /// <param name="content">The bytes.</param>
    /// <param name="formats">The installed formats.</param>
    /// <returns>The format's code (or null) and what it read.</returns>
    public static (string? Format, EInvoiceParseResult Result) Read(ReadOnlyMemory<byte> content, IEnumerable<IEInvoiceFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        if (content.Length > EInvoiceXml.MaxBytes)
        {
            return (null, Unreadable(EInvoiceErrors.TooLarge, $"The file has {content.Length} bytes; at most {EInvoiceXml.MaxBytes} are read."));
        }

        if (Detect(content.Span, formats) is { } format)
        {
            return (format.Code, format.Parse(content));
        }

        // XML that no format recognizes because its DTD stops the root from being read is reported as such.
        return EInvoiceXml.HasDtd(content.Span) && IsDtdRefusal(content.Span)
            ? (null, Unreadable(EInvoiceErrors.XmlDtd, "The file has a document type declaration (DTD) or entities, which are never read."))
            : (null, Unreadable(EInvoiceErrors.UnknownFormat, "No installed e-invoice format recognizes the file."));
    }

    private static bool IsDtdRefusal(ReadOnlySpan<byte> content)
    {
        try
        {
            _ = EInvoiceXml.Load(content);
            return false;
        }
        catch (EInvoiceParseException e)
        {
            return e.Code == EInvoiceErrors.XmlDtd;
        }
    }

    private static EInvoiceParseResult Unreadable(string code, string message) => new(null, [new EInvoiceProblem(code, message)]);
}

/// <summary>A received document could not be read.</summary>
public sealed class EInvoiceParseException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoiceParseException()
    {
        Code = EInvoiceErrors.NotXml;
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoiceParseException(string message)
        : base(message)
    {
        Code = EInvoiceErrors.NotXml;
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoiceParseException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = EInvoiceErrors.NotXml;
    }

    /// <summary>Creates the exception with a code.</summary>
    /// <param name="code">One of <see cref="EInvoiceErrors"/>.</param>
    /// <param name="message">The message.</param>
    public EInvoiceParseException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    /// <summary>The problem's code.</summary>
    public string Code { get; }
}

/// <summary>A vendor as the matcher sees it: identifiers only, never the name.</summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="RegistrationNumber">Its registration number, or null.</param>
/// <param name="VatNumber">Its VAT number, or null.</param>
public sealed record VendorCandidate(Guid VendorId, string? RegistrationNumber, string? VatNumber);

/// <summary>Matches the seller of a received e-invoice to a vendor (spec N40). Pure.</summary>
public static class VendorMatcher
{
    /// <summary>
    /// The one vendor whose registration number equals the seller's, else the one whose VAT number does (compared
    /// without spaces, dots and dashes, case-insensitively); null when none or more than one match. Names never match.
    /// </summary>
    /// <param name="seller">The seller.</param>
    /// <param name="vendors">The company's vendors.</param>
    public static Guid? Match(EInvoiceParty seller, IEnumerable<VendorCandidate> vendors)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(vendors);
        var candidates = vendors.ToArray();
        if (Normalize(seller.RegistrationNumber) is { } registration)
        {
            var byRegistration = candidates.Where(v => Normalize(v.RegistrationNumber) == registration).Take(2).ToArray();
            if (byRegistration.Length > 0)
            {
                return byRegistration.Length == 1 ? byRegistration[0].VendorId : null;
            }
        }

        if (Normalize(seller.VatNumber) is { } vat)
        {
            var byVat = candidates.Where(v => Normalize(v.VatNumber) == vat).Take(2).ToArray();
            return byVat.Length == 1 ? byVat[0].VendorId : null;
        }

        return null;
    }

    /// <summary>
    /// True when the vendor identifies the seller: no identifier both have differs, and at least one is equal (a received
    /// vendor match, a conversion without an assigned vendor).
    /// </summary>
    /// <param name="seller">The seller.</param>
    /// <param name="vendor">The vendor.</param>
    public static bool Agrees(EInvoiceParty seller, VendorCandidate vendor)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(vendor);
        return !Contradicts(seller, vendor)
            && (Same(seller.RegistrationNumber, vendor.RegistrationNumber) || Same(seller.VatNumber, vendor.VatNumber));
    }

    /// <summary>True when an identifier both the vendor and the seller have differs (a person assigning a vendor, spec N49).</summary>
    /// <param name="seller">The seller.</param>
    /// <param name="vendor">The vendor.</param>
    public static bool Contradicts(EInvoiceParty seller, VendorCandidate vendor)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(vendor);
        return Differ(seller.RegistrationNumber, vendor.RegistrationNumber) || Differ(seller.VatNumber, vendor.VatNumber);
    }

    /// <summary>An identifier without spaces, dots and dashes, in upper case; null when nothing is left.</summary>
    /// <param name="identifier">The identifier.</param>
    public static string? Normalize(string? identifier)
    {
        if (identifier is null)
        {
            return null;
        }

        var kept = new string([.. identifier.Where(c => !char.IsWhiteSpace(c) && c != '.' && c != '-')]).ToUpperInvariant();
        return kept.Length == 0 ? null : kept;
    }

    private static bool Same(string? a, string? b) => Normalize(a) is { } x && Normalize(b) is { } y && x == y;

    private static bool Differ(string? a, string? b) => Normalize(a) is { } x && Normalize(b) is { } y && x != y;
}
