using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>Spec contracts §1, C1–C2 and C4–C5: creating and changing a contract (a versioned record).</summary>
public sealed class ContractRecordTests
{
    private static readonly StreamId Ct1Record = ContractStreams.Contract(Company, Ct1);

    private static ContractState Ct1State(long version = 1) => new(
        Ct1, CustomerC, "Hosting and support", Nov(1), null, BillingInterval.Monthly, BillingTiming.InAdvance, Eur, null, [L1, L2], [], version);

    [Fact]
    public void C1_create_saves_version_1_with_exactly_the_given_values_and_the_base_currency()
    {
        // [SCENARIO] C1: currency left out resolves to the company's base currency (EUR); one contract.created event in the
        // company's contract directory (open question 13, ADR 0021); no entry or number.
        var result = WithCustomers()
            .When(Ct1Contract())
            .ThenEvents(new ContractCreated(Ct1, CustomerC))
            .ThenEventsIn(StreamId.For("contracts.directory", Company.Value.ToString("D")), new ContractCreated(Ct1, CustomerC))
            .ThenJournal()
            .ThenNumbers()
            .ThenState(Ct1Record, Ct1State());

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((Ct1Record, 1L), (saved.Record, saved.Version));
        Assert.Null(Billing(result.Kernel, Ct1));
    }

    [Fact]
    public void C1_create_keeps_an_end_date_a_currency_and_a_reference()
    {
        var kernel = NewKernel(new CreateCurrency(Id(), Usd, "US dollar", 2));

        Try(kernel, new CreateContract(Id(), "CT-5", CustomerC, "Dollar hosting", Nov(1), BillingInterval.Quarterly, BillingTiming.InArrears, [L1], new DateOnly(2027, 1, 31), Usd, "PO-4711"));

        var state = Contract(kernel, "CT-5")!;
        Assert.Equal((Usd, "PO-4711", (DateOnly?)new DateOnly(2027, 1, 31), BillingInterval.Quarterly, BillingTiming.InArrears), (state.Currency, state.Reference, state.EndDate, state.Interval, state.Timing));
    }

    [Theory]
    [InlineData("ct 1")]
    [InlineData("ct-1")]
    [InlineData("")]
    [InlineData("CT-123456789012345678")]
    public void C2_a_malformed_code_is_refused(string code) =>
        WithCustomers()
            .When(Ct1Contract() with { Code = code })
            .ThenRefused(ContractErrors.CodeInvalid, "code");

    [Theory]
    [InlineData("A")]
    [InlineData("CT_2026.01-A")]
    [InlineData("CT-12345678901234567")]
    public void C2_codes_of_capitals_digits_dots_hyphens_and_underscores_up_to_20_are_accepted(string code)
    {
        var result = WithCustomers().When(Ct1Contract() with { Code = code });

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal(code, result.Kernel.State<ContractState>(ContractStreams.Contract(Company, code))!.Code);
    }

    [Fact]
    public void C2_an_existing_code_is_refused_suggesting_contract_update()
    {
        var result = WithCustomers().GivenExecuted(Ct1Contract()).When(Ct1Contract() with { Description = "Other" }).ThenRefused(ContractErrors.Exists, "code");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("contract.update", error.Suggestion?.Command);
    }

    [Fact]
    public void C2_a_blank_description_is_refused() =>
        WithCustomers().When(Ct1Contract() with { Description = "  " }).ThenRefused(ContractErrors.DescriptionRequired, "description");

    [Fact]
    public void C2_an_unknown_customer_is_refused() =>
        WithCustomers().When(Ct1Contract() with { CustomerId = Guid.NewGuid() }).ThenRefused(SalesErrors.CustomerNotFound, "customerId");

    [Fact]
    public void C2_a_contract_without_lines_is_refused() =>
        WithCustomers().When(Ct1Contract() with { Lines = [] }).ThenRefused(ContractErrors.LinesRequired, "lines");

