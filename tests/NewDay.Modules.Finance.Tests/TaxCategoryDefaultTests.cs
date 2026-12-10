using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Resolves one line's tax category the way a posting handler does (<see cref="TaxCategoryDefaults.Resolve"/>).</summary>
[ContractName("testdefault.resolve")]
public sealed record ResolveLineCategory(Guid CommandId, string? LineCategory, string? ProductGroup, PartyVatTreatment Treatment, TaxDirection Direction) : Command(CommandId);

[ContractName("testdefault.resolved")]
public sealed record LineCategoryResolved(string Category, TaxCategoryDefault? Default) : Event;

public sealed record LineCategoryState(string Category, TaxCategoryDefault? Default);

/// <summary>A stand-in for a document module: turns the resolver's answer into an event or a refusal.</summary>
public sealed class DefaultResolverModule : IModule
{
    public const string CategoryField = "lines[0].taxCategory";
    public const string ProductGroupField = "lines[0].productGroup";

    public string Name => "testdefault";

    public static StreamId Doc(Guid commandId) => StreamId.For("testdefault.doc", commandId);

    public void Register(IModuleBuilder builder) => builder
        .Event<LineCategoryResolved>()
        .Projection<LineCategoryState>("testdefault.doc", (_, e) => e is LineCategoryResolved r ? new LineCategoryState(r.Category, r.Default) : null)
        .Handle<ResolveLineCategory>((c, reads) =>
        {
            var resolution = TaxCategoryDefaults.Resolve(reads.Context.Company, c.LineCategory, c.ProductGroup, c.Treatment, c.Direction, CategoryField, ProductGroupField, reads);
            return resolution.Error is { } error
                ? Decision.Refuse(error)
                : Decision.Emit(Doc(c.CommandId), new LineCategoryResolved(resolution.Category!, resolution.Default));
        });
}

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> T1–T4 and the mapping invariant: a product posting group carries a default
/// tax category (versioned with the group), a non-domestic VAT treatment has a mapping the pack ships, and the pure
/// resolver gives a line its own category, or the group's default as is for a domestic party and mapped otherwise.
/// Country-neutral test data: categories STD (24%), RED (9%), RCS (reverse charge by the buyer, for sales rows), RCP (self-assessed reverse charge, for purchase rows), ZER (0%); groups SERV and GOOD
/// defaulting to STD, BARE without a default.
/// </summary>
public sealed class TaxCategoryDefaultTests
{
    private static readonly TaxPointRule Supply = new(TaxPointBasis.SupplyDate);

    private static readonly TaxTreatmentMappingRow[] EuRows =
    [
        new(TaxDirection.Sales, "STD", "RCS"),
        new(TaxDirection.Sales, "STD", "ZER", "GOOD"),
        new(TaxDirection.Purchase, "STD", "RCP"),
    ];

