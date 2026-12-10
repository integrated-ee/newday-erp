using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec K10 and the calculation rules of "How it fits together": <see cref="TaxReturnCalculator"/> on hand-made lines.
/// Pure; no kernel.
/// </summary>
public sealed class TaxReturnCalculatorTests
{
    private static readonly Dictionary<string, string> L = new(StringComparer.Ordinal) { ["en"] = "Box", ["et"] = "Lahter" };

    private static TaxReturnParty Customer(string? registration = "10000001", string? vat = "EE100000001", PartyVatTreatment? posted = null, string id = "c1", string name = "Acme OÜ") =>
        new("customer", id, name, registration, vat, posted);

    private static TaxReturnLine Line(
        decimal @base,
        decimal tax = 0m,
        TaxTreatment treatment = TaxTreatment.Normal,
        decimal rate = 24m,
        string category = "STANDARD",
        DateOnly? taxDate = null,
        TaxDirection direction = TaxDirection.Sales,
        string no = "SI-1",
        string kind = TaxDocumentKinds.SalesInvoice,
        decimal? net = null,
        decimal? total = null,
        TaxReturnParty? party = null) =>
        new(kind, no, taxDate ?? Nov(5), null, direction, taxDate ?? Nov(5), category, treatment, rate, @base, tax, net ?? @base, total ?? @base + tax, party ?? Customer());

    private static TaxReturnDefinition Definition(IReadOnlyList<TaxReturnBox> boxes, IReadOnlyList<TaxReturnAnnexDefinition>? annexes = null, int months = 1) =>
        new("T", L, months, new DateOnly(2026, 1, 1), "f", boxes, annexes ?? []);

    private static TaxReturn Calculate(TaxReturnDefinition definition, IEnumerable<TaxReturnLine> lines, Func<TaxReturnParty, PartyVatTreatment?>? resolver = null, DateOnly? start = null) =>
        TaxReturnCalculator.Calculate(definition, start ?? November, lines, resolver ?? (_ => null));

