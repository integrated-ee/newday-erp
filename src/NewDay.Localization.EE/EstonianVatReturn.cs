using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.TaxReturns;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian VAT return KMD with its annex KMD INF (parts A and B) as a return definition (spec
/// slice-3/tax-returns §5): the 28 rows of the form with English and Estonian labels, the box rules over the pack's
/// categories, and the annexes INF-A and INF-B. Offered through <see cref="TaxReturnSlots.Definitions"/> to a company
/// whose country is EE. Periods are calendar months: KMD4 in 2024, KMD5 in January–June 2025 and KMD6 from July 2025,
/// three versions of one return (spec vat-returns-history decisions 1 and 5).
/// </summary>
public static partial class KmdReturn
{
    /// <summary>The return code.</summary>
    public const string Code = "KMD";

    /// <summary>The annex of sales invoices (KMD INF A).</summary>
    public const string SalesAnnex = "INF-A";

    /// <summary>The annex of purchase invoices (KMD INF B).</summary>
    public const string PurchasesAnnex = "INF-B";

    /// <summary>The channel code of the tax authority's electronic channel (only its local fake exists in this slice).</summary>
    public const string ChannelCode = "emta";

    /// <summary>The INF code of a document with lines at two or more rates or with lines the annex does not cover.</summary>
    public const string MixedDocumentCode = "03";

    /// <summary>The first period of KMD: of its first version, KMD4 (spec vat-returns-history decision 10).</summary>
    public static readonly DateOnly ValidFrom = new(2024, 1, 1);

    /// <summary>The first period of KMD5 (decision 6).</summary>
    public static readonly DateOnly Kmd5From = new(2025, 1, 1);

    /// <summary>The first period of KMD6 (decision 6); also the EE pack's legacy first period of KMD and VD (decision 14).</summary>
    public static readonly DateOnly Kmd6From = new(2025, 7, 1);

    // The definitions are built from the dates above: they stay in this file, after them (static fields of a partial
    // class initialize in an order the compiler does not fix across files).

    /// <summary>KMD6, periods from 07.2025: the 28 rows of the form.</summary>
    public static TaxReturnDefinition Definition { get; } = Build();

    /// <summary>KMD4, periods 01.2024–12.2024 (decision 5): 26 rows, format <c>kmd4</c>.</summary>
    public static TaxReturnDefinition Kmd4Definition { get; } = Earlier(Kmd4Format.FormatCode, ValidFrom, withThirteen: false);

    /// <summary>KMD5, periods 01.2025–06.2025 (decision 5): 27 rows, format <c>kmd5</c>.</summary>
    public static TaxReturnDefinition Kmd5Definition { get; } = Earlier(Kmd5Format.FormatCode, Kmd5From, withThirteen: true);

    /// <summary>The three KMD versions, oldest first: KMD4, KMD5, KMD6 (<see cref="Definition"/>).</summary>
    public static IReadOnlyList<TaxReturnDefinition> Definitions { get; } = [Kmd4Definition, Kmd5Definition, Definition];

    /// <summary>
    /// KMD4 or KMD5 (decision 5): KMD6's rows, rules, labels, annexes and due rule, with the rate rows of its form: row 1
    /// at 22 % (KMD6's 1² rules), 1¹ at 20 %, 2 at 9 %, 2¹ at 5 % and, for KMD5, 2² at 13 % after 2¹; no 24 % row; box 4
    /// the VAT of those rows.
    /// </summary>
    private static TaxReturnDefinition Earlier(string format, DateOnly validFrom, bool withThirteen)
    {
        var kmd6 = Definition;
        TaxReturnBox Box(string code) => kmd6.Boxes.First(b => b.Code == code);
        var rates = new List<TaxReturnBox>
        {
            AtRate("1", 22m, "Supplies and transactions taxable at 22%", "22% määraga maksustatavad toimingud ja tehingud"),
            Box("1^1"),
            Box("2"),
            Box("2^1"),
        };
        List<TaxReturnTerm> vat = [new("1", 0.22m), new("1^1", 0.20m), new("2", 0.09m), new("2^1", 0.05m)];
        if (withThirteen)
        {
            rates.Add(Box("2^2"));
            vat.Add(new("2^2", 0.13m));
        }

        string[] rateRows = ["1", "1^1", "1^2", "2", "2^1", "2^2"];
        var rest = kmd6.Boxes
            .Where(b => !rateRows.Contains(b.Code, StringComparer.Ordinal))
            .Select(b => b.Code == "4" ? b with { Formula = vat } : b);
        return kmd6 with { ValidFrom = validFrom, Format = format, Boxes = [.. rates, .. rest] };
    }

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static TaxReturnLineRule SalesBase(params TaxTreatment[] treatments) => new(TaxDirection.Sales, TaxReturnMeasure.Base, treatments);

    private static TaxReturnLineRule SalesOf(params string[] categories) => new(TaxDirection.Sales, TaxReturnMeasure.Base, Categories: categories);

    /// <summary>Box 1, 1¹, 1², 2, 2¹, 2²: normal sales and reverse-charged purchases (self-assessed) at one rate.</summary>
    private static TaxReturnBox AtRate(string code, decimal rate, string en, string et) => new(
        code,
        Labels(en, et),
        [
            new TaxReturnLineRule(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: rate),
            new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, [TaxTreatment.ReverseCharge], Rate: rate),
        ]);

    private static TaxReturnBox Empty(string code, string en, string et) => new(code, Labels(en, et));

    private static TaxReturnDefinition Build()
    {
        TaxReturnTerm[] balance = [new("4", 1m), new("10", 1m), new("5", -1m), new("11", -1m)];
        return new TaxReturnDefinition(
            Code,
            Labels("VAT return (KMD) with annex INF", "Käibedeklaratsioon (KMD) koos lisaga INF"),
            1,
            Kmd6From,
            Kmd6Format.FormatCode,
            [
                AtRate("1", 24m, "Supplies and transactions taxable at 24%", "24% määraga maksustatavad toimingud ja tehingud"),
                AtRate("1^1", 20m, "Supplies and transactions taxable at 20%", "20% määraga maksustatavad toimingud ja tehingud"),
                AtRate("1^2", 22m, "Supplies and transactions taxable at 22%", "22% määraga maksustatavad toimingud ja tehingud"),
                AtRate("2", 9m, "Supplies and transactions taxable at 9%", "9% määraga maksustatavad toimingud ja tehingud"),
                AtRate("2^1", 5m, "Supplies and transactions taxable at 5%", "5% määraga maksustatavad toimingud ja tehingud"),
                AtRate("2^2", 13m, "Supplies and transactions taxable at 13%", "13% määraga maksustatavad toimingud ja tehingud"),
                new("3", Labels("Supplies and transactions taxable at 0%, including", "0% määraga maksustatavad toimingud ja tehingud, sh"),
                    [SalesBase(TaxTreatment.ZeroRated, TaxTreatment.ReverseCharge, TaxTreatment.OutsideScope)]),
                new("3.1", Labels(
                        "Intra-Community supply of goods and services supplied to taxable persons of another member state, including",
                        "Kauba ühendusesisene käive ja teise liikmesriigi maksukohustuslasele osutatud teenuste käive kokku, sh"),
                    [SalesOf(EstonianTaxCategories.EuGoods, EstonianTaxCategories.EuServices)]),
                new("3.1.1", Labels("Intra-Community supply of goods", "Kauba ühendusesisene käive"), [SalesOf(EstonianTaxCategories.EuGoods)]),
                new("3.2", Labels("Exportation of goods, including", "Kauba eksport, sh"), [SalesOf(EstonianTaxCategories.Export)]),
                Empty("3.2.1", "Sale to passengers with return of VAT", "Käibemaksutagastusega müük reisijale"),
                new("4", Labels("Value added tax total", "Käibemaks kokku"),
                    Formula: [new("1", 0.24m), new("1^1", 0.20m), new("1^2", 0.22m), new("2", 0.09m), new("2^1", 0.05m), new("2^2", 0.13m)]),
                Empty("4^1", "VAT payable on importation", "Impordilt tasumisele kuuluv käibemaks"),
                new("5", Labels("Total amount of input VAT deductible by law, including", "Kokku sisendkäibemaksusumma, mis on seadusega lubatud maha arvata, sh"),
                    [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.Normal, TaxTreatment.ReverseCharge])]),
                Empty("5.1", "VAT paid or payable on importation", "Impordilt tasutud või tasumisele kuuluv käibemaks"),
                Empty("5.2", "VAT paid or payable on acquisition of fixed assets", "Põhivara soetamiselt tasutud või tasumisele kuuluv käibemaks"),
                Empty("5.3", "VAT on cars used wholly for business and on goods and services for them", "Ettevõtluses (100%) kasutatava sõiduauto ja selle tarbeks soetatud kauba ja teenuse käibemaks"),
                Empty("5.4", "VAT on cars used partly for business and on goods and services for them", "Osaliselt ettevõtluses kasutatava sõiduauto ja selle tarbeks soetatud kauba ja teenuse käibemaks"),
                new("6", Labels(
                        "Intra-Community acquisitions of goods and services received from taxable persons of another member state, including",
                        "Kauba ühendusesisene soetamine ja teise liikmesriigi maksukohustuslaselt saadud teenused kokku, sh"),
                    [
                        new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, Categories: [EstonianTaxCategories.ReverseChargeEuGoods]),
                        new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, Categories: [EstonianTaxCategories.ReverseChargePurchase], PartyTreatments: [PartyVatTreatment.Eu]),
                    ]),
                new("6.1", Labels("Intra-Community acquisition of goods", "Kauba ühendusesisene soetamine"),
                    [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, Categories: [EstonianTaxCategories.ReverseChargeEuGoods])]),
                new("7", Labels(
                        "Acquisition of other goods and services subject to VAT, including",
                        "Muu kauba soetamine ja teenuse saamine, mida maksustatakse käibemaksuga, sh"),
                    [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, Categories: [EstonianTaxCategories.ReverseChargePurchase], ExceptPartyTreatments: [PartyVatTreatment.Eu])]),
                Empty("7.1", "Acquisition of immovables, metal waste, precious metals and metal products taxed under a special arrangement (§ 41¹)",
                    "Erikorra alusel maksustatava kinnisasja, metallijäätmete, väärismetalli ja metalltoodete soetamine (KMS § 41¹)"),
                new("8", Labels("Supply exempt from tax", "Maksuvaba käive"), [SalesBase(TaxTreatment.Exempt)]),
                Empty("9", "Supply of immovables, metal waste, precious metals and metal products taxed under a special arrangement (§ 41¹)",
                    "Erikorra alusel maksustatava kinnisasja, metallijäätmete, väärismetalli ja metalltoodete käive (KMS § 41¹)"),
                Empty("10", "Adjustments (+)", "Täpsustused (+)"),
                Empty("11", "Adjustments (−)", "Täpsustused (−)"),
                new("12", Labels("VAT payable (4 + 10 − 5 − 11)", "Tasumisele kuuluv käibemaks (lahter 4 + lahter 10 − lahter 5 − lahter 11)"),
                    Formula: balance, Clamp: TaxReturnClamp.PositivePart),
                new("13", Labels("Overpaid VAT (4 + 10 − 5 − 11)", "Enammakstud käibemaks (lahter 4 + lahter 10 − lahter 5 − lahter 11)"),
                    Formula: balance, Clamp: TaxReturnClamp.NegativePart),
            ],
            [
                new TaxReturnAnnexDefinition(
                    SalesAnnex,
                    Labels("KMD INF part A: sales invoices", "KMD INF A-osa: väljastatud arved"),
                    TaxDirection.Sales,
                    [SalesBase(TaxTreatment.Normal)],
                    1000m,
                    "^[0-9]{8}$",
                    RowPerRate: true,
                    MixedDocumentCode,

                    // A party left out for want of a registry code is named in the preview and filing waits for the
                    // person's confirmation (spec issued-numbers-and-annex-warnings decision 8, IN43).
                    MissingIdentifier: TaxReturnMissingIdentifier.Confirm,
                    RegistrationForm: TaxReturnRegistrationForm.Compact,

                    // An invoice and its credit memo marked an internal correction were never issued to the buyer, so
                    // the buyer's INF B cannot match them (spec annex-internal-pairs decision 6, AP1).
                    InternalPairs: TaxReturnInternalPairs.Omit),
                new TaxReturnAnnexDefinition(
                    PurchasesAnnex,
                    Labels("KMD INF part B: purchase invoices", "KMD INF B-osa: saadud arved"),
                    TaxDirection.Purchase,
                    [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.Normal])],
                    1000m,
                    "^[0-9]{8}$",
                    RowPerRate: false,
                    null,
                    MissingIdentifier: TaxReturnMissingIdentifier.Confirm,
                    RegistrationForm: TaxReturnRegistrationForm.Compact,
                    InternalPairs: TaxReturnInternalPairs.Omit),
            ],
            new TaxReturnDueRule(1, 20));
    }
}

