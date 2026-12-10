using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> as amended on 30 Nov 2026 (#194 item 59, "refuse rather than guess"),
/// vendors: a vendor is created with a stated VAT treatment (T34); an EU vendor has a foreign VAT number (T37, the
/// Estonian pack's validator); and on PostgreSQL (needs Docker), a vendor stored before treatments existed has none,
/// so its purchase lines without a category are refused until a person sets one (T35, T39).
/// </summary>
public sealed class VendorVatRefuseRatherThanGuessTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    // Codes and rules the amended spec names (decisions 5, 11 and 15); no constants exist for them yet.
    private const string VendorTreatmentRequired = "vendor.vat-treatment-required";
    private const string TreatmentRequiredRule = "vat-treatment-required";
    private const string EuPartyEstonianVatNumber = "localization.ee.eu-party-estonian-vat-number";
    private const string EuPartyEstonianVatNumberRule = "eu-needs-foreign-vat-number";

    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static PurchaseLine Defaulted(decimal quantity, decimal unitPrice, string account, string description) =>
        new(description, quantity, unitPrice, account, TaxCategory: null, ProductGroup: EstonianPostingGroups.Goods);

    /// <summary>Spec P21 with product group GOODS and no categories (T19).</summary>
    private static PostPurchaseInvoice P21Defaulted(string vendorInvoiceNo = "A-1001") =>
        new(Id(), VendorV, vendorInvoiceNo, Nov3, Nov5, [Defaulted(2m, 150.00m, EstonianAccounts.Purchases, "Paper"), Defaulted(1m, 40.00m, OtherExpenses, "Courier")]);

    private static PartyVatTreatment? TreatmentOf(VendorState state) => state.VatTreatment;

    // --- T34 ----------------------------------------------------------------------------------------------------

    [Fact]
    public void T34_a_vendor_created_with_a_null_treatment_is_refused_on_the_field_with_a_suggestion_and_nothing_is_saved()
    {
        // [SCENARIO] T34, decision 5 (#194 item 59.1).
        var result = WithPack().When(NewVendor() with { VatTreatment = null }).ThenRefused(VendorTreatmentRequired, "vatTreatment");

        var error = Error(result, VendorTreatmentRequired);
        Assert.Equal(TreatmentRequiredRule, error.Rule);
        Assert.Equal("vendor.create", error.Suggestion?.Command);
        Assert.Null(result.Kernel.State<VendorState>(V));
    }

    // --- T37 ----------------------------------------------------------------------------------------------------

    [Fact]
    public void T37_an_eu_vendor_with_an_estonian_vat_number_is_refused_on_create_and_on_update()
    {
        // [SCENARIO] T37, decision 15 (#194 item 59.5): reverse-charging a purchase from an Estonian VAT payer would
        // self-assess VAT the supplier already charges.
        var create = WithPack()
            .When(NewVendorW() with { VatNumber = "ee100000002" })
            .ThenRefused(EuPartyEstonianVatNumber, "vatTreatment");
        Assert.Equal(EuPartyEstonianVatNumberRule, Error(create, EuPartyEstonianVatNumber).Rule);
        Assert.NotNull(Error(create, EuPartyEstonianVatNumber).Suggestion);
        Assert.Null(create.Kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW)));

        // V is domestic with EE100000002: it may not become eu.
        var toEu = WithVendor().When(new UpdateVendor(Id(), VendorV, VatTreatment: PartyVatTreatment.Eu)).ThenRefused(EuPartyEstonianVatNumber, "vatTreatment");
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, TreatmentOf(toEu.Kernel.State<VendorState>(V)!));

        // W is eu: it may not take an EE number.
        WithVendors()
            .When(new UpdateVendor(Id(), VendorW, VatNumber: Optional.Of("EE100000009")))
            .ThenRefused(EuPartyEstonianVatNumber, "vatNumber");
    }

    [Fact]
    public void T37_an_eu_vendor_with_a_foreign_vat_number_is_created_eu()
    {
        var result = WithPack().When(NewVendorW());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, TreatmentOf(result.Kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW))!));
    }

    // --- T35 / T39 on PostgreSQL ----------------------------------------------------------------------------------

    [Fact]
    public async Task T35_T39_a_vendor_stored_before_treatments_has_none_and_its_defaulted_lines_are_refused_until_one_is_set()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewVendor());
        await StripTreatmentAsync(database, V);

        Assert.Null(PurchaseVatFromItemTests.Boxed(TreatmentOf(await StateAsync(pg))));

        var plan = CommandPlan.Of(P21Defaulted());
        var simulated = await pg.SimulateAsync(TestContexts.Default, plan, Ct);
        var refused = await pg.ExecuteAsync(TestContexts.Default, plan, Ct);
        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == VendorTreatmentRequired && e.Field == "lines[0].taxCategory");
        Assert.Equal(TreatmentRequiredRule, error.Rule);
        Assert.Equal("vendor.update", error.Suggestion?.Command);
        Assert.Equal(Json(refused.Errors), Json(simulated.Errors));

        // P21 as it is (categories named) posts exactly as before.
        var named = Assert.Single((await Exec(pg, P21Invoice(vendorInvoiceNo: "A-1001"))).Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());
        Assert.Equal(81.60m, named.Tax);
        Assert.All(named.Lines, l => Assert.Null(l.TaxDefault));

        // A rename keeps no treatment; setting domestic lets the defaulted lines post as T19.
        await Exec(pg, new UpdateVendor(Id(), VendorV, "Kontoritarbed AS"));
        Assert.Null(PurchaseVatFromItemTests.Boxed(TreatmentOf(await StateAsync(pg))));
        await Exec(pg, new UpdateVendor(Id(), VendorV, VatTreatment: PartyVatTreatment.Domestic));
        var defaulted = Assert.Single((await Exec(pg, P21Defaulted("A-1002"))).Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());
        Assert.Equal(81.60m, defaulted.Tax);
        Assert.All(defaulted.Lines, l => Assert.Equal(
            (EstonianTaxCategories.Standard, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic)),
            (l.TaxCategory, l.TaxDefault)));
    }

    private static async Task<VendorState> StateAsync(PostgresKernel pg) =>
        Assert.IsType<VendorState>((await pg.GetStateAsync(TestContexts.Default.Tenant, V, Ct))?.State);

    /// <summary>Makes the vendor's current state row look like one stored before treatments existed (test setup only).</summary>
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
