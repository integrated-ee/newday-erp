using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian EU sales list VD (<em>ühendusesisese käibe aruanne</em>, KMS §27¹) as a return definition (spec
/// vat-returns-web §3): per buyer VAT number, the intra-Community supplies of goods, triangular transactions and services
/// of the month. Monthly from July 2025, due on the 20th of the next month, and only for a month with something to list
/// (nil returns are not required, spec open question 3). The triangular box and column have no rule yet (open question
/// 4); credit memos count negative in their own month, as in KMD (open question 5).
/// </summary>
public static class VdReturn
{
    /// <summary>The return code.</summary>
    public const string Code = "VD";

    /// <summary>The per-party annex of buyers.</summary>
    public const string BuyersAnnex = "VD-BUYERS";

    /// <summary>The goods box and column.</summary>
    public const string Goods = "GOODS";

    /// <summary>The triangular transactions box and column.</summary>
    public const string Triangular = "TRIANGULAR";

    /// <summary>The services box and column.</summary>
    public const string Services = "SERVICES";

    /// <summary>The first period of VD (as KMD4): the form has not changed since 2021 (spec vat-returns-history decision 9).</summary>
    public static readonly DateOnly ValidFrom = new(2024, 1, 1);

    /// <summary>The definition.</summary>
    public static TaxReturnDefinition Definition { get; } = Build();

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static TaxReturnLineRule SalesOf(string category) => new(TaxDirection.Sales, TaxReturnMeasure.Base, Categories: [category]);

    private static TaxReturnDefinition Build()
    {
        var goods = Labels("Intra-Community supply of goods", "Kauba ühendusesisene käive");
        var triangular = Labels("Triangular transactions", "Kolmnurktehingud");
        var services = Labels("Services supplied to taxable persons of other member states", "Teise liikmesriigi maksukohustuslasele osutatud teenused");
        TaxReturnLineRule[] goodsRules = [SalesOf(EstonianTaxCategories.EuGoods)];
        TaxReturnLineRule[] servicesRules = [SalesOf(EstonianTaxCategories.EuServices)];
        return new TaxReturnDefinition(
            Code,
            Labels("EU sales list (VD)", "Ühendusesisese käibe aruanne (VD)"),
            1,
            ValidFrom,
            VdXmlFormat.FormatCode,
            [
                new TaxReturnBox(Goods, goods, goodsRules),
                new TaxReturnBox(Triangular, triangular),
                new TaxReturnBox(Services, services, servicesRules),
            ],
            [
                new TaxReturnAnnexDefinition(
                    BuyersAnnex,
                    Labels("Buyers", "Ostjad"),
                    TaxDirection.Sales,
                    [.. goodsRules, .. servicesRules],
                    0m,
                    null,
                    RowPerRate: false,
                    null,
                    TaxReturnAnnexGrouping.PerParty,
                    [
                        new TaxReturnAnnexColumn(Goods, goods, goodsRules),
                        new TaxReturnAnnexColumn(Triangular, triangular, []),
                        new TaxReturnAnnexColumn(Services, services, servicesRules),
                    ]),
            ],
            new TaxReturnDueRule(1, 20),
            NilReturnRequired: false);
    }
}

/// <summary>
/// Writes a VD return as XML (provisional format <c>vd-xml</c>, spec vat-returns-web open question 1: EMTA's VD upload
/// format is not checked yet; only this class and its tests change when it is): root <c>vdDeclaration</c> without a
/// namespace; <c>taxPayerRegCode</c>, <c>year</c>, <c>month</c>, then one <c>salesLine</c> per buyer row with
/// <c>buyerVatNumber</c> and <c>goodsSum</c>, <c>triangularSum</c>, <c>servicesSum</c> (each only when not zero, two
/// decimals); UTF-8 without BOM, LF, two-space indentation, as KMD6.
/// </summary>
public sealed class VdXmlFormat : ITaxReturnFormat
{
    /// <summary>The format code.</summary>
    public const string FormatCode = "vd-xml";

    /// <summary>The root element.</summary>
    public const string Root = "vdDeclaration";

    private static readonly (string Column, string Element)[] Sums =
    [
        (VdReturn.Goods, "goodsSum"),
        (VdReturn.Triangular, "triangularSum"),
        (VdReturn.Services, "servicesSum"),
    ];

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <summary>True when <paramref name="vatNumber"/> (normalized) starts with two letters that are not <paramref name="ownCountry"/>.</summary>
    private static bool OtherMemberState(string vatNumber, string ownCountry) =>
        vatNumber.Length > 2 && char.IsAsciiLetterUpper(vatNumber[0]) && char.IsAsciiLetterUpper(vatNumber[1])
        && !string.Equals(vatNumber[..2], ownCountry, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public TaxReturnFormatResult Write(TaxReturnFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Filer.RegistrationNumber is not { } registration || string.IsNullOrWhiteSpace(registration))
        {
            return new TaxReturnFormatResult(null, [new TypedError(
                EstonianVatReturnErrors.RegistrationCodeRequired,
                "The VD names the company by its registration code (taxPayerRegCode), and the company details have none.",
                rule: "tax-payer-code",
                suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(SetCompanyDetails))!, "Set the registration number in the company details."))]);
        }

        var taxReturn = input.Return;
        var rows = taxReturn.Annexes.FirstOrDefault(a => a.Code == VdReturn.BuyersAnnex)?.PartyRows ?? [];
        if (rows.FirstOrDefault(r => r.VatNumber is null) is { } unnamed)
        {
            var document = unnamed.Amounts.SelectMany(a => a.Sources).FirstOrDefault()?.DocumentNo;
            return new TaxReturnFormatResult(null, [new TypedError(
                EstonianVatReturnErrors.VdBuyerVatNumberRequired,
                $"The EU sales list needs the buyer's VAT number (document {document}).",
                "annexes",
                "buyer-vat-number",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateCustomer))!, "Add the customer's VAT number, then correct the document."),
                ErrorArgs.Of(("documentNo", document)))]);
        }

        // A buyer is a taxable person of another member state: a two-letter prefix, not the company's own country.
        if (rows.FirstOrDefault(r => !OtherMemberState(r.VatNumber!, input.Filer.Country)) is { } domestic)
        {
            var document = domestic.Amounts.SelectMany(a => a.Sources).FirstOrDefault()?.DocumentNo;
            return new TaxReturnFormatResult(null, [new TypedError(
                EstonianVatReturnErrors.VdBuyerVatNumberInvalid,
                $"The EU sales list needs a VAT number of another member state, with its country prefix; {domestic.VatNumber} is not one (document {document}).",
                "annexes",
                "buyer-vat-number",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateCustomer))!, "Correct the customer's VAT number, then correct the document."),
                ErrorArgs.Of(("vatNumber", domestic.VatNumber), ("documentNo", document)))]);
        }

        registration = registration.Trim();
        var xml = new TaxXml();
        xml.Line(0, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Open(0, Root);
        xml.Element(1, "taxPayerRegCode", registration);
        xml.Element(1, "year", taxReturn.Start.Year.ToString(CultureInfo.InvariantCulture));
        xml.Element(1, "month", taxReturn.Start.Month.ToString(CultureInfo.InvariantCulture));
        foreach (var row in rows)
        {
            xml.Open(1, "salesLine");
            xml.Element(2, "buyerVatNumber", row.VatNumber!);
            foreach (var (column, element) in Sums)
            {
                if (row.Amounts.FirstOrDefault(a => a.Column == column) is { } amount && amount.Amount != 0m)
                {
                    xml.Element(2, element, amount.Amount.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }

            xml.Close(1, "salesLine");
        }

        xml.Close(0, Root);
        var name = string.Create(CultureInfo.InvariantCulture, $"VD-{registration}-{taxReturn.Start:yyyy-MM}.xml");
        return new TaxReturnFormatResult(TaxReturnFile.Of(name, "application/xml", xml.ToString()), []);
    }
}