/// <summary>
/// Writes a KMD return with its INF annexes as the tax authority's XML, version KMD6 (spec K47–K52): root
/// <c>vatDeclaration</c> without a namespace, elements in the order of the official XSD, a box element only when its
/// amount is not zero, amounts with two decimals, UTF-8 without BOM, LF line ends, two-space indentation.
/// </summary>
public sealed class Kmd6Format : ITaxReturnFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "kmd6";

    /// <summary>The version element's value.</summary>
    public const string Version = "KMD6";

    /// <summary>
    /// The XML element of each box that has one, in the order of the XSD's <c>DeclarationBody</c> (read from
    /// vatdeclaration.xsd, which is not committed: spec open question 9). Boxes 4, 4¹, 12 and 13 have none: EMTA
    /// computes them. The XSD's <c>selfSupply20</c>, <c>selfSupply9</c>, <c>numberOfCars</c> and
    /// <c>numberOfCarsPartial</c> have no box in this slice.
    /// </summary>
    public static IReadOnlyList<(string Box, string Element)> BodyElements { get; } =
    [
        ("1", "transactions24"),
        ("1^2", "transactions22"),
        ("1^1", "transactions20"),
        ("2", "transactions9"),
        ("2^1", "transactions5"),
        ("2^2", "transactions13"),
        ("3", "transactionsZeroVat"),
        ("3.1", "euSupplyInclGoodsAndServicesZeroVat"),
        ("3.1.1", "euSupplyGoodsZeroVat"),
        ("3.2", "exportZeroVat"),
        ("3.2.1", "salePassengersWithReturnVat"),
        ("5", "inputVatTotal"),
        ("5.1", "importVat"),
        ("5.2", "fixedAssetsVat"),
        ("5.3", "carsVat"),
        ("5.4", "carsPartialVat"),
        ("6", "euAcquisitionsGoodsAndServicesTotal"),
        ("6.1", "euAcquisitionsGoods"),
        ("7", "acquisitionOtherGoodsAndServicesTotal"),
        ("7.1", "acquisitionImmovablesAndScrapMetalAndGold"),
        ("8", "supplyExemptFromTax"),
        ("9", "supplySpecialArrangements"),
        ("10", "adjustmentsPlus"),
        ("11", "adjustmentsMinus"),
    ];

    /// <summary>The rates INF A may carry in a KMD6 (decision 7).</summary>
    internal static IReadOnlyList<decimal> Rates { get; } = [24m, 22m, 20m, 13m, 9m, 5m];

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public TaxReturnFormatResult Write(TaxReturnFormatInput input) => KmdXml.Write(input, Version, BodyElements, Rates);
}

