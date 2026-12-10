using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Localization.EE.Tests.EstonianHistoryKit;
using static NewDay.Localization.EE.Tests.EstonianProductsVatPackTests;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/ee-products-vat-mapping.md (#599), "How companies get it" and scenarios EG11–EG13: a company on pack
/// version 21 meets version 22. The general setups EU × PRODUCTS and FOREIGN × PRODUCTS are Additive (the worker adds
/// them at once, never over the company's own); the mapping steps are Modifying (they wait for a person) and guarded:
/// each runs only where the mapping is exactly version 7's, and is skipped where the company changed it, so the pack
/// never overwrites a company's own mapping. Without inventory nothing of version 22 applies.
/// </summary>
public sealed class EstonianProductsVatUpdateTests
{
    private const string Products = EstonianPostingGroups.Products;

    private const string MappingEu = "tax-treatment-mapping-products:eu";

    private const string MappingNonEu = "tax-treatment-mapping-products:non-eu";

    private const string SetupEu = "general-posting-setup:EU:PRODUCTS";

    private const string SetupForeign = "general-posting-setup:FOREIGN:PRODUCTS";

    private static readonly Guid N = new("00000000-0000-4000-8000-000000599e11");

    private static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>The company's own non-eu mapping of EG11: version 7's rows plus PRODUCTS sales STANDARD → ZERO.</summary>
    private static TaxTreatmentMappingRow[] OwnNonEu() =>
        [.. Version7Rows(PartyVatTreatment.NonEu), new(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.Zero, Products)];

    /// <summary>A company on 21 with <paramref name="modules"/>, after <paramref name="tenant"/>'s own commands.</summary>
    private static InMemoryKernel On21(string modules, params Command[] tenant)
    {
        var kernel = OnVersion(21, modules, rename1500: false);
        Given(kernel, Person, tenant);
        return kernel;
    }

    private static ExecutionResult WorkerRun(InMemoryKernel kernel) => Run(kernel, SystemRun(21, 22), Additions());

    private static ExecutionResult PersonAccepts(InMemoryKernel kernel) => Run(kernel, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));

    private static CountryPackAdditionsApplied AdditionsApplied(ExecutionResult result) =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());

    private static SetTaxTreatmentMapping[] MappingCommands(ExecutionResult result) => [.. result.Steps.Select(s => s.Command).OfType<SetTaxTreatmentMapping>()];

    private static string Rows(TaxTreatmentMappingState? mapping) => Json(mapping?.Rows.ToArray());

    // ---------------------------------------------------------------- EG11

    [Fact]
    public async Task EG11_the_worker_adds_both_general_setups_at_once_and_holds_only_the_eu_mapping_step()
    {
        // [SCENARIO] EG11, first half: eu is version 7's, non-eu is the company's own (PRODUCTS → ZERO).
        var kernel = On21("inventory", new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.NonEu, OwnNonEu()));
        var eu = Rows(Mapping(kernel, PartyVatTreatment.Eu));

        var result = WorkerRun(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        var applied = AdditionsApplied(result);
        Assert.Equal((Ee, 22, 21), (applied.PackCode, applied.Version, applied.FromVersion));
        Assert.Equal([MappingEu], applied.Held);
        Assert.Equal([("posting.set-general-setup", 2)], applied.Added.Select(a => (a.Command, a.Count)));
        Assert.Equal(
            [(EstonianPostingGroups.EuropeanUnion, Products), (EstonianPostingGroups.Foreign, Products)],
            result.Steps.Select(s => s.Command).OfType<SetGeneralPostingSetup>().Select(c => (c.BusinessGroup, c.ProductGroup)).Order());
        Assert.Empty(MappingCommands(result));

        foreach (var group in new[] { EstonianPostingGroups.EuropeanUnion, EstonianPostingGroups.Foreign })
        {
            Assert.Equal((EstonianAccounts.Revenue, EstonianAccounts.CostOfProductsSold), (Setup(kernel, group)!.SalesAccount, Setup(kernel, group)!.PurchaseAccount));
        }

        // Nothing changed the mappings yet; the eu step waits for a person, the non-eu step is skipped (not even proposed).
        Assert.Equal(eu, Rows(Mapping(kernel, PartyVatTreatment.Eu)));
        Assert.Equal(1, Mapping(kernel, PartyVatTreatment.Eu)!.Version);
        Assert.Equal(Json(OwnNonEu()), Rows(Mapping(kernel, PartyVatTreatment.NonEu)));
        Assert.Equal([(MappingEu, false)], await PlanAsync(kernel));
        var state = Applied(kernel)!;
        Assert.Equal((21, 21, 22), (state.Version, state.Auto!.FromVersion, state.Auto.Version));
    }

    [Fact]
    public void EG11_after_a_person_accepts_eu_is_the_12_row_table_and_the_companys_own_non_eu_mapping_stays()
    {
        // [SCENARIO] EG11, second half.
        var kernel = On21("inventory", new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.NonEu, OwnNonEu()));
        var nonEuVersion = Mapping(kernel, PartyVatTreatment.NonEu)!.Version;
        Assert.True(WorkerRun(kernel).Committed);

        var accepted = PersonAccepts(kernel);

        Assert.True(accepted.Committed, Json(accepted.Errors));
        Assert.Equal([PartyVatTreatment.Eu], MappingCommands(accepted).Select(c => c.Treatment));
        var eu = Mapping(kernel, PartyVatTreatment.Eu)!;
        Assert.Equal(2, eu.Version);
        AssertVersion22Table(PartyVatTreatment.Eu, eu.Rows);

        var nonEu = Mapping(kernel, PartyVatTreatment.NonEu)!;
        Assert.Equal(nonEuVersion, nonEu.Version);
        Assert.Equal(Json(OwnNonEu()), Json(nonEu.Rows.ToArray()));
        Assert.Contains(nonEu.Rows, r => r is { ProductGroup: Products, Category: EstonianTaxCategories.Standard, EffectiveCategory: EstonianTaxCategories.Zero });
        Assert.DoesNotContain(nonEu.Rows, r => r.ProductGroup == Products && r.EffectiveCategory == EstonianTaxCategories.Export);
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Fact]
    public void EG11_a_general_setup_the_company_already_has_is_kept()
    {
        // [SCENARIO] EG11: "unless the company has them". The company set EU × PRODUCTS itself, to 3000 / 4000.
        var kernel = On21("inventory", new SetGeneralPostingSetup(Guid.NewGuid(), EstonianPostingGroups.EuropeanUnion, Products, EstonianAccounts.Revenue, EstonianAccounts.Purchases));
        var own = Json(Setup(kernel, EstonianPostingGroups.EuropeanUnion));

        var result = WorkerRun(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([("posting.set-general-setup", 1)], AdditionsApplied(result).Added.Select(a => (a.Command, a.Count)));
        Assert.Equal([EstonianPostingGroups.Foreign], result.Steps.Select(s => s.Command).OfType<SetGeneralPostingSetup>().Select(c => c.BusinessGroup));
        Assert.Equal(own, Json(Setup(kernel, EstonianPostingGroups.EuropeanUnion)));
        Assert.Equal(EstonianAccounts.Purchases, Setup(kernel, EstonianPostingGroups.EuropeanUnion)!.PurchaseAccount);

        Assert.True(PersonAccepts(kernel).Committed);
        Assert.Equal(own, Json(Setup(kernel, EstonianPostingGroups.EuropeanUnion)));
    }

    [Fact]
    public void With_both_mappings_as_version_7_made_them_both_steps_wait_and_a_person_gets_12_and_10_rows()
    {
        // "How companies get it": the control case of EG11, neither mapping changed by the company.
        var kernel = On21("inventory+orders+manufacturing");

        var additions = WorkerRun(kernel);

        Assert.Equal([MappingEu, MappingNonEu], AdditionsApplied(additions).Held.Order(StringComparer.Ordinal));
        Assert.Equal(1, Mapping(kernel, PartyVatTreatment.Eu)!.Version);
        Assert.Equal(1, Mapping(kernel, PartyVatTreatment.NonEu)!.Version);
        Assert.Equal(21, Applied(kernel)!.Version);

        var accepted = PersonAccepts(kernel);

        Assert.True(accepted.Committed, Json(accepted.Errors));
        Assert.All(accepted.Steps, s => Assert.Empty(s.JournalEntries));
        foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
        {
            var mapping = Mapping(kernel, treatment)!;
            Assert.Equal(2, mapping.Version);
            AssertVersion22Table(treatment, mapping.Rows);
        }

        Assert.Equal(22, Applied(kernel)!.Version);
    }

    public static TheoryData<string> Edits() => new() { "row-removed", "row-added", "own-products-row", "single-row" };

    /// <summary>An eu mapping the company changed itself: never exactly version 7's rows.</summary>
    private static TaxTreatmentMappingRow[] EditedEu(string edit)
    {
        var v7 = Version7Rows(PartyVatTreatment.Eu);
        return edit switch
        {
            "row-removed" => [.. v7.Where(r => r.Category != EstonianTaxCategories.Press)],
            "row-added" => [.. v7, new(TaxDirection.Sales, EstonianTaxCategories.Accommodation, EstonianTaxCategories.Standard, EstonianPostingGroups.Services)],
            "own-products-row" => [.. v7, new(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.Standard, Products)],
            "single-row" => [new(TaxDirection.Sales, EstonianTaxCategories.Standard, EstonianTaxCategories.Zero)],
            _ => throw new ArgumentOutOfRangeException(nameof(edit)),
        };
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public async Task The_pack_never_overwrites_an_eu_mapping_the_company_changed(string edit)
    {
        // "How companies get it": skipped when the company has changed its mapping; it maps PRODUCTS itself.
        var kernel = On21("inventory", new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.Eu, EditedEu(edit)));
        var own = Rows(Mapping(kernel, PartyVatTreatment.Eu));
        var version = Mapping(kernel, PartyVatTreatment.Eu)!.Version;

        var additions = WorkerRun(kernel);

        Assert.DoesNotContain(MappingEu, AdditionsApplied(additions).Held);
        Assert.Equal([MappingNonEu], AdditionsApplied(additions).Held);
        Assert.DoesNotContain(await PlanAsync(kernel), p => p.Key == MappingEu);

        var accepted = PersonAccepts(kernel);

        Assert.True(accepted.Committed, edit + ": " + Json(accepted.Errors));
        Assert.DoesNotContain(MappingCommands(accepted), c => c.Treatment == PartyVatTreatment.Eu);
        Assert.Equal(own, Rows(Mapping(kernel, PartyVatTreatment.Eu)));
        Assert.Equal(version, Mapping(kernel, PartyVatTreatment.Eu)!.Version);
        AssertVersion22Table(PartyVatTreatment.NonEu, Mapping(kernel, PartyVatTreatment.NonEu)!.Rows);
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Fact]
    public void An_eu_mapping_the_company_changes_after_the_step_was_held_is_not_overwritten_when_a_person_accepts()
    {
        // "How companies get it": never overwrites a company's own mapping, also when the company edits it between the
        // worker holding the step (eu was version 7's then) and the person accepting the update (a stale read).
        var kernel = On21("inventory");
        Assert.Contains(MappingEu, AdditionsApplied(WorkerRun(kernel)).Held);
        Given(kernel, Person, new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.Eu, EditedEu("row-removed")));
        var own = Rows(Mapping(kernel, PartyVatTreatment.Eu));
        var version = Mapping(kernel, PartyVatTreatment.Eu)!.Version;

        var accepted = PersonAccepts(kernel);

        Assert.True(accepted.Committed, Json(accepted.Errors));
        Assert.DoesNotContain(MappingCommands(accepted), c => c.Treatment == PartyVatTreatment.Eu);
        Assert.Equal(own, Rows(Mapping(kernel, PartyVatTreatment.Eu)));
        Assert.Equal(version, Mapping(kernel, PartyVatTreatment.Eu)!.Version);
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Fact]
    public void A_mapping_that_already_has_the_version_22_rows_is_skipped_as_complete_and_not_set_again()
    {
        // "How companies get it": skipped (complete) when the mapping already has those rows, e.g. a company that mapped
        // PRODUCTS itself exactly as the pack does. Nothing waits for it, and no new mapping version is made.
        var table = (SetTaxTreatmentMapping)EstonianSetup.Pack.Steps.Single(s => s.Key == MappingEu).Create(Guid.NewGuid());
        var kernel = On21("inventory", table);
        var version = Mapping(kernel, PartyVatTreatment.Eu)!.Version;

        var additions = WorkerRun(kernel);
        var accepted = PersonAccepts(kernel);

        Assert.Equal([MappingNonEu], AdditionsApplied(additions).Held);
        Assert.DoesNotContain(MappingCommands(accepted), c => c.Treatment == PartyVatTreatment.Eu);
        Assert.Equal(version, Mapping(kernel, PartyVatTreatment.Eu)!.Version);
        AssertVersion22Table(PartyVatTreatment.Eu, Mapping(kernel, PartyVatTreatment.Eu)!.Rows);
    }

    [Fact]
    public void Accepting_twice_changes_nothing_the_second_time()
    {
        // Idempotent: once on 22, a second apply has nothing to set; the mappings keep version 2.
        var kernel = On21("inventory");
        Assert.True(WorkerRun(kernel).Committed);
        Assert.True(PersonAccepts(kernel).Committed);
        var before = (Rows(Mapping(kernel, PartyVatTreatment.Eu)), Rows(Mapping(kernel, PartyVatTreatment.NonEu)), kernel.Log.Count);

        var again = kernel.Execute(Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));

        Assert.DoesNotContain(again.Steps, s => s.Command is SetTaxTreatmentMapping or SetGeneralPostingSetup);
        Assert.Equal(before.Item1, Rows(Mapping(kernel, PartyVatTreatment.Eu)));
        Assert.Equal(before.Item2, Rows(Mapping(kernel, PartyVatTreatment.NonEu)));
        Assert.Equal((2L, 2L), (Mapping(kernel, PartyVatTreatment.Eu)!.Version, Mapping(kernel, PartyVatTreatment.NonEu)!.Version));
    }

    // ---------------------------------------------------------------- EG12

    [Fact]
    public async Task EG12_without_inventory_the_update_adds_no_PRODUCTS_rows_or_setups_and_completes()
    {
        // [SCENARIO] EG12: PRODUCTS does not exist, so neither do its rows and setups; nothing waits.
        var kernel = On21("none");
        var eu = Rows(Mapping(kernel, PartyVatTreatment.Eu));
        var nonEu = Rows(Mapping(kernel, PartyVatTreatment.NonEu));

        var result = WorkerRun(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        var applied = AdditionsApplied(result);
        Assert.Empty(applied.Held);
        Assert.DoesNotContain(result.Steps, s => s.Command is SetTaxTreatmentMapping or SetGeneralPostingSetup);
        Assert.Equal(22, Applied(kernel)!.Version);
        Assert.Empty(await PlanAsync(kernel));
        Assert.Equal((eu, nonEu), (Rows(Mapping(kernel, PartyVatTreatment.Eu)), Rows(Mapping(kernel, PartyVatTreatment.NonEu))));
        Assert.Equal((1L, 1L), (Mapping(kernel, PartyVatTreatment.Eu)!.Version, Mapping(kernel, PartyVatTreatment.NonEu)!.Version));
        Assert.Null(Setup(kernel, EstonianPostingGroups.EuropeanUnion));
        Assert.Null(Setup(kernel, EstonianPostingGroups.Foreign));
    }

    [Fact]
    public void EG12_a_person_applying_22_without_inventory_runs_no_v22_step()
    {
        // [SCENARIO] EG12 by the person's path instead of the worker's.
        var kernel = On21("none");

        var result = PersonAccepts(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.DoesNotContain(result.Steps, s => s.Command is SetTaxTreatmentMapping or SetGeneralPostingSetup);
        Assert.Equal(22, Applied(kernel)!.Version);
        Assert.DoesNotContain(Mapping(kernel, PartyVatTreatment.Eu)!.Rows, r => r.ProductGroup == Products);
    }

    // ---------------------------------------------------------------- EG13

    [Fact]
    public void EG13_before_the_person_accepts_a_PRODUCTS_line_to_N_is_still_refused_and_after_it_posts_EU_GOODS()
    {
        // [SCENARIO] EG13: a modifying step changes nothing until accepted, even though the general setups are there.
        var kernel = On21("inventory",
            new SetTaxTreatmentMapping(Guid.NewGuid(), PartyVatTreatment.NonEu, OwnNonEu()),
            new CreateCustomer(Guid.NewGuid(), N, "Suomi Tuote Oy", EstonianPostingGroups.EuropeanUnion, 30, null, "FI12345678", "Mannerheimintie 1, Helsinki", PartyVatTreatment.Eu));
        Assert.True(WorkerRun(kernel).Committed);
        Assert.NotNull(Setup(kernel, EstonianPostingGroups.EuropeanUnion));
        PostSalesInvoice Invoice() => new(Guid.NewGuid(), N, new DateOnly(2026, 12, 10), [new SalesLine("Product", 2m, 500.00m, Products)]);

        var before = kernel.Execute(Person, CommandPlan.Of(Invoice()));

        Assert.False(before.Committed);
        var error = Assert.Single(before.Errors);
        Assert.Equal((FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory"), (error.Code, error.Field));

        Assert.True(PersonAccepts(kernel).Committed);
        var after = kernel.Execute(Person, CommandPlan.Of(Invoice()));

        Assert.True(after.Committed, Json(after.Errors));
        var line = Assert.Single(Assert.Single(after.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Lines);
        Assert.Equal((EstonianTaxCategories.EuGoods, 0m), (line.TaxCategory, line.TaxAmount));
    }
}