    [Fact]
    public void K10_a_line_counts_once_per_box_even_when_two_rules_of_the_box_match()
    {
        var definition = Definition([new("B", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal]), new(TaxDirection.Sales, TaxReturnMeasure.Base, Rate: 24m)])]);

        var taxReturn = Calculate(definition, [Line(100.00m, 24.00m)]);

        Assert.Equal(100.00m, Box(taxReturn, "B"));
        Assert.Equal([new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 100.00m)], BoxValue(taxReturn, "B").Sources);
    }

    [Fact]
    public void K10_a_box_without_lines_is_zero_and_every_box_of_the_definition_is_there_in_order()
    {
        var definition = Definition([new("Z", L, [new(TaxDirection.Purchase, TaxReturnMeasure.Tax)]), new("A", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base)]), new("N", L)]);

        var taxReturn = Calculate(definition, [Line(10.00m, 2.40m)]);

        Assert.Equal(["Z", "A", "N"], taxReturn.Boxes.Select(b => b.Code));
        Assert.Equal((0.00m, 10.00m, 0.00m), (Box(taxReturn, "Z"), Box(taxReturn, "A"), Box(taxReturn, "N")));
        Assert.Empty(BoxValue(taxReturn, "Z").Sources);
        Assert.Equal((November, Nov(30), "T"), (taxReturn.Start, taxReturn.End, taxReturn.ReturnCode));
    }

    [Fact]
    public void K10_the_posted_party_treatment_wins_over_the_slot_and_unknown_matches_only_exclusions()
    {
        var definition = Definition(
        [
            new("EU", L, [new(TaxDirection.Purchase, TaxReturnMeasure.Base, PartyTreatments: [PartyVatTreatment.Eu])]),
            new("OTHER", L, [new(TaxDirection.Purchase, TaxReturnMeasure.Base, ExceptPartyTreatments: [PartyVatTreatment.Eu])]),
        ]);
        TaxReturnLine Purchase(string no, PartyVatTreatment? posted, string vat) =>
            Line(100.00m, direction: TaxDirection.Purchase, kind: TaxDocumentKinds.PurchaseInvoice, no: no, party: new TaxReturnParty("vendor", no, no, null, vat, posted));

        // The resolver says eu for IE numbers, non-eu for US, nothing otherwise; a posted treatment is never asked about.
        PartyVatTreatment? Resolver(TaxReturnParty p) => p.VatNumber switch
        {
            "IE1" => PartyVatTreatment.Eu,
            "US1" => PartyVatTreatment.NonEu,
            "XX" => throw new Xunit.Sdk.XunitException("A party whose lines recorded a treatment must not be resolved again."),
            _ => null,
        };

        var taxReturn = Calculate(
            definition,
            [Purchase("PI-1", PartyVatTreatment.Eu, "XX"), Purchase("PI-2", null, "IE1"), Purchase("PI-3", null, "US1"), Purchase("PI-4", null, "??"), Purchase("PI-5", PartyVatTreatment.NonEu, "XX")],
            Resolver);

        Assert.Equal(["PI-1", "PI-2"], BoxValue(taxReturn, "EU").Sources.Select(s => s.DocumentNo));
        Assert.Equal(["PI-3", "PI-4", "PI-5"], BoxValue(taxReturn, "OTHER").Sources.Select(s => s.DocumentNo));
    }

    [Fact]
    public void Only_lines_with_a_tax_date_in_the_period_count_both_ends_inclusive()
    {
        var definition = Definition([new("B", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base)])]);

        var taxReturn = Calculate(definition, [Line(1m, taxDate: Oct(31), no: "SI-1"), Line(2m, taxDate: Nov(1), no: "SI-2"), Line(4m, taxDate: Nov(30), no: "SI-3"), Line(8m, taxDate: Dec(1), no: "SI-4")]);

        Assert.Equal(6m, Box(taxReturn, "B"));
        Assert.Equal(["SI-2", "SI-3"], BoxValue(taxReturn, "B").Sources.Select(s => s.DocumentNo));
    }

    [Fact]
    public void Rules_match_on_rate_category_treatment_and_direction_together()
    {
        var definition = Definition(
        [
            new("R24", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: 24m)]),
            new("R22", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: 22m)]),
            new("CAT", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base, Categories: ["EU-GOODS"])]),
            new("PTAX", L, [new(TaxDirection.Purchase, TaxReturnMeasure.Tax)]),
        ]);

        var taxReturn = Calculate(definition,
        [
            Line(100m, 24m, no: "SI-1"),
            Line(-50m, -11m, rate: 22m, no: "SC-1", kind: TaxDocumentKinds.SalesCreditMemo),
            Line(70m, 0m, TaxTreatment.ZeroRated, 0m, "EU-GOODS", no: "SI-2"),
            Line(30m, 0m, TaxTreatment.ZeroRated, 0m, "EXPORT", no: "SI-3"),
            Line(40m, 9.60m, direction: TaxDirection.Purchase, kind: TaxDocumentKinds.PurchaseInvoice, no: "PI-1"),
        ]);

        Assert.Equal((100m, -50m, 70m, 9.60m), (Box(taxReturn, "R24"), Box(taxReturn, "R22"), Box(taxReturn, "CAT"), Box(taxReturn, "PTAX")));
    }

    [Fact]
    public void Formula_boxes_sum_their_terms_round_once_and_clamp()
    {
        var definition = Definition(
        [
            new("A", L, [new(TaxDirection.Sales, TaxReturnMeasure.Base)]),
            new("B", L, [new(TaxDirection.Purchase, TaxReturnMeasure.Tax)]),
            new("F", L, Formula: [new("A", 0.09m), new("A", 0.09m)]),
            new("G", L, Formula: [new("F", 1m), new("B", -1m)]),
            new("POS", L, Formula: [new("G", 1m)], Clamp: TaxReturnClamp.PositivePart),
            new("NEG", L, Formula: [new("G", 1m)], Clamp: TaxReturnClamp.NegativePart),
        ]);

        // A = 0.25: 0.0225 + 0.0225 = 0.045 -> 0.05 (summed, then rounded once, half away from zero; rounding each term
        // first would give 0.04). B = 0.10: G = -0.05; POS 0, NEG 0.05.
        var taxReturn = Calculate(definition, [Line(0.25m), Line(1m, 0.10m, direction: TaxDirection.Purchase, kind: TaxDocumentKinds.PurchaseInvoice, no: "PI-1")]);

        Assert.Equal((0.05m, -0.05m, 0.00m, 0.05m), (Box(taxReturn, "F"), Box(taxReturn, "G"), Box(taxReturn, "POS"), Box(taxReturn, "NEG")));
    }

    [Fact]
    public void Annex_rows_per_document_add_all_rates_and_a_document_covered_only_outside_the_period_is_not_listed()
    {
        var annex = new TaxReturnAnnexDefinition("B", L, TaxDirection.Purchase, [new(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.Normal])], 1000m, "^[0-9]{8}$", false, null);
        var vendor = new TaxReturnParty("vendor", "v1", "Kontoritarbed OÜ", "10000002", "EE100000002", PartyVatTreatment.Domestic);
        TaxReturnLine P(string no, decimal @base, decimal tax, decimal rate, DateOnly date, decimal net, decimal total) =>
            new(TaxDocumentKinds.PurchaseInvoice, no, date, "V-" + no, TaxDirection.Purchase, date, "X", TaxTreatment.Normal, rate, @base, tax, net, total, vendor);

        var taxReturn = Calculate(Definition([], [annex]),
        [
            P("PI-1", 1000.00m, 240.00m, 24m, Nov(3), 1100.00m, 1349.00m),
            P("PI-1", 100.00m, 9.00m, 9m, Nov(3), 1100.00m, 1349.00m),
            P("PI-2", 500.00m, 120.00m, 24m, Oct(30), 500.00m, 620.00m),
        ]);

        var row = Assert.Single(Annex(taxReturn, "B").Rows);
        Assert.Equal(("PI-1", "V-PI-1", (decimal?)null, 1100.00m, 249.00m, 1100.00m, 1349.00m), (row.DocumentNo, row.ListedNo, row.Rate, row.Base, row.Tax, row.DocumentNet, row.DocumentTotal));
        Assert.Empty(row.Codes);
    }

    [Fact]
    public void The_threshold_counts_credit_memos_negative_per_registration_number()
    {
        var annex = new TaxReturnAnnexDefinition("A", L, TaxDirection.Sales, [new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal])], 1000m, null, true, null);

        // 1200 - 300 = 900 for C: not listed. Two party records with one registration number count as one partner:
        // 600 + 600 = 1200 for 10000009: listed. A party without a registration number is listed when the pattern is null.
        var taxReturn = Calculate(Definition([], [annex]),
        [
            Line(1200m, 288m, no: "SI-1"),
            Line(-300m, -72m, no: "SC-1", kind: TaxDocumentKinds.SalesCreditMemo),
            Line(600m, 144m, no: "SI-2", party: Customer("10000009", null, id: "c2", name: "Two")),
            Line(600m, 144m, no: "SI-3", party: Customer("10000009", null, id: "c3", name: "Two again")),
            Line(1500m, 360m, no: "SI-4", party: Customer(null, null, id: "c4", name: "Private")),
        ]);

        Assert.Equal(["SI-4", "SI-2", "SI-3"], Annex(taxReturn, "A").Rows.Select(r => r.DocumentNo));
    }

    [Fact]
    public void Period_ends_follow_the_definitions_length()
    {
        Assert.Equal(Nov(30), TaxReturnCalculator.PeriodEnd(Definition([]), November));
        Assert.Equal(new DateOnly(2028, 2, 29), TaxReturnCalculator.PeriodEnd(Definition([]), new DateOnly(2028, 2, 1)));
        Assert.Equal(Dec(31), TaxReturnCalculator.PeriodEnd(Definition([], months: 3), October));
    }

    [Fact]
    public void K23_the_difference_lists_only_changed_boxes_and_annex_rows_added_and_removed()
    {
        var annexRow = (string no) => new TaxReturnAnnexRow(TaxDocumentKinds.SalesInvoice, no, no, Nov(5), "10000001", "Acme OÜ", 1000m, 1240m, 24m, 1000m, 240m, []);
        var before = new TaxReturn("T", November, Nov(30),
            [new("1", 1000m, []), new("2", 50m, []), new("3", 0m, [])],
            [new TaxReturnAnnex("A", [annexRow("SI-1"), annexRow("SI-2")])]);
        var after = new TaxReturn("T", November, Nov(30),
            [new("1", 1500m, []), new("2", 50m, []), new("3", -10m, [])],
            [new TaxReturnAnnex("A", [annexRow("SI-1"), annexRow("SI-3")])]);

        var difference = TaxReturnCalculator.Difference(before, after);

        Assert.Equal([new TaxReturnBoxChange("1", 1000m, 1500m, 500m), new TaxReturnBoxChange("3", 0m, -10m, -10m)], difference.Boxes);
        var annex = Assert.Single(difference.Annexes);
        Assert.Equal(("A", "SI-3", "SI-2"), (annex.Code, Assert.Single(annex.Added).DocumentNo, Assert.Single(annex.Removed).DocumentNo));

        var none = TaxReturnCalculator.Difference(after, after);
        Assert.Empty(none.Boxes);
        Assert.Empty(none.Annexes);
    }
}