/// <summary>
/// The one KMD writer (spec vat-returns-history decision 6): root <c>vatDeclaration</c> without a namespace, elements in
/// the order of the official XSD, a box element only when its amount is not zero, amounts with two decimals, UTF-8
/// without BOM, LF line ends, two-space indentation. Only the version tag, the box-to-element map and the INF A rates
/// differ between KMD4, KMD5 and KMD6; an INF A row at a rate the version does not know writes no file (decision 7).
/// </summary>
internal static class KmdXml
{
    public static TaxReturnFormatResult Write(TaxReturnFormatInput input, string version, IReadOnlyList<(string Box, string Element)> bodyElements, IReadOnlyList<decimal> rates)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Filer.RegistrationNumber is not { } registration || string.IsNullOrWhiteSpace(registration))
        {
            return new TaxReturnFormatResult(null, [new TypedError(
                EstonianVatReturnErrors.RegistrationCodeRequired,
                "The KMD names the company by its registration code (taxPayerRegCode), and the company details have none.",
                rule: "tax-payer-code",
                suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(SetCompanyDetails))!, "Set the registration number in the company details."))]);
        }

        registration = registration.Trim();
        var taxReturn = input.Return;
        var amounts = taxReturn.Boxes.ToDictionary(b => b.Code, b => b.Amount, StringComparer.Ordinal);
        var sales = taxReturn.Annexes.FirstOrDefault(a => a.Code == KmdReturn.SalesAnnex)?.Rows ?? [];
        var purchases = taxReturn.Annexes.FirstOrDefault(a => a.Code == KmdReturn.PurchasesAnnex)?.Rows ?? [];

        var unknown = sales
            .Where(r => r.Rate is { } rate && !rates.Contains(rate))
            .Select(r => (Rate: r.Rate!.Value, r.DocumentNo))
            .Distinct()
            .Select(r =>
            {
                var rate = r.Rate.ToString("0.##", CultureInfo.InvariantCulture);
                return new TypedError(
                    EstonianVatReturnErrors.KmdRateNotInVersion,
                    $"The {version} VAT return has no rate {rate}% (document {r.DocumentNo}).",
                    "annexes",
                    "inf-tax-rate",
                    args: ErrorArgs.Of(("rate", rate), ("documentNo", r.DocumentNo), ("version", version)));
            })
            .ToArray();
        if (unknown.Length > 0)
        {
            return new TaxReturnFormatResult(null, unknown);
        }

        var xml = new TaxXml();
        xml.Line(0, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Open(0, "vatDeclaration");
        xml.Element(1, "taxPayerRegCode", registration);
        xml.Element(1, "year", taxReturn.Start.Year.ToString(CultureInfo.InvariantCulture));
        xml.Element(1, "month", taxReturn.Start.Month.ToString(CultureInfo.InvariantCulture));
        xml.Element(1, "declarationType", "1");
        xml.Element(1, "version", version);
        xml.Open(1, "declarationBody");
        // The XSD's flags say whether INF part A (B) has rows, each following only its own annex (spec open question 14).
        xml.Element(2, "noSales", Flag(sales.Count == 0));
        xml.Element(2, "noPurchases", Flag(purchases.Count == 0));
        xml.Element(2, "sumPerPartnerSales", Flag(false));
        xml.Element(2, "sumPerPartnerPurchases", Flag(false));
        foreach (var (box, element) in bodyElements)
        {
            if (amounts.GetValueOrDefault(box) is var amount && amount != 0m)
            {
                xml.Element(2, element, Amount(amount));
            }
        }

        xml.Close(1, "declarationBody");
        if (sales.Count > 0)
        {
            xml.Open(1, "salesAnnex");
            foreach (var row in sales)
            {
                xml.Open(2, "saleLine");
                xml.Element(3, "buyerRegCode", row.PartyRegistrationNumber ?? string.Empty);
                xml.Element(3, "buyerName", row.PartyName);
                xml.Element(3, "invoiceNumber", row.ListedNo);
                xml.Element(3, "invoiceDate", row.DocumentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                xml.Element(3, "invoiceSum", Amount(row.DocumentNet));
                xml.Element(3, "taxRate", (row.Rate ?? 0m).ToString("0.##", CultureInfo.InvariantCulture));
                xml.Element(3, "sumForRateInPeriod", Amount(row.Base));
                Comments(xml, row);
                xml.Close(2, "saleLine");
            }

            xml.Close(1, "salesAnnex");
        }

        if (purchases.Count > 0)
        {
            xml.Open(1, "purchasesAnnex");
            foreach (var row in purchases)
            {
                xml.Open(2, "purchaseLine");
                xml.Element(3, "sellerRegCode", row.PartyRegistrationNumber ?? string.Empty);
                xml.Element(3, "sellerName", row.PartyName);
                xml.Element(3, "invoiceNumber", row.ListedNo);
                xml.Element(3, "invoiceDate", row.DocumentDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                xml.Element(3, "invoiceSumVat", Amount(row.DocumentTotal));
                xml.Element(3, "vatInPeriod", Amount(row.Tax));
                Comments(xml, row);
                xml.Close(2, "purchaseLine");
            }

            xml.Close(1, "purchasesAnnex");
        }

        xml.Close(0, "vatDeclaration");
        var name = string.Create(CultureInfo.InvariantCulture, $"KMD-{registration}-{taxReturn.Start:yyyy-MM}.xml");
        return new TaxReturnFormatResult(TaxReturnFile.Of(name, "application/xml", xml.ToString()), []);
    }

    private static void Comments(TaxXml xml, TaxReturnAnnexRow row)
    {
        if (row.Codes.Count > 0)
        {
            xml.Element(3, "comments", string.Join(',', row.Codes));
        }
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
}

/// <summary>XML text with two-space indentation and LF line ends (KMD6 and VD); element text escaped, characters XML cannot carry left out.</summary>
internal sealed class TaxXml
{
    private readonly StringBuilder _text = new();

    public void Line(int depth, string text) => _text.Append(' ', depth * 2).Append(text).Append('\n');

    public void Open(int depth, string name) => Line(depth, "<" + name + ">");

    public void Close(int depth, string name) => Line(depth, "</" + name + ">");

    public void Element(int depth, string name, string value) => Line(depth, "<" + name + ">" + Escape(value) + "</" + name + ">");

    public override string ToString() => _text.ToString();

    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                text.Append(c).Append(value[++i]);
                continue;
            }

            _ = c switch
            {
                '&' => text.Append("&amp;"),
                '<' => text.Append("&lt;"),
                '>' => text.Append("&gt;"),
                _ when XmlConvert.IsXmlChar(c) => text.Append(c),
                _ => text,
            };
        }

        return text.ToString();
    }
}

