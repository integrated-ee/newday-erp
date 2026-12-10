using NewDay.Modules.TaxReturns;

namespace NewDay.Localization.EE;

// The KMD versions before KMD6 (spec docs/specs/vat-returns-history.md decisions 5–7): their XML formats, written by
// the one KMD writer (KmdXml), and the rate error of decision 7. The definitions are in EstonianVatReturn.cs, next to
// KMD6's, which they are built from.

/// <summary>The KMD4 XML (decision 6): the KMD6 writer with version <c>KMD4</c> and the 2024 rows' element map.</summary>
public sealed class Kmd4Format : ITaxReturnFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "kmd4";

    /// <summary>The <c>version</c> element's text.</summary>
    public const string Version = "KMD4";

    /// <summary>Box → body element, in the XSD's order.</summary>
    public static IReadOnlyList<(string Box, string Element)> BodyElements { get; } =
    [
        ("1", "transactions22"),
        ("1^1", "transactions20"),
        ("2", "transactions9"),
        ("2^1", "transactions5"),
        .. Kmd6Format.BodyElements.SkipWhile(e => e.Box != "3"),
    ];

    /// <summary>The rates INF A may carry in a KMD4 (decision 7).</summary>
    internal static IReadOnlyList<decimal> Rates { get; } = [22m, 20m, 9m, 5m];

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public TaxReturnFormatResult Write(TaxReturnFormatInput input) => KmdXml.Write(input, Version, BodyElements, Rates);
}

/// <summary>The KMD5 XML (decision 6): the KMD6 writer with version <c>KMD5</c> and the 01–06.2025 rows' element map.</summary>
public sealed class Kmd5Format : ITaxReturnFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "kmd5";

    /// <summary>The <c>version</c> element's text.</summary>
    public const string Version = "KMD5";

    /// <summary>Box → body element, in the XSD's order.</summary>
    public static IReadOnlyList<(string Box, string Element)> BodyElements { get; } =
    [
        ("1", "transactions22"),
        ("1^1", "transactions20"),
        ("2", "transactions9"),
        ("2^1", "transactions5"),
        ("2^2", "transactions13"),
        .. Kmd6Format.BodyElements.SkipWhile(e => e.Box != "3"),
    ];

    /// <summary>The rates INF A may carry in a KMD5 (decision 7).</summary>
    internal static IReadOnlyList<decimal> Rates { get; } = [22m, 20m, 13m, 9m, 5m];

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public TaxReturnFormatResult Write(TaxReturnFormatInput input) => KmdXml.Write(input, Version, BodyElements, Rates);
}

public static partial class EstonianVatReturnErrors
{
    /// <summary>
    /// An INF A row has a rate the KMD version does not know (decision 7, EMTA INFA5): field <c>annexes</c>, rule
    /// <c>inf-tax-rate</c>, args <c>rate</c>, <c>documentNo</c>, <c>version</c>. No file is written.
    /// </summary>
    [NewDay.Kernel.Text("en", "The {version} VAT return has no rate {rate}% (document {documentNo}).")]
    [NewDay.Kernel.Text("et", "{version} käibedeklaratsioonis pole määra {rate}% (dokument {documentNo}).")]
    [NewDay.Kernel.NextStep("en", "Check the dated rates of the document's tax category, then correct the document.")]
    [NewDay.Kernel.NextStep("et", "Kontrolli dokumendi maksukategooria kehtivusajaga määrasid ja paranda dokument.")]
    public const string KmdRateNotInVersion = "localization.ee.kmd-rate-not-in-version";
}
