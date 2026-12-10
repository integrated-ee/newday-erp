using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> as amended on 30 Nov 2026 (#194 item 59), quotes: the quote record tells the
/// category named on a line from the one it got, so "Create invoice" copies only named categories (T40, item 59.6);
/// a quote to a private person outside the EU is refused like an invoice (T38); and on PostgreSQL (needs Docker), a
/// quote to a customer without a treatment is refused like an invoice (T36).
/// </summary>
public sealed class QuoteVatRefuseRatherThanGuessTests(CrmPostgres postgres) : IClassFixture<CrmPostgres>
{
    private static readonly Guid CustomerP = new("00000000-0000-4000-8000-00000000c0a1");

    private static SalesLine Defaulted(decimal quantity, decimal unitPrice, string description) =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, TaxCategory: null);

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    private static async Task<JsonElement> QuoteValuesAsync(InMemoryKernel kernel, Guid quote)
    {
        var definition = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == CrmReadNames.Quote);
        var snapshot = await definition.Read(Scope(kernel), quote.ToString("D"), Ct);
        Assert.NotNull(snapshot);
        return Wire(snapshot.Values);
    }

    private static string? Text(JsonElement line, string property) =>
        line.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.Object && value.TryGetProperty("id", out var id) ? id.GetString() : value.ToString()
            : null;

    // --- T40: the quote record and the Create invoice prefill ----------------------------------------------------

    [Fact]
    public async Task T40_the_quote_records_lines_keep_the_named_category_apart_from_the_one_the_line_got()
    {
        // [SCENARIO] T40 (#194 item 59.6, open question 7 (b)): the record's `taxCategory` is what the quote line was
        // given (null when defaulted); `effectiveTaxCategory` is what it got. The prefill copies record line fields by
        // name, so a defaulted category is no longer copied as if a person had chosen it.
        SalesLine[] lines = [Defaulted(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Books", EstonianTaxCategories.Reduced9)];
        var kernel = NewKernel(NewQuote(lines: lines), Issue(), Accept(Nov5));

        var q = await QuoteValuesAsync(kernel, QuoteQ);
        var recordLines = q.GetProperty("lines").EnumerateArray().ToArray();

        Assert.Equal(2, recordLines.Length);
        Assert.Equal((null, EstonianTaxCategories.Standard), (Text(recordLines[0], "taxCategory"), Text(recordLines[0], "effectiveTaxCategory")));
        Assert.Equal((EstonianTaxCategories.Reduced9, EstonianTaxCategories.Reduced9), (Text(recordLines[1], "taxCategory"), Text(recordLines[1], "effectiveTaxCategory")));
    }

    [Fact]
    public void T40_the_create_invoice_action_still_prefills_the_lines_from_the_records_lines()
    {
        // [SCENARIO] T40: the mechanism is the record's line fields, so the action keeps `lines` ← `lines`.
        var record = Assert.Single(ModuleCatalog.Build(AllModules()).RecordReads, r => r.Entity == CrmReadNames.Quote);
        var invoice = Assert.Single(record.Actions, a => a.Command == "sales.post-invoice");

        Assert.Equal("lines", invoice.Prefill["lines"]);
    }

    // --- T38: a quote to a private person outside the EU ---------------------------------------------------------

    [Fact]
    public void T38_a_quote_to_a_private_person_outside_the_eu_with_a_defaulted_services_line_is_refused()
    {
        // [SCENARIO] T38, decision 12: quotes resolve their categories like invoices.
        var p = new CreateCustomer(Id(), CustomerP, "Jane Doe", EstonianPostingGroups.Foreign, 14, null, null, "5 Elm Street, Toronto", VatTreatment: PartyVatTreatment.NonEu);

        var result = WithCustomer()
            .GivenExecuted(p)
            .When(NewQuote(lines: [Defaulted(3m, 100.00m, "Consulting")], customerId: CustomerP))
            .ThenRefused("tax.business-party-required", "lines[0].taxCategory");

        Assert.Equal("customer.update", Refused(result.Executed, "tax.business-party-required").Suggestion?.Command);
        Assert.Null(State<SalesQuoteState>(result.Kernel, CrmStreams.Quote(Company, QuoteQ)));
    }

    // --- T36: a quote to a customer without a treatment, on PostgreSQL --------------------------------------------

    [Fact]
    public async Task T36_a_quote_with_defaulted_lines_to_a_customer_stored_before_treatments_is_refused()
    {
        // [SCENARIO] T36, decision 11 (#194 item 59.1).
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewCustomer() })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, Json(given.Errors));
        }

        var customer = SalesStreams.Customer(Company, CustomerC);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var strip = new NpgsqlCommand("UPDATE stream SET state = state - 'vatTreatment' WHERE category = @category AND key = @key", connection);
            strip.Parameters.AddWithValue("category", customer.Category);
            strip.Parameters.AddWithValue("key", customer.Key);
            Assert.Equal(1, await strip.ExecuteNonQueryAsync(Ct));
        }

        var refused = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewQuote(lines: [Defaulted(3m, 100.00m, "Consulting")])), Ct);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == "customer.vat-treatment-required" && e.Field == "lines[0].taxCategory");
        Assert.Equal("customer.update", error.Suggestion?.Command);

        // The quote's lines naming their categories need no treatment.
        var named = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewQuote(lines: R27Lines())), Ct);
        Assert.True(named.Committed, Json(named.Errors));
    }
}
