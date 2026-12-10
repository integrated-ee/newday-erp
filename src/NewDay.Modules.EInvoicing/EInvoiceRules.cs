using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>The EN 16931 business rules this slice checks (spec §3). Pure.</summary>
public static partial class EInvoiceRules
{
    /// <summary>
    /// Every broken rule, as <see cref="EInvoiceErrors.BusinessRule"/> errors with the rule id (e.g. <c>BR-CO-15</c>) and the
    /// path in the model (e.g. <c>invoice.totals.taxInclusive</c>); empty when none is broken.
    /// </summary>
    /// <param name="invoice">The model.</param>
    public static IReadOnlyList<TypedError> Check(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var errors = new List<TypedError>();
        void Broken(string rule, string field, string message, SuggestedCommand? suggestion) =>
            errors.Add(new TypedError(EInvoiceErrors.BusinessRule, rule + ": " + message, field, rule, suggestion));

        if (string.IsNullOrWhiteSpace(invoice.Number))
        {
            Broken("BR-02", "invoice.number", "An invoice needs a number.", null);
        }

        if (invoice.Currency is null || !CurrencyCode().IsMatch(invoice.Currency))
        {
            Broken("BR-05", "invoice.currency", "The currency (BT-5) is not three capital letters (ISO 4217).", null);
        }

        CheckParty(invoice.Seller, "seller", "BR-06", "BR-08", "BR-09", Broken);
        CheckParty(invoice.Buyer, "buyer", "BR-07", "BR-10", "BR-11", Broken);
        CheckLines(invoice.Lines, Broken);
        CheckCodes(invoice, Broken);

        if (invoice.Seller.VatNumber is { } sellerVat && !HasCountryPrefix(sellerVat))
        {
            Broken("BR-CO-09", "invoice.seller.vatNumber", "The seller's VAT number (BT-31) does not start with a two-letter country prefix.", null);
        }

        if (invoice.Buyer.VatNumber is { } buyerVat && !HasCountryPrefix(buyerVat))
        {
            Broken("BR-CO-09", "invoice.buyer.vatNumber", "The buyer's VAT number (BT-48) does not start with a two-letter country prefix.", null);
        }

        if (CheckRange(invoice, Broken))
        {
            try
            {
                CheckTotals(invoice, Broken);
                CheckBreakdown(invoice, Broken);
            }
            catch (OverflowException)
            {
                // Within the range no sum or product overflows; this is a last guard, never an exception to the caller.
                Broken(RangeRule, "invoice", "The amounts cannot be checked: they are too large.", null);
            }
        }

        // A credit note's amount due is owed to the buyer: the due date rule is the invoice's.
        if (invoice.Kind == EInvoiceKind.Invoice && invoice.Totals.Payable > 0m && invoice.DueDate is null)
        {
            Broken("BR-CO-25", "invoice.dueDate", "An amount due needs a due date.", null);
        }

        if (string.IsNullOrWhiteSpace(invoice.Seller.RegistrationNumber) && string.IsNullOrWhiteSpace(invoice.Seller.VatNumber))
        {
            Broken("BR-CO-26", "invoice.seller", "The seller needs a registration number or a VAT number.", null);
        }

        if (invoice.Lines.Any(l => l.Vat.Code == "S") && string.IsNullOrWhiteSpace(invoice.Seller.VatNumber))
        {
            Broken("BR-S-02", "invoice.seller.vatNumber", "Standard rated lines need the seller's VAT number.", null);
        }

        if (invoice.Lines.Any(l => l.Vat.Code == "AE") || invoice.VatBreakdown.Any(b => b.CategoryCode == "AE"))
        {
            if (string.IsNullOrWhiteSpace(invoice.Seller.VatNumber))
            {
                Broken("BR-AE-02", "invoice.seller.vatNumber", "A reverse charge invoice needs the seller's VAT number.", null);
            }

            if (string.IsNullOrWhiteSpace(invoice.Buyer.VatNumber) && string.IsNullOrWhiteSpace(invoice.Buyer.RegistrationNumber))
            {
                Broken("BR-AE-02", "invoice.buyer.vatNumber", "A reverse charge invoice needs the buyer's VAT number or registration number.", null);
            }
        }

        if (invoice.TaxCurrency is not null && invoice.Totals.TaxTotalInTaxCurrency is null)
        {
            Broken("BR-53", "invoice.totals.taxTotalInTaxCurrency", "With a VAT accounting currency (BT-6), the VAT total in it (BT-111) is required.", null);
        }

        CheckDecimals(invoice.Totals, Broken);
        return errors;
    }