    [Fact]
    public void C2_a_blank_line_description_is_refused_on_that_line() =>
        WithCustomers().When(Ct1Contract() with { Lines = [L1, Line(" ", 1m, 10m)] }).ThenRefused(ContractErrors.LineDescriptionRequired, "lines[1].description");

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.0000001")]
    public void C2_a_quantity_not_above_0_or_with_7_decimals_is_refused(string quantity) =>
        WithCustomers()
            .When(Ct1Contract() with { Lines = [Line("Hosting", decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture), 10m)] })
            .ThenRefused(ContractErrors.LineQuantityInvalid, "lines[0].quantity");

    [Theory]
    [InlineData("-1")]
    [InlineData("0.0000001")]
    public void C2_a_negative_unit_price_or_one_with_7_decimals_is_refused(string price) =>
        WithCustomers()
            .When(Ct1Contract() with { Lines = [Line("Hosting", 1m, decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture))] })
            .ThenRefused(ContractErrors.LineUnitPriceInvalid, "lines[0].unitPrice");

    [Fact]
    public void C2_a_free_line_and_6_decimal_quantities_and_prices_are_accepted()
    {
        var result = WithCustomers().When(Ct1Contract() with { Lines = [Line("Free tier", 1m, 0m), Line("Metered", 0.000001m, 0.123456m)] });

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void C2_an_unknown_product_posting_group_is_refused_on_that_line() =>
        WithCustomers()
            .When(Ct1Contract() with { Lines = [Line("Hosting", 1m, 10m, productGroup: "NO-SUCH")] })
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "lines[0].productGroup");

    [Fact]
    public void C2_an_unknown_tax_category_is_refused_on_that_line() =>
        WithCustomers()
            .When(Ct1Contract() with { Lines = [Line("Hosting", 1m, 10m, taxCategory: "NO-SUCH")] })
            .ThenRefused(FinanceErrors.TaxCategoryNotFound, "lines[0].taxCategory");

    [Fact]
    public void C2_an_unknown_currency_is_refused() =>
        WithCustomers().When(Ct1Contract() with { Currency = "XYZ" }).ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

    [Fact]
    public void C2_an_end_date_before_the_start_is_refused() =>
        WithCustomers().When(Ct1Contract(endDate: Oct(31))).ThenRefused(ContractErrors.EndDateInvalid, "endDate");

    [Theory]
    [InlineData(2026, 12, 15)]
    [InlineData(2026, 12, 1)]
    [InlineData(2026, 11, 1)]
    public void C2_an_end_date_that_is_not_a_period_end_is_refused(int year, int month, int day) =>
        WithCustomers().When(Ct1Contract(endDate: new DateOnly(year, month, day))).ThenRefused(ContractErrors.EndDateNotPeriodEnd, "endDate");

    [Fact]
    public void C2_a_period_end_is_accepted_as_end_date_also_for_a_quarterly_contract()
    {
        var kernel = NewKernel(Ct1Contract(endDate: Dec(31)));
        Try(kernel, Ct2Contract() with { EndDate = new DateOnly(2027, 3, 31) });

        Assert.Equal(Dec(31), Contract(kernel, Ct1)!.EndDate);
        Assert.Equal(new DateOnly(2027, 3, 31), Contract(kernel, Ct2)!.EndDate);
        // 31 Dec is the end of the first quarter, too; 30 Nov is not.
        Refused(Try(kernel, Ct2Contract() with { Code = "CT-2B", EndDate = Nov(30) }), ContractErrors.EndDateNotPeriodEnd, "endDate");
    }

    [Fact]
    public void C2_the_errors_of_one_command_come_together()
    {
        var result = WithCustomers().When(Ct1Contract() with
        {
            Code = "bad code",
            Description = "",
            Lines = [Line("", 0m, -1m)],
            Currency = "XYZ",
        });

        Assert.False(result.Executed.Committed);
        var fields = result.Executed.Errors.Select(e => (e.Code, e.Field)).ToHashSet();
        Assert.Contains((ContractErrors.CodeInvalid, "code"), fields);
        Assert.Contains((ContractErrors.DescriptionRequired, "description"), fields);
        Assert.Contains((ContractErrors.LineDescriptionRequired, "lines[0].description"), fields);
        Assert.Contains((ContractErrors.LineQuantityInvalid, "lines[0].quantity"), fields);
        Assert.Contains((ContractErrors.LineUnitPriceInvalid, "lines[0].unitPrice"), fields);
        Assert.Contains((FinanceErrors.CurrencyNotFound, "currency"), fields);
    }

    [Fact]
    public void C4_update_saves_new_lines_then_an_end_date_keeping_the_description_then_open_ended_again()
    {
        var kernel = NewKernel(Ct1Contract());
        var newLines = new[] { L1, Line("Support hours", 8m, 60.00m) };

        Try(kernel, new UpdateContract(Id(), Ct1, Lines: newLines));
        JsonEqual(Ct1State(2) with { Lines = newLines }, Contract(kernel, Ct1));

        Try(kernel, new UpdateContract(Id(), Ct1, Description: null, EndDate: Optional.Of((DateOnly?)new DateOnly(2027, 1, 31))));
        JsonEqual(Ct1State(3) with { Lines = newLines, EndDate = new DateOnly(2027, 1, 31) }, Contract(kernel, Ct1));

        Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)null)));
        JsonEqual(Ct1State(4) with { Lines = newLines }, Contract(kernel, Ct1));
    }

    [Fact]
    public void C4_update_sets_and_clears_the_reference_and_changes_the_description()
    {
        var kernel = NewKernel(Ct1Contract());

        Try(kernel, new UpdateContract(Id(), Ct1, Description: "Hosting, support and backups", Reference: Optional.Of("PO-1")));
        Assert.Equal(("Hosting, support and backups", "PO-1", 2L), (Contract(kernel, Ct1)!.Description, Contract(kernel, Ct1)!.Reference, Contract(kernel, Ct1)!.Version));

        Try(kernel, new UpdateContract(Id(), Ct1, Reference: Optional.Of((string?)null)));
        Assert.Null(Contract(kernel, Ct1)!.Reference);
        Assert.Equal("Hosting, support and backups", Contract(kernel, Ct1)!.Description);
    }

    [Fact]
    public void C4_an_update_that_changes_nothing_saves_nothing()
    {
        var kernel = NewKernel(Ct1Contract());
        var versions = kernel.RecordVersions.Count;

        var result = Try(kernel, new UpdateContract(Id(), Ct1, Description: "Hosting and support", Lines: [L1, L2]));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Empty(result.Records);
        Assert.Equal(versions, kernel.RecordVersions.Count);
        Assert.Equal(1L, Contract(kernel, Ct1)!.Version);
    }

    [Fact]
    public void C4_a_stale_expected_version_is_refused()
    {
        var kernel = NewKernel(Ct1Contract(), new UpdateContract(Id(), Ct1, Description: "v2"));

        Refused(Try(kernel, new UpdateContract(Id(), Ct1, Description: "v3", ExpectedVersion: 1)), ContractErrors.VersionConflict, "expectedVersion");
        Assert.True(Try(kernel, new UpdateContract(Id(), Ct1, Description: "v3", ExpectedVersion: 2)).Committed);
    }

    [Fact]
    public void C4_an_unknown_contract_is_refused_suggesting_contract_create()
    {
        var kernel = NewKernel(Ct1Contract());

        var error = Refused(Try(kernel, new UpdateContract(Id(), "CT-9", Description: "x")), ContractErrors.NotFound, "code");

        Assert.Equal("contract.create", error.Suggestion?.Command);
    }

    [Fact]
    public void C4_update_checks_the_new_lines_like_create()
    {
        var kernel = NewKernel(Ct1Contract());

        Refused(Try(kernel, new UpdateContract(Id(), Ct1, Lines: [])), ContractErrors.LinesRequired, "lines");
        Refused(Try(kernel, new UpdateContract(Id(), Ct1, Lines: [L1, Line("Support", 0m, 1m)])), ContractErrors.LineQuantityInvalid, "lines[1].quantity");
        Refused(Try(kernel, new UpdateContract(Id(), Ct1, Lines: [Line("Hosting", 1m, 1m, taxCategory: "NO-SUCH")])), FinanceErrors.TaxCategoryNotFound, "lines[0].taxCategory");
        Refused(Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)Dec(15)))), ContractErrors.EndDateNotPeriodEnd, "endDate");
        Assert.Equal(1L, Contract(kernel, Ct1)!.Version);
    }

    [Fact]
    public void C5_an_end_date_before_an_invoiced_period_is_refused_until_that_invoice_is_credited()
    {
        // [SCENARIO] C5: November (SI-1) and December (SI-2) are invoiced; ending on 30 Nov would leave December billed
        // after the end. After SC-1 credits December, the end date is accepted.
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)), Run(Dec(1)));
        Assert.Equal(2L, LastInvoiceNo(kernel));

        var error = Refused(Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)Nov(30)))), ContractErrors.EndDateBilled, "endDate");
        Assert.Equal("sales.post-credit-memo", error.Suggestion?.Command);
        Refused(Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)Dec(15)))), ContractErrors.EndDateNotPeriodEnd, "endDate");

        Run(kernel, Credit("SI-2", Dec(2)));
        var accepted = Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)Nov(30))));

        Assert.True(accepted.Committed, Json(accepted.Errors));
        Assert.Equal(Nov(30), Contract(kernel, Ct1)!.EndDate);
    }

    [Fact]
    public void C5_an_end_date_at_the_end_of_the_last_invoiced_period_is_accepted()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)), Run(Dec(1)));

        Assert.True(Try(kernel, new UpdateContract(Id(), Ct1, EndDate: Optional.Of((DateOnly?)Dec(31)))).Committed);
    }

    [Fact]
    public void Customer_start_interval_timing_and_currency_cannot_change()
    {
        // Spec model: they are fixed once created, so the update command has no such members.
        var members = typeof(UpdateContract).GetProperties().Select(p => p.Name).ToHashSet();

        Assert.DoesNotContain("CustomerId", members);
        Assert.DoesNotContain("StartDate", members);
        Assert.DoesNotContain("Interval", members);
        Assert.DoesNotContain("Timing", members);
        Assert.DoesNotContain("Currency", members);
    }

    [Fact]
    public void Creating_a_contract_as_an_agent_for_a_person_works_the_same()
    {
        var kernel = NewKernel();

        var result = Try(kernel, Ct1Contract(), TestContexts.AgentForUser);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(EstonianPostingGroups.Services, Contract(kernel, Ct1)!.Lines[0].ProductGroup);
    }
}
