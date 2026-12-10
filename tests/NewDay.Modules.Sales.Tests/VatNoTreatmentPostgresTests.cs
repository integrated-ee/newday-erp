using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatFromItemTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> T35–T36 (amended 30 Nov 2026, #194 item 59.1) on PostgreSQL (Testcontainers,
/// needs Docker): a customer stored before VAT treatments existed has none. It reads as none, a rename keeps none, and
/// an invoice line left without a category is refused until a person sets the treatment; lines that name their
/// category post as before. Only a real state row can hold a customer "stored before this change", so the test strips
/// the member from the row the way such a row looks (test setup only; nothing in the product writes rows).
/// </summary>
public sealed class VatNoTreatmentPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly StreamId C = SalesStreams.Customer(Company, CustomerC);

    /// <summary>V1's lines without categories: SERVICES 3 × 100.00 and 1 × 50.00.</summary>
    private static PostSalesInvoice V1Defaulted() => new(Id(), CustomerC, Nov5, [Defaulted(3m, 100.00m, description: "Consulting"), Defaulted(1m, 50.00m, description: "Travel")]);

    [Fact]
    public async Task T35_T36_a_customer_stored_before_treatments_has_none_and_its_defaulted_lines_are_refused_until_one_is_set()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewCustomer());
        await StripTreatmentAsync(database, C);

        // T35: read, it has no treatment (not domestic).
        Assert.Null(Boxed((await StateAsync(pg)).VatTreatment));

        // T36: a defaulted line is refused on its category, naming the rule and the command that sets the treatment;
        // the simulation gives the same errors (design rule 3).
        var plan = CommandPlan.Of(V1Defaulted());
        var simulated = await pg.SimulateAsync(TestContexts.Default, plan, Ct);
        var refused = await pg.ExecuteAsync(TestContexts.Default, plan, Ct);
        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == VatRefuseRatherThanGuessTests.CustomerTreatmentRequired && e.Field == "lines[0].taxCategory");
        Assert.Equal(VatRefuseRatherThanGuessTests.TreatmentRequiredRule, error.Rule);
        Assert.Equal("customer.update", error.Suggestion?.Command);
        Assert.Contains(refused.Errors, e => e.Code == VatRefuseRatherThanGuessTests.CustomerTreatmentRequired && e.Field == "lines[1].taxCategory");
        Assert.Equal(Json(refused.Errors), Json(simulated.Errors));

        // A line that names its category is never mapped, so it needs no treatment: V1 posts as it always did, as
        // SI-1 (the refusal drew no number).
        var v1 = Assert.Single((await Exec(pg, V1Invoice())).Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal("SI-1", v1.No);
        Assert.Equal((350.00m, 84.00m, 434.00m), (v1.Net, v1.Tax, v1.Total));
        Assert.All(v1.Lines, l => Assert.Null(l.TaxDefault));

        // T35: a rename leaves the treatment out, so it keeps none.
        await Exec(pg, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));
        var renamed = await StateAsync(pg);
        Assert.Equal("Acme Group OÜ", renamed.Name);
        Assert.Null(Boxed(renamed.VatTreatment));
        Assert.False((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(V1Defaulted()), Ct)).Committed);

        // A person sets the treatment; the defaulted lines now post as T8.
        await Exec(pg, new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.Domestic));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, (await StateAsync(pg)).VatTreatment);
        var si2 = Assert.Single((await Exec(pg, V1Defaulted())).Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal(("SI-2", 84.00m), (si2.No, si2.Tax));
        Assert.All(si2.Lines, l => Assert.Equal(
            (EstonianTaxCategories.Standard, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic)),
            (l.TaxCategory, l.TaxDefault)));
    }

    [Fact]
    public async Task T36_a_credit_memo_of_an_invoice_to_a_customer_without_a_treatment_copies_the_invoice()
    {
        // [SCENARIO] T36, decision 11: a credit memo reverses the invoice as posted; it needs no treatment.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewCustomer());
        await Exec(pg, V1Defaulted());
        await StripTreatmentAsync(database, C);

        var memo = Assert.Single((await Exec(pg, CreditMemo("SI-1", new DateOnly(2026, 11, 20)))).Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>());

        Assert.All(memo.Lines, l => Assert.Equal(EstonianTaxCategories.Standard, l.TaxCategory));
        Assert.All(memo.Lines, l => Assert.Equal(PartyVatTreatment.Domestic, l.TaxDefault?.Treatment));
    }

    private static async Task<CustomerState> StateAsync(PostgresKernel pg) =>
        Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);

    /// <summary>Makes the customer's current state row look like one stored before treatments existed.</summary>
    private static async Task StripTreatmentAsync(string database, StreamId stream)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE stream SET state = state - 'vatTreatment' WHERE category = @category AND key = @key", connection);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("key", stream.Key);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static async Task<ExecutionResult> Exec(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }
}