    /// <summary>The largest amount, quantity or price the rules check: 10^15 (larger ones are refused, never computed with).</summary>
    public const decimal MaxAmount = 1_000_000_000_000_000m;

    /// <summary>The largest VAT rate in percent the rules check.</summary>
    public const decimal MaxRate = 1000m;

    /// <summary>The rule of an amount, quantity, price or rate out of range.</summary>
    public const string RangeRule = "AMOUNT-RANGE";

    /// <summary>The errors as problems to keep in an event or record (the suggestion is dropped).</summary>
    /// <param name="errors">The errors.</param>
    public static IReadOnlyList<EInvoiceProblem> AsProblems(IEnumerable<TypedError> errors) =>
        [.. errors.Select(e => new EInvoiceProblem(e.Code, e.Message, e.Field, e.Rule))];

    /// <summary>The decimals a value really has: trailing zeros do not count.</summary>
    /// <param name="value">The value.</param>
    internal static int Decimals(decimal value)
    {
        var scale = value.Scale;
        while (scale > 0 && decimal.Round(value, scale - 1) == value)
        {
            scale--;
        }

        return scale;
    }

    /// <summary>
    /// Every amount, quantity, price and rate within <see cref="MaxAmount"/> and <see cref="MaxRate"/>, so the sums and
    /// products of the other checks cannot overflow; false (with an error per value) when one is not.
    /// </summary>
    private static bool CheckRange(EInvoice invoice, Action<string, string, string, SuggestedCommand?> broken)
    {
        var fine = true;
        void Amount(decimal? value, string field)
        {
            if (value is { } v && Math.Abs(v) > MaxAmount)
            {
                fine = false;
                broken(RangeRule, field, "The value is larger than any invoice amount (10^15).", null);
            }
        }

        void Rate(decimal value, string field)
        {
            if (Math.Abs(value) > MaxRate)
            {
                fine = false;
                broken(RangeRule, field, "The VAT rate is out of range.", null);
            }
        }

        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            var line = invoice.Lines[i];
            var at = Path("invoice.lines", i);
            Amount(line.Quantity, at + ".quantity");
            Amount(line.NetPrice, at + ".netPrice");
            Amount(line.NetAmount, at + ".netAmount");
            Rate(line.Vat.Rate, at + ".vat.rate");
        }

        for (var i = 0; i < invoice.VatBreakdown.Count; i++)
        {
            var b = invoice.VatBreakdown[i];
            var at = Path("invoice.vatBreakdown", i);
            Amount(b.TaxableAmount, at + ".taxableAmount");
            Amount(b.TaxAmount, at + ".taxAmount");
            Rate(b.Rate, at + ".rate");
        }

        var t = invoice.Totals;
        Amount(t.LineNetTotal, "invoice.totals.lineNetTotal");
        Amount(t.AllowanceTotal, "invoice.totals.allowanceTotal");
        Amount(t.ChargeTotal, "invoice.totals.chargeTotal");
        Amount(t.TaxExclusive, "invoice.totals.taxExclusive");
        Amount(t.TaxTotal, "invoice.totals.taxTotal");
        Amount(t.TaxTotalInTaxCurrency, "invoice.totals.taxTotalInTaxCurrency");
        Amount(t.TaxInclusive, "invoice.totals.taxInclusive");
        Amount(t.Prepaid, "invoice.totals.prepaid");
        Amount(t.Rounding, "invoice.totals.rounding");
        Amount(t.Payable, "invoice.totals.payable");

        // Within the range a sum of at most this many values cannot overflow a decimal.
        if (invoice.Lines.Count + invoice.VatBreakdown.Count > 1_000_000)
        {
            fine = false;
            broken(RangeRule, "invoice.lines", "The invoice has too many lines to check.", null);
        }

