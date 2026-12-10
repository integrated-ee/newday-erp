using NewDay.Kernel;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md section 1 (#505): every step says what it does (<see cref="PackStepKind"/>), what it
/// requires and what it completes; <see cref="SetupPack"/> refuses a declaration that cannot be planned (AP1), the builder
/// sets the kind of its methods (AP2), and the automatic path has its own derived step ids (AP9). Pure, no kernel.
/// AP3 (Gate/Gated keep kind, Requires and Completes) is proved on the shipped EE pack, whose gating helpers are private:
/// <c>NewDay.Localization.EE.Tests.EstonianPackKindTests</c>.
/// </summary>
public sealed class PackStepKindTests
{
    private static readonly Guid StepId = new("11111111-2222-3333-4444-555555555555");

    private static SetupStep Step(string key, PackStepKind kind = PackStepKind.Additive) =>
        new(key, kind, id => new CreateDimension(id, "DEPT", "Department"), (_, _) => false);

    private static void Refused(Func<SetupPack> build, string culprit)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => build());
        Assert.Contains("XX", error.Message, StringComparison.Ordinal);
        Assert.Contains(culprit, error.Message, StringComparison.Ordinal);
    }

    // ---- AP1 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP1_a_step_of_no_defined_kind_is_refused_naming_the_pack_and_the_step()
    {
        Refused(() => new SetupPack("XX", 1, "XX", [Step("a"), Step("odd-kind", (PackStepKind)0)]), "odd-kind");
        Refused(() => new SetupPack("XX", 1, "XX", [Step("too-high", (PackStepKind)4)]), "too-high");
    }

    [Fact]
    public void AP1_the_kind_has_no_zero_member_so_default_is_not_a_kind()
    {
        Assert.False(Enum.IsDefined(default(PackStepKind)));
        Assert.Equal([1, 2, 3], Enum.GetValues<PackStepKind>().Select(k => (int)k).Order().ToArray());
    }

    [Fact]
    public void AP1_requiring_a_key_that_is_not_a_step_of_the_pack_is_refused() =>
        Refused(() => new SetupPack("XX", 1, "XX", [Step("a"), Step("b") with { Requires = ["missing-key"] }]), "missing-key");

    [Fact]
    public void AP1_a_step_requiring_itself_is_refused() =>
        Refused(() => new SetupPack("XX", 1, "XX", [Step("a"), Step("self") with { Requires = ["self"] }]), "self");

    [Fact]
    public void AP1_a_cycle_of_requires_is_refused()
    {
        Refused(() => new SetupPack("XX", 1, "XX", [Step("a") with { Requires = ["b"] }, Step("b") with { Requires = ["a"] }]), "XX");

        // Over three steps too, and a chain without a cycle is accepted.
        Assert.ThrowsAny<ArgumentException>(() => new SetupPack("XX", 1, "XX",
            [Step("a") with { Requires = ["c"] }, Step("b") with { Requires = ["a"] }, Step("c") with { Requires = ["b"] }]));
        var chain = new SetupPack("XX", 1, "XX", [Step("a"), Step("b") with { Requires = ["a"] }, Step("c") with { Requires = ["a", "b"] }]);
        Assert.Equal(["a", "b"], chain.Steps[2].Requires);
    }

    [Fact]
    public void AP1_completes_on_a_step_that_is_not_additive_is_refused()
    {
        Refused(() => new SetupPack("XX", 1, "XX", [Step("group"), Step("modifying", PackStepKind.Modifying) with { Completes = "group" }]), "modifying");
        Refused(() => new SetupPack("XX", 1, "XX", [Step("group"), Step("delegating", PackStepKind.Delegating) with { Completes = "group" }]), "delegating");
    }

    [Fact]
    public void AP1_completing_a_key_that_is_not_a_step_of_the_pack_or_itself_is_refused()
    {
        Refused(() => new SetupPack("XX", 1, "XX", [Step("default") with { Completes = "group:nowhere" }]), "group:nowhere");
        Refused(() => new SetupPack("XX", 1, "XX", [Step("selfish") with { Completes = "selfish" }]), "selfish");
    }

    [Fact]
    public void AP1_a_well_formed_pack_keeps_kind_requires_and_completes_of_every_step()
    {
        var pack = new SetupPack("XX", 1, "XX",
        [
            Step("group"),
            Step("default") with { Completes = "group" },
            Step("update", PackStepKind.Modifying),
            Step("setup") with { Requires = ["update"] },
            Step("schedule", PackStepKind.Delegating),
        ]);

        Assert.Equal(
            new (string, PackStepKind, string, string?)[]
            {
                ("group", PackStepKind.Additive, "", null),
                ("default", PackStepKind.Additive, "", "group"),
                ("update", PackStepKind.Modifying, "", null),
                ("setup", PackStepKind.Additive, "update", null),
                ("schedule", PackStepKind.Delegating, "", null),
            },
            pack.Steps.Select(s => (s.Key, s.Kind, string.Join(",", s.Requires), s.Completes)).ToArray());
    }

    // ---- AP2 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AP2_the_builder_sets_the_kind_of_each_method()
    {
        var rule = new TaxPointRule(TaxPointBasis.SupplyDate);
        var pack = new SetupPackBuilder("XX", 1, "XX")
            .Account("1000", "Cash", AccountCategory.Asset)
            .Dimension("DEPT", "Department")
            .DimensionValue("DEPT", "SALES", "Sales")
            .CustomerPostingGroup("DOMESTIC", "Domestic customers")
            .VendorPostingGroup("DOMESTIC", "Domestic vendors")
            .ProductPostingGroup("P", "Products")
            .ProductGroupTaxDefault("P", "STD")
            .TaxTreatmentMapping(PartyVatTreatment.Eu, [new TaxTreatmentMappingRow(TaxDirection.Sales, "STD", "STD")])
            .GeneralPostingSetup("DOMESTIC", "P", "3000", "4000")
            .TaxCategory("STD", "Standard", TaxTreatment.Normal, [new TaxRate(new DateOnly(2024, 1, 1), 20m), new TaxRate(new DateOnly(2025, 7, 1), 24m)], rule)
            .TaxRate("STD", new DateOnly(2026, 1, 1), 25m)
            .NumberSeries("SI", "SI-")
            .AccountUpdate("1000", "Cash", AccountCategory.Asset, directPosting: false)
            .Build();

        var kinds = pack.Steps.ToDictionary(s => s.Key, s => s.Kind);
        foreach (var additive in new[]
        {
            "account:1000", "dimension:DEPT", "dimension-value:DEPT:SALES", "customer-posting-group:DOMESTIC", "vendor-posting-group:DOMESTIC",
            "product-posting-group:P", "general-posting-setup:DOMESTIC:P", "tax-category:STD", "number-series:SI", "product-group-tax-default:P",
        })
        {
            Assert.True(kinds[additive] == PackStepKind.Additive, $"{additive} must be Additive, is {kinds[additive]}");
        }

        Assert.Equal(PackStepKind.Additive, Assert.Single(pack.Steps, s => s.Key.StartsWith("tax-treatment-mapping:", StringComparison.Ordinal)).Kind);

        // Rate rows change a category the company already has (decision 6): every rate row of TaxCategory, and TaxRate.
        Assert.Equal(
            new[] { ("tax-rate:STD:2024-01-01", PackStepKind.Modifying), ("tax-rate:STD:2025-07-01", PackStepKind.Modifying), ("tax-rate:STD:2026-01-01", PackStepKind.Modifying) },
            pack.Steps.Where(s => s.Key.StartsWith("tax-rate:", StringComparison.Ordinal)).Select(s => (s.Key, s.Kind)).ToArray());
        Assert.Equal(PackStepKind.Modifying, Assert.Single(pack.Steps, s => s.Key.StartsWith("account-update:", StringComparison.Ordinal)).Kind);
    }

    [Fact]
    public void AP2_the_product_group_tax_default_completes_the_group_step_of_the_same_code()
    {
        var pack = new SetupPackBuilder("XX", 1, "XX")
            .ProductPostingGroup("P", "Products")
            .ProductGroupTaxDefault("P", "STD")
            .Build();

        var step = Assert.Single(pack.Steps, s => s.Key == "product-group-tax-default:P");
        Assert.Equal("product-posting-group:P", step.Completes);
        Assert.Equal(PackStepKind.Additive, step.Kind);
        Assert.Empty(step.Requires);

        // Every other builder step completes and requires nothing.
        Assert.All(pack.Steps.Where(s => s != step), s => Assert.Null(s.Completes));
    }

    [Fact]
    public void AP2_a_default_on_a_group_the_pack_does_not_create_is_a_declaration_error()
    {
        // Completes must name a step of the pack (AP1): a builder default without its group cannot be planned.
        Assert.ThrowsAny<ArgumentException>(() => new SetupPackBuilder("XX", 1, "XX").ProductGroupTaxDefault("P", "STD").Build());
    }

    [Theory]
    [InlineData(PackStepKind.Additive)]
    [InlineData(PackStepKind.Modifying)]
    [InlineData(PackStepKind.Delegating)]
    public void AP2_a_step_given_to_the_builder_keeps_the_callers_kind_requires_and_completes(PackStepKind kind)
    {
        var pack = new SetupPackBuilder("XX", 1, "XX")
            .Account("1000", "Cash", AccountCategory.Asset)
            .Step(Step("custom:1", kind) with { Requires = ["account:1000"] })
            .Build();

        var step = pack.Steps[1];
        Assert.Equal(("custom:1", kind, "account:1000"), (step.Key, step.Kind, string.Join(",", step.Requires)));
        Assert.Equal(Json(new CreateDimension(StepId, "DEPT", "Department")), Json(step.Create(StepId)));
    }

    // ---- AP9 --------------------------------------------------------------------------------------------------------------

    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));

    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    [Fact]
    public void AP9_the_automatic_step_id_is_the_derived_id_of_kind_setup_pack_step_auto()
    {
        var company = new CompanyId(Guid.Parse("00000000-0000-0000-0000-0000000000c1"));

        var id = SetupPacks.AutoStepCommandId(T1, company, "XX", 2, "account:1000");

        Assert.Equal(DerivedIds.For(T1, "setup-pack-step-auto", "00000000-0000-0000-0000-0000000000c1", "XX", "2", "account:1000"), id);
        Assert.Equal(8, id.Version);
        Assert.Equal(id, SetupPacks.AutoStepCommandId(T1, company, "XX", 2, "account:1000"));
    }

    [Fact]
    public void AP9_the_automatic_and_the_manual_id_of_the_same_step_differ()
    {
        Assert.NotEqual(
            SetupPacks.StepCommandId(T1, Company, "XX", 2, "account:1000"),
            SetupPacks.AutoStepCommandId(T1, Company, "XX", 2, "account:1000"));
    }

    [Fact]
    public void AP9_automatic_ids_differ_by_tenant_company_pack_version_and_key_and_from_every_manual_id()
    {
        var other = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2"));
        var inputs = new (TenantId Tenant, CompanyId Company, string Pack, int Version, string Key)[]
        {
            (T1, Company, "XX", 1, "account:1000"),
            (T2, Company, "XX", 1, "account:1000"),
            (T1, other, "XX", 1, "account:1000"),
            (T1, Company, "XY", 1, "account:1000"),
            (T1, Company, "XX", 2, "account:1000"),
            (T1, Company, "XX", 1, "account:1001"),
            (T1, Company, "XX", 11, "account:1000"),
            (T1, Company, "XX1", 1, "account:1000"),
        };

        var auto = inputs.Select(i => SetupPacks.AutoStepCommandId(i.Tenant, i.Company, i.Pack, i.Version, i.Key)).ToArray();
        var manual = inputs.Select(i => SetupPacks.StepCommandId(i.Tenant, i.Company, i.Pack, i.Version, i.Key)).ToArray();

        Assert.Equal(auto.Length, auto.Distinct().Count());
        Assert.Empty(auto.Intersect(manual));
        Assert.All(auto, id => Assert.Equal(8, id.Version));
    }
}