/// <summary>
/// A local fake of the tax authority's filing channel (spec K54–K56, vat-returns-web VR26): checks that a file is a KMD
/// declaration (or, for VD, an EU sales list <c>vdDeclaration</c>) for the submission's company and period, a KMD in the
/// version the period needs, and answers like the authority would, without any network. Accepted filings get the
/// reference <c>LOCAL-</c> and the first 12 hex digits of the file hash. It remembers the answer it gave per submission
/// id for as long as the instance lives and answers <see cref="FindAsync"/> from that memory when both the submission id
/// and the file hash match (spec durable-filing-answer DF27); a restarted server's fake knows nothing.
/// </summary>
public sealed class LocalEmtaFilingChannel : ITaxFilingChannel
{
    private readonly ConcurrentDictionary<Guid, (string Hash, TaxFilingReceipt Receipt)> _answers = new();

    /// <inheritdoc />
    public string Code => KmdReturn.ChannelCode;

    /// <inheritdoc />
    public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        cancellationToken.ThrowIfCancellationRequested();
        var receipt = Check(submission);
        _answers[submission.SubmissionId] = (submission.File.Hash, receipt);
        return Task.FromResult(receipt);
    }

    /// <inheritdoc />
    public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(
            _answers.TryGetValue(submission.SubmissionId, out var known) && string.Equals(known.Hash, submission.File.Hash, StringComparison.Ordinal)
                ? TaxFilingLookup.Answered(known.Receipt)
                : TaxFilingLookup.Unknown);
    }

    private static TaxFilingReceipt Check(TaxFilingSubmission submission)
    {
        XElement root;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var text = new StringReader(submission.File.Content);
            using var reader = XmlReader.Create(text, settings);
            root = XDocument.Load(reader).Root ?? throw new XmlException("No root element.");
        }
        catch (XmlException)
        {
            return Rejected("not-a-declaration");
        }

        var vd = string.Equals(submission.ReturnCode, VdReturn.Code, StringComparison.Ordinal);
        if (root.Name != XName.Get(vd ? VdXmlFormat.Root : "vatDeclaration", string.Empty))
        {
            return Rejected("not-a-declaration");
        }

        var problems = new List<string>();
        if (!vd)
        {
            // The version, the rate elements and the INF A rates of the period's form (spec vat-returns-history decision 8).
            var (version, rates) = submission.PeriodStart < KmdReturn.Kmd5From ? (Kmd4Format.Version, Kmd4Format.Rates)
                : submission.PeriodStart < KmdReturn.Kmd6From ? (Kmd5Format.Version, Kmd5Format.Rates)
                : (Kmd6Format.Version, Kmd6Format.Rates);
            if ((string?)root.Element("version") != version || submission.PeriodStart < KmdReturn.ValidFrom)
            {
                problems.Add("version");
            }

            var body = root.Element("declarationBody");
            if ((submission.PeriodStart < KmdReturn.Kmd6From && body?.Element("transactions24") is not null)
                || (submission.PeriodStart < KmdReturn.Kmd5From && body?.Element("transactions13") is not null))
            {
                problems.Add("element");
            }

            var saleRates = root.Element("salesAnnex")?.Elements("saleLine").Select(l => (string?)l.Element("taxRate")) ?? [];
            if (saleRates.Any(r => !decimal.TryParse(r, NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) || !rates.Contains(rate)))
            {
                problems.Add("tax-rate");
            }
        }

        if ((string?)root.Element("taxPayerRegCode") is not { } code || code != submission.Filer.RegistrationNumber?.Trim())
        {
            problems.Add("tax-payer-code");
        }

        if ((string?)root.Element("year") != submission.PeriodStart.Year.ToString(CultureInfo.InvariantCulture)
            || (string?)root.Element("month") != submission.PeriodStart.Month.ToString(CultureInfo.InvariantCulture))
        {
            problems.Add("period");
        }

        if (problems.Count > 0)
        {
            return new TaxFilingReceipt(TaxFilingOutcome.Rejected, null, problems);
        }

        var hash = TaxReturnFile.HashOf(submission.File.Content);
        return new TaxFilingReceipt(TaxFilingOutcome.Accepted, "LOCAL-" + hash["sha256:".Length..][..12], []);
    }

    private static TaxFilingReceipt Rejected(string problem) => new(TaxFilingOutcome.Rejected, null, [problem]);
}