        return fine;
    }

    private static void CheckParty(EInvoiceParty party, string role, string nameRule, string addressRule, string countryRule, Action<string, string, string, SuggestedCommand?> broken)
    {
        if (string.IsNullOrWhiteSpace(party.Name))
        {
            broken(nameRule, $"invoice.{role}.name", $"The {role} needs a name.", null);
        }

        if (party.Address is null)
        {
            // The seller's address comes from the company's document profile; the buyer's from the customer.
            broken(
                addressRule,
                $"invoice.{role}.address",
                $"The {role} needs a postal address.",
                role == "seller" ? new SuggestedCommand("company.set-details", "Give the company's address in its company details.") : null);
        }
        else if (party.Address.CountryCode is null || !CountryCode().IsMatch(party.Address.CountryCode))
        {
            broken(countryRule, $"invoice.{role}.address.countryCode", $"The {role}'s country code is not two capital letters (ISO 3166-1).", null);
        }
    }

    private static void CheckLines(IReadOnlyList<EInvoiceLine> lines, Action<string, string, string, SuggestedCommand?> broken)
    {
        if (lines.Count == 0)
        {
            broken("BR-16", "invoice.lines", "An invoice needs at least one line.", null);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var at = Path("invoice.lines", i);
            if (string.IsNullOrWhiteSpace(line.Id))
            {
                broken("BR-21", at + ".id", "A line needs an identifier.", null);
            }

            if (string.IsNullOrWhiteSpace(line.ItemName))
            {
                broken("BR-25", at + ".itemName", "A line needs an item name.", null);
            }

            if (line.NetPrice < 0m)
            {
                broken("BR-27", at + ".netPrice", "A line's net price cannot be negative.", null);
            }

            if (line.Vat.Code == "S")
            {
                if (line.Vat.Rate <= 0m)
                {
                    broken("BR-S-05", at + ".vat.rate", "A standard rated line needs a rate above 0.", null);
                }
            }
            else if (line.Vat.Rate != 0m)
            {
                broken($"BR-{RulePart(line.Vat.Code)}-05", at + ".vat.rate", "A line of this VAT category has the rate 0.", null);
            }

            if (Decimals(line.NetAmount) > 2)
            {
                broken("BR-DEC-23", at + ".netAmount", "A line's net amount has at most 2 decimals.", null);
            }
        }
    }

    private static void CheckTotals(EInvoice invoice, Action<string, string, string, SuggestedCommand?> broken)
    {
        var totals = invoice.Totals;
        var lineNet = invoice.Lines.Sum(l => l.NetAmount);
        if (totals.LineNetTotal != lineNet)
        {
            broken("BR-CO-10", "invoice.totals.lineNetTotal", "The line net total (BT-106) is not the sum of the line net amounts.", null);
        }

        if (totals.TaxExclusive != totals.LineNetTotal - totals.AllowanceTotal + totals.ChargeTotal)
        {
            broken("BR-CO-13", "invoice.totals.taxExclusive", "The total without VAT (BT-109) is not BT-106 - BT-107 + BT-108.", null);
        }

        var breakdownTax = invoice.VatBreakdown.Sum(b => b.TaxAmount);
        if (totals.TaxTotal != breakdownTax)
        {
            broken("BR-CO-14", "invoice.totals.taxTotal", "The VAT total (BT-110) is not the sum of the VAT breakdown.", null);
        }

        if (totals.TaxInclusive != totals.TaxExclusive + totals.TaxTotal)
        {
            broken("BR-CO-15", "invoice.totals.taxInclusive", "The total with VAT (BT-112) is not BT-109 + BT-110.", null);
        }

        if (totals.Payable != totals.TaxInclusive - totals.Prepaid + totals.Rounding)
        {
            broken("BR-CO-16", "invoice.totals.payable", "The amount due (BT-115) is not BT-112 - BT-113 + BT-114.", null);
        }
    }

    /// <summary>BR-CO-17, BR-CO-18 and BR-{code}-08 and -10: the breakdown against itself and against the lines.</summary>
    private static void CheckBreakdown(EInvoice invoice, Action<string, string, string, SuggestedCommand?> broken)
    {
        if (invoice.VatBreakdown.Count == 0)
        {
            broken("BR-CO-18", "invoice.vatBreakdown", "An invoice needs at least one VAT breakdown.", null);
        }

        // One pass over the lines and one over the breakdown: the lines' count and net sum per VAT category and rate.
        var groups = new Dictionary<(string Code, decimal Rate), (int Count, decimal Net)>();
        foreach (var line in invoice.Lines)
        {
            var key = (line.Vat.Code, line.Vat.Rate);
            var (count, net) = groups.GetValueOrDefault(key);
            groups[key] = (count + 1, net + line.NetAmount);
        }

        var covered = new HashSet<(string Code, decimal Rate)>();
        for (var i = 0; i < invoice.VatBreakdown.Count; i++)
        {
            var b = invoice.VatBreakdown[i];
            var at = Path("invoice.vatBreakdown", i);
            covered.Add((b.CategoryCode, b.Rate));
            var lines = groups.TryGetValue((b.CategoryCode, b.Rate), out var group) ? group : ((int Count, decimal Net)?)null;

            // Our own postings round the tax per line, so the breakdown may differ from taxable × rate by up to half a
            // cent per line plus the breakdown's own rounding (open question 8).
            var expected = b.TaxableAmount * b.Rate / 100m;
            var bound = 0.005m * ((lines?.Count ?? 0) + 1);
            if (Math.Abs(b.TaxAmount - expected) > bound)
            {
                broken("BR-CO-17", at + ".taxAmount", "The VAT amount (BT-117) is not the taxable amount times the rate within rounding.", null);
            }

            if (lines is { } sum && b.TaxableAmount != sum.Net)
            {
                broken($"BR-{RulePart(b.CategoryCode)}-08", at + ".taxableAmount", "The taxable amount (BT-116) is not the sum of its lines' net amounts.", null);
            }

            if (b.CategoryCode is not ("S" or "Z") && string.IsNullOrWhiteSpace(b.ExemptionReasonCode) && string.IsNullOrWhiteSpace(b.ExemptionReason))
            {
                broken($"BR-{RulePart(b.CategoryCode)}-10", at + ".exemptionReason", "A VAT breakdown of this category needs an exemption reason code or text.", null);
            }

            if (Decimals(b.TaxableAmount) > 2)
            {
                broken("BR-DEC-19", at + ".taxableAmount", "A taxable amount has at most 2 decimals.", null);
            }

            if (Decimals(b.TaxAmount) > 2)
            {
                broken("BR-DEC-20", at + ".taxAmount", "A VAT amount has at most 2 decimals.", null);
            }
        }

        foreach (var key in groups.Keys.Where(k => !covered.Contains(k)))
        {
            broken($"BR-{RulePart(key.Code)}-08", "invoice.vatBreakdown", "Lines of a VAT category and rate have no VAT breakdown.", null);
        }
    }

    private static void CheckDecimals(EInvoiceTotals totals, Action<string, string, string, SuggestedCommand?> broken)
    {
        (string Rule, string Field, decimal? Amount)[] amounts =
        [
            ("BR-DEC-09", "lineNetTotal", totals.LineNetTotal),
            ("BR-DEC-10", "allowanceTotal", totals.AllowanceTotal),
            ("BR-DEC-11", "chargeTotal", totals.ChargeTotal),
            ("BR-DEC-12", "taxExclusive", totals.TaxExclusive),
            ("BR-DEC-13", "taxTotal", totals.TaxTotal),
            ("BR-DEC-15", "taxTotalInTaxCurrency", totals.TaxTotalInTaxCurrency),
            ("BR-DEC-14", "taxInclusive", totals.TaxInclusive),
            ("BR-DEC-16", "prepaid", totals.Prepaid),
            ("BR-DEC-17", "rounding", totals.Rounding),
            ("BR-DEC-18", "payable", totals.Payable),
        ];
        foreach (var (rule, field, amount) in amounts)
        {
            if (amount is { } value && Decimals(value) > 2)
            {
                broken(rule, "invoice.totals." + field, "An amount has at most 2 decimals.", null);
            }
        }
    }

    /// <summary>The VAT category codes of UNCL5305 that EN 16931 uses.</summary>
    private static readonly string[] VatCodes = ["S", "Z", "E", "AE", "K", "G", "O", "L", "M"];

    /// <summary>
    /// The code as EN 16931 rule ids spell it: K is "IC" (intra-community supply). A code outside the list (received
    /// text) never becomes part of a rule id: it is "CL", the code-list rules (BR-CL-17, BR-CL-18 report it).
    /// </summary>
    private static string RulePart(string code) => code == "K" ? "IC" : VatCodes.Contains(code, StringComparer.Ordinal) ? code : "CL";

    private static void CheckCodes(EInvoice invoice, Action<string, string, string, SuggestedCommand?> broken)
    {
        for (var i = 0; i < invoice.Lines.Count; i++)
        {
            if (!VatCodes.Contains(invoice.Lines[i].Vat.Code, StringComparer.Ordinal))
            {
                broken("BR-CL-17", Path("invoice.lines", i) + ".vat.code", "The VAT category code is not one of UNCL5305.", null);
            }
        }

        for (var i = 0; i < invoice.VatBreakdown.Count; i++)
        {
            if (!VatCodes.Contains(invoice.VatBreakdown[i].CategoryCode, StringComparer.Ordinal))
            {
                broken("BR-CL-18", Path("invoice.vatBreakdown", i) + ".categoryCode", "The VAT category code is not one of UNCL5305.", null);
            }
        }
    }

    private static bool HasCountryPrefix(string vatNumber) =>
        vatNumber.Length > 2 && char.IsAsciiLetterUpper(vatNumber[0]) && char.IsAsciiLetterUpper(vatNumber[1]);

    private static string Path(string list, int index) => string.Create(CultureInfo.InvariantCulture, $"{list}[{index}]");


    [GeneratedRegex("^[A-Z]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyCode();

    [GeneratedRegex("^[A-Z]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex CountryCode();
}
