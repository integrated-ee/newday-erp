using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>Spec contracts §3, C19–C22: price indexation from a period start, rounded at each step.</summary>
public sealed class IndexationTests
{
    [Fact]
    public void C19_index_3_5_percent_from_december_bills_december_at_the_raised_prices()
    {
        // [SCENARIO] C19: 49.90 × 1.035 = 51.6465 → 51.65; 60.00 × 1.035 = 62.10; net 362.15, VAT 86.92, total 449.07.
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        var indexed = Try(kernel, Index(Ct1, 3.5m, Dec(1)));

        Assert.True(indexed.Committed, Json(indexed.Errors));
        var saved = Assert.Single(indexed.Records);
        Assert.Equal(2L, saved.Version);
        var state = Contract(kernel, Ct1)!;
        JsonEqual(new[] { new ContractIndexation(Dec(1), 3.5m) }, state.Indexations);
        JsonEqual(new[] { L1, L2 }, state.Lines);
        Assert.Empty(indexed.Events);

        var december = Try(kernel, Run(Dec(1)));

        var invoice = Invoice(kernel, "SI-2");
        Assert.Equal([(1m, 51.65m, 51.65m), (5m, 62.10m, 310.50m)], invoice.Lines.Select(l => (l.Quantity, l.UnitPrice, l.Amount)).ToArray());
        Assert.Equal((362.15m, 86.92m, 449.07m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.Equal(362.15m, Assert.Single(EventsOf<ContractPeriodInvoiced>(december)).Net);
        // November's invoice keeps its prices.
        Assert.Equal(349.90m, Invoice(kernel, "SI-1").Net);
    }

    [Fact]
    public void C20_two_indexations_compound_in_date_order_with_rounding_at_each_step()
    {
        // [SCENARIO] C20: added out of order; September 1.11, October 1.17, November 1.23 (unrounded: 1.22).
        var kernel = NewKernel(Ct3Contract(), Index(Ct3, 5m, Nov(1)), Index(Ct3, 5m, Oct(1)));

        JsonEqual(new[] { new ContractIndexation(Oct(1), 5m), new ContractIndexation(Nov(1), 5m) }, Contract(kernel, Ct3)!.Indexations);

        Try(kernel, Run(Nov(1)));

        Assert.Equal(
            [("SI-1", 1.11m, 11.10m), ("SI-2", 1.17m, 11.70m), ("SI-3", 1.23m, 12.30m)],
            new[] { "SI-1", "SI-2", "SI-3" }.Select(no => (no, Assert.Single(Invoice(kernel, no).Lines).UnitPrice, Invoice(kernel, no).Net)).ToArray());
        Assert.Equal([11.10m, 11.70m, 12.30m], Billing(kernel, Ct3)!.Periods.Select(p => p.Net).ToArray());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-100")]
    [InlineData("-150")]
    [InlineData("100.5")]
    [InlineData("1.23456")]
    public void C21_a_percent_of_0_not_above_minus_100_above_100_or_with_5_decimals_is_refused(string percent)
    {
        var kernel = NewKernel(Ct1Contract());

        Refused(Try(kernel, Index(Ct1, decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture), Dec(1))), ContractErrors.IndexPercentInvalid, "percent");
        Assert.Empty(Contract(kernel, Ct1)!.Indexations);
    }

    [Theory]
    [InlineData("100")]
    [InlineData("-99.9999")]
    [InlineData("1.2345")]
    public void C21_percents_within_the_limits_are_accepted(string percent)
    {
        var kernel = NewKernel(Ct1Contract());

        Assert.True(Try(kernel, Index(Ct1, decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture), Dec(1))).Committed);
    }

    [Fact]
    public void C21_an_indexation_not_on_a_period_start_is_refused()
    {
        var kernel = NewKernel(Ct1Contract());

        Refused(Try(kernel, Index(Ct1, 3.5m, Dec(15))), ContractErrors.IndexDateNotPeriodStart, "effectiveFrom");
        Refused(Try(kernel, Index(Ct1, 3.5m, Oct(1))), ContractErrors.IndexDateNotPeriodStart, "effectiveFrom");
    }

    [Fact]
    public void C21_an_indexation_from_an_invoiced_period_is_refused()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        Refused(Try(kernel, Index(Ct1, 3.5m, Nov(1))), ContractErrors.IndexDateBilled, "effectiveFrom");
    }

    [Fact]
    public void C21_an_indexation_before_a_period_billed_early_is_refused()
    {
        // December was billed early (C25); indexing from 1 Dec would leave SI-1 at the old prices.
        var kernel = NewKernel(Ct1Contract(), BillPeriod(Ct1, Dec(1), Nov(15)));

        Refused(Try(kernel, Index(Ct1, 3.5m, Dec(1))), ContractErrors.IndexDateBilled, "effectiveFrom");
        Refused(Try(kernel, Index(Ct1, 3.5m, Nov(1))), ContractErrors.IndexDateBilled, "effectiveFrom");
        Assert.True(Try(kernel, Index(Ct1, 3.5m, D(2027, 1, 1))).Committed);
    }

    [Fact]
    public void C21_a_second_indexation_from_the_same_date_is_refused()
    {
        var kernel = NewKernel(Ct1Contract(), Index(Ct1, 3.5m, Dec(1)));

        Refused(Try(kernel, Index(Ct1, 2m, Dec(1))), ContractErrors.IndexExists, "effectiveFrom");
        JsonEqual(new[] { new ContractIndexation(Dec(1), 3.5m) }, Contract(kernel, Ct1)!.Indexations);
    }

    [Fact]
    public void C21_an_unknown_contract_is_refused() =>
        Refused(Try(NewKernel(), Index("CT-9", 3.5m, Dec(1))), ContractErrors.NotFound, "code");

    [Fact]
    public void C22_changing_the_lines_after_an_indexation_changes_the_base_and_the_index_applies_on_top()
    {
        // [SCENARIO] C22: 50.00 × 1.035 = 51.75.
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)), Index(Ct1, 3.5m, Dec(1)));

        Try(kernel, new UpdateContract(Id(), Ct1, Lines: [L1 with { UnitPrice = 50.00m }, L2]));
        Try(kernel, Run(Dec(1)));

        Assert.Equal(51.75m, Invoice(kernel, "SI-2").Lines[0].UnitPrice);
        JsonEqual(new[] { new ContractIndexation(Dec(1), 3.5m) }, Contract(kernel, Ct1)!.Indexations);
    }

    [Fact]
    public void A_billed_period_is_not_repriced_by_a_later_line_change()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));

        Try(kernel, new UpdateContract(Id(), Ct1, Lines: [L1 with { UnitPrice = 99.00m }, L2]));

        Assert.Equal(349.90m, Invoice(kernel, "SI-1").Net);
        Assert.Equal(349.90m, Billing(kernel, Ct1)!.Periods[0].Net);
        Try(kernel, Run(Dec(1)));
        Assert.Equal(399.00m, Invoice(kernel, "SI-2").Net);
    }
}