/// <summary>Error codes of the Estonian VAT return.</summary>
public static partial class EstonianVatReturnErrors
{
    /// <summary>The company has no registration number, which the KMD needs as <c>taxPayerRegCode</c> (rule <c>tax-payer-code</c>).</summary>
    [Text("en", "The company needs a registry code for the VAT return.")]
    [Text("et", "Käibedeklaratsiooni jaoks peab ettevõttel olema registrikood.")]
    [NextStep("en", "Set the registration number in the company details.")]
    [NextStep("et", "Lisa registrikood ettevõtte andmetesse.")]
    public const string RegistrationCodeRequired = "localization.ee.kmd-registration-code-required";

    /// <summary>
    /// A buyer row of the EU sales list VD has no VAT number (spec vat-returns-web VR24): field <c>annexes</c>, rule
    /// <c>buyer-vat-number</c>, args <c>documentNo</c> (the row's first document). No file is written.
    /// </summary>
    [Text("en", "The EU sales list needs the buyer's VAT number (document {documentNo}).")]
    [Text("et", "Ühendusesisese käibe aruanne vajab ostja KMKR numbrit (dokument {documentNo}).")]
    [NextStep("en", "Add the customer's VAT number, then correct the document.")]
    [NextStep("et", "Lisa kliendi KMKR number ja paranda dokument.")]
    public const string VdBuyerVatNumberRequired = "localization.ee.vd-buyer-vat-number-required";

