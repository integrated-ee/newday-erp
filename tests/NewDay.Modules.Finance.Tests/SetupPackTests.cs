using NewDay.Kernel;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>SetupPack, SetupPackBuilder and the derived step command ids. Pure, no kernel.</summary>
public sealed class SetupPackTests
{
    private static readonly Guid StepId = new("11111111-2222-3333-4444-555555555555");

    private static SetupStep Step(string key) => new(key, PackStepKind.Additive, id => new CreateDimension(id, "DEPT", "Department"), (_, _) => false);

    [Fact]
    public void A_pack_keeps_its_code_version_country_and_steps_in_order()
    {
        var pack = new SetupPack("XX", 2, "XX", [Step("b"), Step("a")]);

        Assert.Equal("XX", pack.Code);
        Assert.Equal(2, pack.Version);
        Assert.Equal("XX", pack.Country);
        Assert.Equal(new[] { "b", "a" }, pack.Steps.Select(s => s.Key));
    }

    [Fact]
    public void A_regional_pack_has_no_country() =>
        Assert.Null(new SetupPack("XR", 1, null, [Step("a")]).Country);

    [Fact]
    public void A_pack_with_two_steps_sharing_a_key_is_rejected() =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPack("XX", 1, "XX", [Step("account:1000"), Step("account:1000")]));

    [Fact]
    public void A_pack_needs_a_code() =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPack("", 1, "XX", [Step("a")]));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_pack_version_starts_at_1(int version) =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPack("XX", version, "XX", [Step("a")]));

    [Fact]
    public void The_builder_rejects_two_steps_with_the_same_key() =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPackBuilder("XX", 1, "XX")
            .Account("1000", "Cash", AccountCategory.Asset)
            .Account("1000", "Cash again", AccountCategory.Asset)
            .Build());

    [Fact]
    public void The_builder_rejects_an_empty_code() =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPackBuilder("", 1, "XX").Account("1000", "Cash", AccountCategory.Asset).Build());

    [Fact]
    public void The_builder_rejects_a_version_below_1() =>
        Assert.ThrowsAny<ArgumentException>(() => new SetupPackBuilder("XX", 0, "XX").Account("1000", "Cash", AccountCategory.Asset).Build());

    [Fact]
    public void Builder_steps_have_stable_keys_and_make_the_matching_finance_commands()
    {
        // Keys are the identity of a pack record across versions: a later version must find the
        // same key to skip it, and the step's command id is derived from it.
        var rate = new TaxRate(new DateOnly(2024, 1, 1), 20m);
        var rule = new TaxPointRule(TaxPointBasis.SupplyDate);
        var pack = new SetupPackBuilder("XX", 3, "XX")
            .Account("1000", "Cash", AccountCategory.Asset, directPosting: false)
            .Dimension("DEPT", "Department")
            .DimensionValue("DEPT", "SALES", "Sales")
            .CustomerPostingGroup("DOMESTIC", "Domestic customers", "1200")
            .GeneralPostingSetup("DOMESTIC", "SERVICES", "3000", "4000")
            .TaxCategory("STD", "Standard", TaxTreatment.Normal, [rate], rule, "2400", "1400", "2410", "S1", "Note")
            .TaxRate("STD", new DateOnly(2026, 7, 1), 25m)
            .NumberSeries("SI", "SI-", 6)
            .Build();

        Assert.Equal("XX", pack.Code);
        Assert.Equal(3, pack.Version);
        Assert.Equal("XX", pack.Country);
        Assert.Equal(
            new[]
            {
                "account:1000",
                "dimension:DEPT",
                "dimension-value:DEPT:SALES",
                "customer-posting-group:DOMESTIC",
                "general-posting-setup:DOMESTIC:SERVICES",
                "tax-category:STD",
                "tax-rate:STD:2024-01-01",
                "tax-rate:STD:2026-07-01",
                "number-series:SI",
            },
            pack.Steps.Select(s => s.Key));

        Command[] expected =
        [
            new CreateAccount(StepId, "1000", "Cash", AccountCategory.Asset, false),
            new CreateDimension(StepId, "DEPT", "Department"),
            new CreateDimensionValue(StepId, "DEPT", "SALES", "Sales"),
            new CreateCustomerPostingGroup(StepId, "DOMESTIC", "Domestic customers", "1200"),
            new SetGeneralPostingSetup(StepId, "DOMESTIC", "SERVICES", "3000", "4000"),
            new CreateTaxCategory(StepId, "STD", "Standard", TaxTreatment.Normal, [rate], rule, "2400", "1400", "2410", "S1", "Note"),
            new SetTaxRate(StepId, "STD", new DateOnly(2024, 1, 1), 20m),
            new SetTaxRate(StepId, "STD", new DateOnly(2026, 7, 1), 25m),
            new DefineNumberSeries(StepId, "SI", "SI-", 6), // the kernel's command: series are kernel master data
        ];
        Assert.Equal(Json(expected), Json(pack.Steps.Select(s => s.Create(StepId)).ToArray()));
    }

    [Fact]
    public void The_builder_accepts_any_other_step_as_given()
    {
        var pack = new SetupPackBuilder("XX", 1, "XX").Step(Step("custom:1")).Build();

        var step = Assert.Single(pack.Steps);
        Assert.Equal("custom:1", step.Key);
        Assert.Equal(Json(new CreateDimension(StepId, "DEPT", "Department")), Json(step.Create(StepId)));
    }

    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));

    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    [Fact]
    public void Step_command_ids_are_deterministic_reserved_version_8_ids()
    {
        // A sync reactor may run again (simulate, then execute, then a retry): it must issue the same ids. Spec
        // kernel-ids-audit K3: the id is a reserved UUID version 8.
        var id = SetupPacks.StepCommandId(T1, Company, "XX", 1, "account:1000");

        Assert.Equal(id, SetupPacks.StepCommandId(T1, Company, "XX", 1, "account:1000"));
        Assert.Equal(8, id.Version);
    }

    [Fact]
    public void The_step_command_id_is_the_shared_derived_id_of_its_tenant_company_pack_version_and_key()
    {
        // [SCENARIO] K3. Replaces the old characterization pin: the derivation is now fixed by the spec, through the
        // one shared helper (whose own algorithm is pinned against the schedule ids, K2).
        var company = new CompanyId(Guid.Parse("00000000-0000-0000-0000-0000000000c1"));

        Assert.Equal(
            DerivedIds.For(T1, "setup-pack-step", "00000000-0000-0000-0000-0000000000c1", "XX", "1", "account:1000"),
            SetupPacks.StepCommandId(T1, company, "XX", 1, "account:1000"));
    }

    [Fact]
    public void Step_command_ids_differ_by_tenant_company_pack_version_and_key()
    {
        // [SCENARIO] K3 / #254: the tenant is part of the id, so a second tenant using the same company GUID does
        // not collide with the first (kernel.command-id-reused) on pack apply.
        var other = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2"));
        Guid[] ids =
        [
            SetupPacks.StepCommandId(T1, Company, "XX", 1, "account:1000"),
            SetupPacks.StepCommandId(T2, Company, "XX", 1, "account:1000"),
            SetupPacks.StepCommandId(T1, other, "XX", 1, "account:1000"),
            SetupPacks.StepCommandId(T1, Company, "XY", 1, "account:1000"),
            SetupPacks.StepCommandId(T1, Company, "XX", 2, "account:1000"),
            SetupPacks.StepCommandId(T1, Company, "XX", 1, "account:1001"),
            SetupPacks.StepCommandId(T1, Company, "XX", 11, "account:1000"),
            SetupPacks.StepCommandId(T1, Company, "XX1", 1, "account:1000"),
        ];

        Assert.Equal(ids.Length, ids.Distinct().Count());
    }
}