    private static Command[] Categories() =>
    [
        new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [new TaxRate(new DateOnly(2025, 1, 1), 24m)], Supply),
        new CreateTaxCategory(Id(), "RED", "Reduced", TaxTreatment.Normal, [new TaxRate(new DateOnly(2025, 1, 1), 9m)], Supply),
        // Spec decision 13: a sales row may map to a reverse charge the buyer self-assesses (RCS, no accounts, like
        // EU-SERVICES), not to one the company self-assesses; a purchase row's reverse-charge target needs both a
        // deductible and a reverse-charge payable account (RCP, like RC-PURCHASE).
        new CreateTaxCategory(Id(), "RCS", "Reverse charge (buyer)", TaxTreatment.ReverseCharge, [], Supply),
        NewAccount("1310"),
        NewAccount("2411", AccountCategory.Liability),
        new CreateTaxCategory(Id(), "RCP", "Reverse charge (self-assessed)", TaxTreatment.ReverseCharge, [new TaxRate(new DateOnly(2025, 1, 1), 24m)], Supply, DeductibleAccount: "1310", ReverseChargePayableAccount: "2411"),
        new CreateTaxCategory(Id(), "ZER", "Zero", TaxTreatment.ZeroRated, [], Supply),
    ];

    private static Command[] Groups() =>
    [
        new CreateProductPostingGroup(Id(), "SERV", "Services", "STD"),
        new CreateProductPostingGroup(Id(), "GOOD", "Goods", "STD"),
        new CreateProductPostingGroup(Id(), "BARE", "No default"),
    ];

    private static Scenario WithCategories() => WithCompany(new DefaultResolverModule()).GivenExecuted(Categories());

    private static Scenario WithSetup() => WithCategories().GivenExecuted(Groups()).GivenExecuted(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, EuRows));

    private static StreamId Group(string code) => FinanceStreams.ProductPostingGroup(Company, code);

    private static ResolveLineCategory Line(string? category, string? group, PartyVatTreatment treatment = PartyVatTreatment.Domestic, TaxDirection direction = TaxDirection.Sales) =>
        new(Id(), category, group, treatment, direction);

    private static LineCategoryResolved Resolved(ScenarioResult result) =>
        Assert.IsType<LineCategoryResolved>(Assert.Single(result.Executed.Events).Event);

    // --- T1 posting.create-product-group with a default ----------------------------------------------------------

    [Fact]
    public void T1_a_product_group_created_with_a_default_tax_category_carries_it_in_its_event_and_state()
    {
        // [SCENARIO] T1: the default is part of version 1 of the group (versioned master data, decision 1).
        WithCategories()
            .When(new CreateProductPostingGroup(Id(), "SERV", "Services", "STD"))
            .ThenEventsIn(Group("SERV"), new ProductPostingGroupCreated("SERV", "Services", "STD"))
            .ThenState(Group("SERV"), new ProductPostingGroupState("SERV", "Services", 1, "STD"));
    }

    [Fact]
    public void T1_a_default_tax_category_that_does_not_exist_is_refused_on_its_field()
    {
        // [SCENARIO] T1: a default that names nothing would only fail later, at the first posting.
        WithCategories()
            .When(new CreateProductPostingGroup(Id(), "SERV", "Services", "NOPE"))
            .ThenRefused(FinanceErrors.TaxCategoryNotFound, "defaultTaxCategory");
    }

    [Fact]
    public void T1_a_group_created_without_a_default_has_none()
    {
        WithCategories()
            .When(new CreateProductPostingGroup(Id(), "SERV", "Services"))
            .ThenState(Group("SERV"), new ProductPostingGroupState("SERV", "Services", 1, null));
    }

    // --- T2 posting.update-product-group ------------------------------------------------------------------------

    [Fact]
    public void T2_changing_the_default_makes_version_2_with_the_whole_group()
    {
        WithSetup()
            .When(new UpdateProductPostingGroup(Id(), "SERV", DefaultTaxCategory: Optional.Of("RED")))
            .ThenEventsIn(Group("SERV"), new ProductPostingGroupUpdated("SERV", 2, "Services", "RED"))
            .ThenState(Group("SERV"), new ProductPostingGroupState("SERV", "Services", 2, "RED"));
    }

    [Fact]
    public void T2_a_default_left_out_is_kept_when_the_description_changes()
    {
        // [SCENARIO] T2: left out keeps (slice-1-hardening H8), so renaming a group never drops its VAT default.
        WithSetup()
            .When(new UpdateProductPostingGroup(Id(), "SERV", "Teenused"))
            .ThenState(Group("SERV"), new ProductPostingGroupState("SERV", "Teenused", 2, "STD"));
    }

    [Fact]
    public void T2_an_explicit_null_clears_the_default()
    {
        WithSetup()
            .When(new UpdateProductPostingGroup(Id(), "SERV", DefaultTaxCategory: Optional.Clear<string?>()))
            .ThenEventsIn(Group("SERV"), new ProductPostingGroupUpdated("SERV", 2, "Services", null))
            .ThenState(Group("SERV"), new ProductPostingGroupState("SERV", "Services", 2, null));
    }

    [Fact]
    public void T2_setting_the_same_default_again_emits_nothing_and_an_unknown_one_is_refused()
    {
        WithSetup().When(new UpdateProductPostingGroup(Id(), "SERV", DefaultTaxCategory: Optional.Of("STD"))).ThenNoEvents();
        WithSetup()
            .When(new UpdateProductPostingGroup(Id(), "SERV", DefaultTaxCategory: Optional.Of("NOPE")))
            .ThenRefused(FinanceErrors.TaxCategoryNotFound, "defaultTaxCategory");
    }

    // --- T3 tax.set-treatment-mapping ---------------------------------------------------------------------------

    [Fact]
    public void T3_setting_a_treatment_mapping_emits_version_1_with_the_rows()
    {
        WithCategories()
            .GivenExecuted(Groups())
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, EuRows))
            .ThenEventsIn(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingSet(PartyVatTreatment.Eu, 1, EuRows))
            .ThenState(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingState(PartyVatTreatment.Eu, EuRows, 1));
    }

    [Fact]
    public void T3_the_same_rows_again_emit_nothing_and_other_rows_make_version_2()
    {
        WithSetup().When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, EuRows)).ThenNoEvents();

        TaxTreatmentMappingRow[] other = [new(TaxDirection.Sales, "STD", "ZER")];
        WithSetup()
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, other))
            .ThenEventsIn(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingSet(PartyVatTreatment.Eu, 2, other));
    }

    [Theory]
    [InlineData("NOPE", "RCS", null, "tax.category-not-found", "rows[0].category")]
    [InlineData("STD", "NOPE", null, "tax.category-not-found", "rows[0].effectiveCategory")]
    [InlineData("STD", "RCS", "NOPE", "posting.group-not-found", "rows[0].productGroup")]
    public void T3_a_row_naming_unknown_setup_is_refused_on_its_field(string category, string effective, string? group, string code, string field)
    {
        WithCategories()
            .GivenExecuted(Groups())
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.NonEu, [new(TaxDirection.Sales, category, effective, group)]))
            .ThenRefused(code, field);
    }

    [Fact]
    public void T3_two_rows_for_the_same_direction_category_and_group_are_refused_on_the_second()
    {
        // [SCENARIO] T3: the rule "most specific row wins" needs at most one row per key; two would make the result
        // depend on row order.
        WithCategories()
            .GivenExecuted(Groups())
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [new(TaxDirection.Sales, "STD", "RCS"), new(TaxDirection.Sales, "STD", "ZER")]))
            .ThenRefused(FinanceErrors.TaxMappingDuplicate, "rows[1]");
    }

    [Fact]
    public void T3_the_domestic_treatment_has_no_mapping()
    {
        // [SCENARIO] T3, decision 6: domestic always uses the group's default as it is.
        WithCategories()
            .GivenExecuted(Groups())
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Domestic, [new(TaxDirection.Sales, "STD", "RED")]))
            .ThenRefused(FinanceErrors.TaxTreatmentInvalid, "treatment");
    }

    [Theory]
    [InlineData(TaxDirection.Sales, "RCP", "sales-no-self-assessed-reverse-charge")]
    [InlineData(TaxDirection.Purchase, "ZER", "purchase-needs-deductible-account")]
    [InlineData(TaxDirection.Purchase, "RCD", "purchase-needs-reverse-charge-payable-account")]
    public void T3_a_row_whose_effective_category_does_not_fit_its_direction_is_refused_and_nothing_is_saved(TaxDirection direction, string effective, string rule)
    {
        // [SCENARIO] Decision 13 with country-neutral data: a sales row must not self-assess (RCP has a reverse-charge
        // payable account); a purchase row needs a deductible account, and a reverse-charge one also its payable
        // account (RCD has only the deductible one), so a missing account is caught when the mapping is written.
        var result = WithSetup()
            .GivenExecuted(new CreateTaxCategory(Id(), "RCD", "Reverse charge, deductible only", TaxTreatment.ReverseCharge, [new TaxRate(new DateOnly(2025, 1, 1), 24m)], Supply, DeductibleAccount: "1310"))
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [new(TaxDirection.Sales, "RED", "RCS"), new(direction, "STD", effective, "SERV")]))
            .ThenRefused(FinanceErrors.TaxMappingCategoryInvalid, "rows[1].effectiveCategory")
            .ThenState(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingState(PartyVatTreatment.Eu, EuRows, 1));

        Assert.Equal(rule, Error(result, FinanceErrors.TaxMappingCategoryInvalid).Rule);
        Assert.DoesNotContain(result.Executed.Errors, e => e.Field == "rows[0].effectiveCategory");
    }

    // --- T45 exempt to exempt on purchase rows (decision 13 as amended 1 Dec, #194 item 84) ----------------------

    /// <summary>The setup plus EXM and EX2 (exempt, no rates, no tax accounts, like a domestic exempt category) and FIN (defaulting to EXM).</summary>
    private static Scenario WithExempt() => WithSetup().GivenExecuted(
        new CreateTaxCategory(Id(), "EXM", "Exempt", TaxTreatment.Exempt, [], Supply),
        new CreateTaxCategory(Id(), "EX2", "Exempt (insurance)", TaxTreatment.Exempt, [], Supply),
        new CreateProductPostingGroup(Id(), "FIN", "Financial services", "EXM"));

    [Theory]
    [InlineData(PartyVatTreatment.Eu, "EXM", null)]
    [InlineData(PartyVatTreatment.NonEu, "EXM", null)]
    [InlineData(PartyVatTreatment.Eu, "EXM", "FIN")]
    [InlineData(PartyVatTreatment.NonEu, "EX2", null)]
    public void T45_a_purchase_row_from_an_exempt_category_to_an_exempt_one_needs_no_tax_account(PartyVatTreatment treatment, string effective, string? group)
    {
        // [SCENARIO] T45, decision 13 (#194 item 84): an exempt service bought abroad stays exempt; there is no input VAT
        // to deduct, so the target needs no deductible account, as a domestic exempt purchase needs none. Open question
        // 16: the rule reads treatments, so EXM -> EX2 (another exempt category) is valid too.
        TaxTreatmentMappingRow[] rows = [new(TaxDirection.Purchase, "STD", "RCP"), new(TaxDirection.Purchase, "EXM", effective, group)];

        var result = WithExempt().When(new SetTaxTreatmentMapping(Id(), treatment, rows));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(rows, result.Kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment))!.Rows);
    }

    [Theory]
    [InlineData("ZER", "ZER")]
    [InlineData("STD", "EXM")]
    [InlineData("ZER", "EXM")]
    [InlineData("EXM", "ZER")]
    public void T45_other_purchase_rows_to_a_category_without_a_deductible_account_stay_refused(string category, string effective)
    {
        // [SCENARIO] T45, decision 13: ZER -> ZER stays refused (#194 item 84); STD -> EXM would drop the reverse charge on
        // a taxable service bought abroad, so only exempt -> exempt is let through (open question 16 (c) refused).
        var result = WithExempt()
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [new(TaxDirection.Purchase, "STD", "RCP", "SERV"), new(TaxDirection.Purchase, category, effective)]))
            .ThenRefused(FinanceErrors.TaxMappingCategoryInvalid, "rows[1].effectiveCategory")
            .ThenState(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingState(PartyVatTreatment.Eu, EuRows, 1));

        Assert.Equal("purchase-needs-deductible-account", Error(result, FinanceErrors.TaxMappingCategoryInvalid).Rule);
        Assert.DoesNotContain(result.Executed.Errors, e => e.Field == "rows[0].effectiveCategory");
    }

    [Theory]
    [InlineData("EXM")]
    [InlineData("ZER")]
    public void T45_a_normal_category_may_not_map_to_an_untaxed_one_even_when_that_has_a_deductible_account(string effective)
    {
        // [SCENARIO] T45, decision 13 as amended after the review of #268: purchase rows are checked by treatment, not
        // only by accounts. tax.update-category accepts a deductible account on EXM or ZER; STD -> EXM / ZER must still be
        // refused, or a taxable service bought abroad escapes self-assessment.
        var result = WithExempt()
            .GivenExecuted(new UpdateTaxCategory(Id(), effective, DeductibleAccount: "1310"))
            .When(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [new(TaxDirection.Purchase, "RED", "RCP"), new(TaxDirection.Purchase, "STD", effective, "SERV")]))
            .ThenRefused(FinanceErrors.TaxMappingCategoryInvalid, "rows[1].effectiveCategory")
            .ThenState(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Eu), new TaxTreatmentMappingState(PartyVatTreatment.Eu, EuRows, 1));

        Assert.Equal("purchase-needs-deductible-account", Error(result, FinanceErrors.TaxMappingCategoryInvalid).Rule);
        Assert.DoesNotContain(result.Executed.Errors, e => e.Field == "rows[0].effectiveCategory");
    }

    [Fact]
    public void T45_an_exempt_row_for_one_group_wins_over_the_exempt_to_exempt_row_for_any_group()
    {
        // [SCENARIO] T45 (review of #268): an exempt category may map to a reverse-charge one (decision 13); with
        // EXM -> RCP for FIN beside EXM -> EXM for any group, a FIN line gets RCP and another exempt group's line EXM.
        Scenario WithRows() => WithExempt()
            .GivenExecuted(new CreateProductPostingGroup(Id(), "INS", "Insurance", "EXM"))
            .GivenExecuted(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu,
            [
                new(TaxDirection.Purchase, "EXM", "EXM"),
                new(TaxDirection.Purchase, "EXM", "RCP", "FIN"),
            ]));

        Assert.Equal(
            new LineCategoryResolved("RCP", new TaxCategoryDefault("FIN", "EXM", PartyVatTreatment.Eu)),
            Resolved(WithRows().When(Line(null, "FIN", PartyVatTreatment.Eu, TaxDirection.Purchase))));
        Assert.Equal(
            new LineCategoryResolved("EXM", new TaxCategoryDefault("INS", "EXM", PartyVatTreatment.Eu)),
            Resolved(WithRows().When(Line(null, "INS", PartyVatTreatment.Eu, TaxDirection.Purchase))));
    }

    [Fact]
    public void T45_an_eu_purchase_line_of_a_group_defaulting_to_exempt_resolves_to_exempt_with_its_source()
    {
        // [SCENARIO] T44/T45: with the exempt row, the defaulted purchase line gets EXM and records how; the sales
        // direction is untouched (no sales row for EXM, so a sales line of FIN is refused, never left at EXM unmapped).
        Scenario WithRow() => WithExempt().GivenExecuted(new SetTaxTreatmentMapping(Id(), PartyVatTreatment.Eu, [.. EuRows, new(TaxDirection.Purchase, "EXM", "EXM")]));

        Assert.Equal(
            new LineCategoryResolved("EXM", new TaxCategoryDefault("FIN", "EXM", PartyVatTreatment.Eu)),
            Resolved(WithRow().When(Line(null, "FIN", PartyVatTreatment.Eu, TaxDirection.Purchase))));
        WithRow().When(Line(null, "FIN", PartyVatTreatment.Eu)).ThenRefused(FinanceErrors.TaxNoTreatmentMapping, DefaultResolverModule.CategoryField);
    }

    // --- T4 the resolver ----------------------------------------------------------------------------------------

    [Fact]
    public void T4_a_category_on_the_line_wins_and_is_never_mapped()
    {
        // [SCENARIO] T4, decision 3: even for an EU party whose default would map STD to RCS.
        var resolved = Resolved(WithSetup().When(Line("STD", "SERV", PartyVatTreatment.Eu)));

        Assert.Equal(new LineCategoryResolved("STD", null), resolved);
    }

    [Fact]
    public void T4_a_domestic_line_without_category_gets_the_groups_default_as_it_is()
    {
        var resolved = Resolved(WithSetup().When(Line(null, "SERV")));

        Assert.Equal(new LineCategoryResolved("STD", new TaxCategoryDefault("SERV", "STD", PartyVatTreatment.Domestic)), resolved);
    }

    [Fact]
    public void T4_an_eu_line_gets_the_mapped_category_and_a_row_for_its_group_wins_over_the_any_group_row()
    {
        // [SCENARIO] T4: SERV has only the any-group row (RCS); GOOD has its own row (ZER), which wins.
        Assert.Equal(
            new LineCategoryResolved("RCS", new TaxCategoryDefault("SERV", "STD", PartyVatTreatment.Eu)),
            Resolved(WithSetup().When(Line(null, "SERV", PartyVatTreatment.Eu))));
        Assert.Equal(
            new LineCategoryResolved("ZER", new TaxCategoryDefault("GOOD", "STD", PartyVatTreatment.Eu)),
            Resolved(WithSetup().When(Line(null, "GOOD", PartyVatTreatment.Eu))));
    }

    [Fact]
    public void T4_the_direction_of_a_row_must_match()
    {
        // [SCENARIO] T4: the purchase row maps every group to RCP; the sales GOOD row must not apply to a purchase.
        Assert.Equal("RCP", Resolved(WithSetup().When(Line(null, "GOOD", PartyVatTreatment.Eu, TaxDirection.Purchase))).Category);
    }

    [Fact]
    public void T4_a_non_domestic_line_without_a_matching_row_is_refused_not_left_at_the_domestic_category()
    {
        // [SCENARIO] T4, decision 6: no mapping for non-eu at all; keeping STD would silently charge domestic VAT.
        var result = WithSetup().When(Line(null, "SERV", PartyVatTreatment.NonEu)).ThenRefused(FinanceErrors.TaxNoTreatmentMapping, DefaultResolverModule.CategoryField);

        Assert.Equal("tax.set-treatment-mapping", Error(result, FinanceErrors.TaxNoTreatmentMapping).Suggestion?.Command);
    }

    [Fact]
    public void T4_a_group_without_a_default_is_refused_suggesting_to_set_one()
    {
        var result = WithSetup().When(Line(null, "BARE")).ThenRefused(FinanceErrors.TaxNoDefaultCategory, DefaultResolverModule.CategoryField);

        Assert.Equal("posting.update-product-group", Error(result, FinanceErrors.TaxNoDefaultCategory).Suggestion?.Command);
    }

    [Fact]
    public void T4_a_group_with_no_record_is_refused_on_the_lines_product_group()
    {
        var result = WithSetup().When(Line(null, "NOPE")).ThenRefused(FinanceErrors.PostingGroupNotFound, DefaultResolverModule.ProductGroupField);

        Assert.Equal("posting.create-product-group", Error(result, FinanceErrors.PostingGroupNotFound).Suggestion?.Command);
    }

    [Fact]
    public void T4_a_line_with_neither_category_nor_group_is_refused()
    {
        WithSetup().When(Line(null, null)).ThenRefused(FinanceErrors.TaxCategoryRequired, DefaultResolverModule.CategoryField);
    }

    [Fact]
    public void T15_a_default_changed_earlier_in_the_same_plan_is_the_one_used()
    {
        // [SCENARIO] T15 at the resolver: it reads the group through the plan's read context, never a cached copy.
        var result = WithSetup().When(new UpdateProductPostingGroup(Id(), "SERV", DefaultTaxCategory: Optional.Of("RED")), Line(null, "SERV"));

        var resolved = Assert.IsType<LineCategoryResolved>(Assert.Single(result.Executed.Events, e => e.Event is LineCategoryResolved).Event);
        Assert.Equal(new LineCategoryResolved("RED", new TaxCategoryDefault("SERV", "RED", PartyVatTreatment.Domestic)), resolved);
    }

    [Fact]
    public void T17_a_product_group_stored_before_defaults_existed_reads_without_one()
    {
        // [SCENARIO] T17: events and state written before this change have no defaultTaxCategory member.
        var created = JsonSerializer.Deserialize<ProductPostingGroupCreated>("""{"code":"SERVICES","description":"Teenused"}""", KernelJson.Options);
        var state = JsonSerializer.Deserialize<ProductPostingGroupState>("""{"code":"SERVICES","description":"Teenused","version":1}""", KernelJson.Options);

        Assert.Equal(new ProductPostingGroupCreated("SERVICES", "Teenused", null), created);
        Assert.Equal(new ProductPostingGroupState("SERVICES", "Teenused", 1, null), state);
    }

    // --- Invariant: the mapping rule ----------------------------------------------------------------------------

    [Fact]
    public void Invariant_the_most_specific_row_of_the_lines_direction_wins_and_no_row_maps_to_nothing()
    {
        // [INVARIANT] For random distinct rows over a small key space, Map equals the model: the row with the line's
        // direction, category and group; else the row with its direction and category for any group; else null.
        string[] categories = ["STD", "RED"];
        string?[] groups = [null, "SERV", "GOOD"];
        string[] effective = ["RCS", "ZER", "RED"];
        var row = Gen.Select(Gen.OneOf(TaxDirection.Sales, TaxDirection.Purchase), Gen.OneOf(categories), Gen.OneOf(groups), Gen.OneOf(effective),
            (d, c, g, e) => new TaxTreatmentMappingRow(d, c, e, g));
        var input = Gen.Select(Gen.OneOf(TaxDirection.Sales, TaxDirection.Purchase), Gen.OneOf(categories), Gen.OneOf("SERV", "GOOD"));

        Gen.Select(row.Array[0, 8], input).Sample((rows, line) =>
        {
            var distinct = rows.DistinctBy(r => (r.Direction, r.Category, r.ProductGroup)).ToArray();
            var (direction, category, group) = line;
            var expected =
                distinct.FirstOrDefault(r => r.Direction == direction && r.Category == category && r.ProductGroup == group)?.EffectiveCategory
                ?? distinct.FirstOrDefault(r => r.Direction == direction && r.Category == category && r.ProductGroup is null)?.EffectiveCategory;

            Assert.Equal(expected, TaxCategoryDefaults.Map(distinct, direction, category, group));
            Assert.Equal(expected, TaxCategoryDefaults.Map([.. distinct.Reverse()], direction, category, group)); // row order never matters
        });
    }
}