    /// <summary>
    /// A buyer row of the EU sales list VD has a VAT number without a two-letter country prefix, or of the company's own
    /// country (review of #373): field <c>annexes</c>, rule <c>buyer-vat-number</c>, args <c>vatNumber</c>,
    /// <c>documentNo</c> (the row's first document). No file is written.
    /// </summary>
    [Text("en", "The EU sales list needs a VAT number of another member state, with its country prefix; {vatNumber} is not one (document {documentNo}).")]
    [Text("et", "Ühendusesisese käibe aruanne vajab teise liikmesriigi KMKR numbrit koos riigi eesliitega; {vatNumber} ei ole selline (dokument {documentNo}).")]
    [NextStep("en", "Correct the customer's VAT number, then correct the document.")]
    [NextStep("et", "Paranda kliendi KMKR number ja seejärel dokument.")]
    public const string VdBuyerVatNumberInvalid = "localization.ee.vd-buyer-vat-number-invalid";
}

/// <summary>
/// The Estonian providers of the tax return slots: KMD and the EU sales list VD for a company in Estonia, their KMD6 and
/// vd-xml formats (VD posts no settlement), the <c>emta</c> channel (electronic; only its local fake exists), the late
/// purchase invoice rule (KMS §31(9), spec K27–K29) and
/// the settlement of a filed KMD to the tax authority's prepayment account (spec slice-4/vat-settlement V9).
/// </summary>
internal static class EstonianVatReturnProviders
{
    /// <summary>
    /// KMD's settlement: authority 1350, rounding 4900, payable box 12 − box 13; the preview ties box 4 to the output VAT
    /// accounts 2410 and 2411 and box 5 to the input VAT account 1310 (spec vat-returns-web §4).
    /// </summary>
    private static readonly TaxSettlementSetup KmdSettlement = new(
        EstonianAccounts.TaxAuthority,
        EstonianAccounts.Rounding,
        [new TaxReturnTerm("12", 1m), new TaxReturnTerm("13", -1m)],
        [
            new TaxReconciliationRule(
                "output-vat",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Output VAT (box 4)", ["et"] = "Käibemaks (lahter 4)" },
                [new TaxReturnTerm("4", 1m)],
                [EstonianAccounts.VatPayable, EstonianAccounts.ReverseChargeVatPayable],
                -1m),
            new TaxReconciliationRule(
                "input-vat",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Input VAT (box 5)", ["et"] = "Sisendkäibemaks (lahter 5)" },
                [new TaxReturnTerm("5", 1m)],
                [EstonianAccounts.VatDeductible],
                1m),
        ]);

    public static void Register(IModuleBuilder builder) => builder
        .ViewKeywords(TaxReturnsModule.VatReturnsViewId, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["en"] = ["kmd", "vd", "eu sales list"],
            ["et"] = ["kmd", "vd", "ühendusesisene käive"],
        })
        .Provide(TaxReturnSlots.Definitions, new Definitions())
        .Provide(TaxReturnSlots.Format, new Formats())
        .Provide(TaxReturnSlots.Channels, new Channels())
        .Provide(TaxReturnSlots.Settlement, new Settlements())
        .Provide(TaxSlots.ReportingDate, new LatePurchaseInvoices())
        .Provide(TaxReturnSlots.LegacyFirstPeriod, new LegacyFirstPeriods())
        .Provide(TaxReturnSlots.PeriodWarnings, new KmdCorrectionDeadlineWarnings());

    private static bool InEstonia(string country) => string.Equals(country, EstonianLocalizationModule.PackCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The first period of KMD and VD for an Estonian company that recorded none (spec vat-returns-history decision 14):
    /// KMD6's, the first period New Day filed before the earlier versions existed.
    /// </summary>
    private sealed class LegacyFirstPeriods : IChainedProvider<TaxReturnLegacyFirstPeriodRequest, DateOnly?>
    {
        public DateOnly? Provide(TaxReturnLegacyFirstPeriodRequest request, DateOnly? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return InEstonia(request.Country) && request.ReturnCode is KmdReturn.Code or VdReturn.Code ? KmdReturn.Kmd6From : previous;
        }
    }

    private sealed class Settlements : IChainedProvider<TaxSettlementRequest, TaxSettlementSetup?>
    {
        public TaxSettlementSetup? Provide(TaxSettlementRequest request, TaxSettlementSetup? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return InEstonia(request.Country) && string.Equals(request.ReturnCode, KmdReturn.Code, StringComparison.Ordinal) ? KmdSettlement : previous;
        }
    }

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(previous);
            return InEstonia(request.Country) ? [.. previous, .. KmdReturn.Definitions, VdReturn.Definition] : previous;
        }
    }

    private sealed class Formats : IChainedProvider<TaxReturnFormatRequest, ITaxReturnFormat?>
    {
        public ITaxReturnFormat? Provide(TaxReturnFormatRequest request, ITaxReturnFormat? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.Code switch
            {
                Kmd4Format.FormatCode => new Kmd4Format(),
                Kmd5Format.FormatCode => new Kmd5Format(),
                Kmd6Format.FormatCode => new Kmd6Format(),
                VdXmlFormat.FormatCode => new VdXmlFormat(),
                _ => previous,
            };
        }
    }

    private sealed class Channels : IChainedProvider<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>>
    {
        public IReadOnlyList<TaxFilingChannelInfo> Provide(TaxFilingChannelRequest request, IReadOnlyList<TaxFilingChannelInfo> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(previous);
            return InEstonia(request.Country) ? [.. previous, new TaxFilingChannelInfo(KmdReturn.ChannelCode, true, [Kmd4Format.FormatCode, Kmd5Format.FormatCode, Kmd6Format.FormatCode, VdXmlFormat.FormatCode])] : previous;
        }
    }

    /// <summary>
    /// A purchase invoice line whose tax point falls in a KMD period that is filed is reported in the period of its
    /// posting date, when that period is not filed (KMS §31(9): input VAT is deducted when the invoice arrives; spec
    /// K27, K27e, open question 2). Zero-rated, exempt and outside-scope lines move too: they change no KMD box or INF
    /// row, so keeping them would only raise a false amendment. When both periods are filed the line keeps its tax
    /// point and the posting raises an amendment of the earlier period (K28). A reverse-charge line never moves: its
    /// self-assessed VAT is due at the §11 tax point whether or not the invoice has arrived, so a late one raises an
    /// amendment of its filed period (K27a–K27d; #194 item 84, 81c). A line whose category is not found keeps its tax
    /// point. Credit memo lines keep their own dates (§29(7), K29). A KMD period before the company's effective first
    /// period counts as filed (spec vat-returns-history decision 16): a line dated there moves to an open posting month
    /// and otherwise keeps its tax point.
    /// </summary>
    private sealed class LatePurchaseInvoices : IChainedProvider<TaxReportingDateRequest, DateOnly>
    {
        public DateOnly Provide(TaxReportingDateRequest request, DateOnly previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (request.Direction != TaxDirection.Purchase || request.CreditMemo || request.Facts.PostingDate is not { } posted
                || Month(posted) <= Month(previous))
            {
                return previous;
            }

            if (!Moves(request.Company, request.Category, reads))
            {
                return previous;
            }

            return Filed(request.Company, previous, reads) && !Filed(request.Company, posted, reads) ? posted : previous;
        }

        /// <summary>
        /// True when the line may move: its category is known and not reverse charge. The request carries only the
        /// category code, so the treatment is read from the category.
        /// </summary>
        private static bool Moves(CompanyId company, string category, IReadContext reads) =>
            reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, category)) is { } state
            && state.Treatment != TaxTreatment.ReverseCharge;

        private static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);

        /// <summary>
        /// True when the KMD period of <paramref name="date"/> is filed, or is before the company's first KMD period
        /// (filed elsewhere, spec vat-returns-history decision 16).
        /// </summary>
        private static bool Filed(CompanyId company, DateOnly date, IReadContext reads) =>
            TaxReturnVersions.PeriodOf(reads, company, KmdReturn.Code, date) is not { } period
            || period.Start < TaxReturnStarts.Effective(reads, company, KmdReturn.Code)
            || reads.Provide(TaxReturnSlots.PeriodStatus, new TaxPeriodStatusRequest(company, KmdReturn.Code, period.Start)) != TaxPeriodStatus.Open;
    }
}
