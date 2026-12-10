using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Modules.Inventory;
using static NewDay.Localization.EE.Tests.EstonianHistoryKit;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md, the properties AP-P1 (the classification is honest), AP-P2 and AP-P3 (confluence) on
/// the shipped pack, and the in-memory halves of AP50–AP52 and AP56 (#505). Every case is a company that applied
/// <see cref="EstonianPackHistory.At"/>(v) with today's code and now meets EE 22 (the current pack). In memory, no Docker: the host tests
/// (PackUpdateHostTests) cover the worker, the read and the shipped distribution on PostgreSQL.
/// </summary>
public sealed class EstonianAutoUpdatePropertyTests
{
    private const string Update1500 = "account-update:1500:no-direct-posting";
    private const string GoodsSetup = "inventory-setup:GOODS";

    /// <summary>Version 18's modifying steps (manufacturing M2): a person confirms them, so they wait below 18.</summary>
    private static readonly string[] Version18Modifying = ["inventory-setup-adjustment:PRODUCTS", "inventory-setup-consumption:GOODS", "manufacturing-settings-capitalisation"];

    /// <summary>Version 18's modifying steps where the GOODS setup is skipped (1500 renamed): the GOODS consumption step is moot.</summary>
    private static readonly string[] Version18ModifyingWithoutGoods = ["inventory-setup-adjustment:PRODUCTS", "manufacturing-settings-capitalisation"];

    /// <summary>Version 19's modifying step (year-end close, #71): the year-end result account on a ledger setup without one.</summary>
    private const string Version19Modifying = "ledger-setup:year-end-result-account";

    /// <summary>
    /// Version 20's modifying steps (the press rate from 2022-08-01, #499; spec vat-returns-history "EE pack v20", E6): they
    /// change PRESS, which every version has, so they wait below 20 whatever the modules.
    /// </summary>
    private static readonly string[] Version20Modifying = ["tax-rate:PRESS:2022-08-01", "tax-rate-correction:PRESS:2022-01-01"];

    /// <summary>
    /// Version 22's modifying steps (products VAT, spec ee-products-vat-mapping, #599): they set the eu and non-eu
    /// mappings, which the company has, so they wait for a person where the system has inventory.
    /// </summary>
    private static readonly string[] Version22Modifying = [.. EstonianPackHistory.Version22Modifying];

    /// <summary>The modifying steps of versions 18, 19, 20 and 22 that wait for a company on 11 (with inventory), in key order.</summary>
    private static readonly string[] LaterModifying = [.. Version18Modifying.Append(Version19Modifying).Concat(Version20Modifying).Concat(Version22Modifying).Order(StringComparer.Ordinal)];

    /// <summary>As <see cref="LaterModifying"/> where the GOODS setup is skipped (1500 renamed), in key order.</summary>
    private static readonly string[] LaterModifyingWithoutGoods = [.. Version18ModifyingWithoutGoods.Append(Version19Modifying).Concat(Version20Modifying).Concat(Version22Modifying).Order(StringComparer.Ordinal)];

    public static TheoryData<int, string, bool> Cases()
    {
        var data = new TheoryData<int, string, bool>();
        foreach (var version in EstonianPackHistory.Versions)
        {
            foreach (var combination in Combinations)
            {
                data.Add(version, combination, false);
                data.Add(version, combination, true);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AP53_AP_P1_AP_P3_from_every_version_the_additions_commit_add_only_and_then_a_full_apply_equals_a_full_apply_alone(
        int version, string modules, bool rename1500)
    {
        var what = $"v{version} {modules} {(rename1500 ? "1500 renamed" : "1500 as made")}";

        // A full apply alone.
        var alone = OnVersion(version, modules, rename1500);
        var aloneMark = PackFinalState.Mark.Of(alone);
        var full = Run(alone, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));
        Assert.True(full.Committed, what + ": " + KernelJson.Canonical(full.Errors));

        // The additions, then a full apply if anything waits.
        var twoParts = OnVersion(version, modules, rename1500);
        var twoMark = PackFinalState.Mark.Of(twoParts);
        var additions = Run(twoParts, SystemRun(version), Additions());

        // AP-P1: committed, nothing refused add-only, nothing posted, no number drawn.
        Assert.True(additions.Committed, what + ": the additions must commit; " + KernelJson.Canonical(additions.Errors));
        Assert.DoesNotContain(additions.Steps.SelectMany(s => s.Errors), e => e.Code == KernelErrorCodes.AddOnlyViolation);
        Assert.All(additions.Steps, s => Assert.Empty(s.JournalEntries));
        Assert.All(additions.Steps, s => Assert.Empty(s.Numbers));
        var applied = Assert.IsType<CountryPackAdditionsApplied>(additions.Steps[0].Events.Select(e => e.Event).Single(e => e is CountryPackAdditionsApplied));
        Assert.Equal((Ee, 22, version), (applied.PackCode, applied.Version, applied.FromVersion));

        if (Applied(twoParts)!.Version < 22)
        {
            Assert.NotEmpty(applied.Held);
            var rest = Run(twoParts, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));
            Assert.True(rest.Committed, what + ": " + KernelJson.Canonical(rest.Errors));
        }
        else
        {
            Assert.Empty(applied.Held);
        }

        // AP-P3.
        PackFinalState.AssertSame(alone, aloneMark, twoParts, twoMark, what);
        Assert.Equal(22, Applied(twoParts)!.Version);

        // PP10: below 20 the run holds both press steps (they change PRESS, which every version has). From 20, v21 brings
        // only the planning series (skipped without planning), and v22 (#599) only its two mapping steps with inventory,
        // which wait for a person; without inventory nothing waits and the run reaches 22 on its own.
        if (version < 20)
        {
            Assert.Subset(applied.Held.ToHashSet(StringComparer.Ordinal), Version20Modifying.ToHashSet(StringComparer.Ordinal));
        }
        else if (modules == "none")
        {
            Assert.Empty(applied.Held);
        }
        else
        {
            Assert.Equal(Version22Modifying.Order(StringComparer.Ordinal), applied.Held.Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    public void AP_P1_the_additions_write_no_stream_or_record_that_existed_before_except_the_pack_stream(int version)
    {
        // Independent of the kernel guard: every stream the additions wrote events or record versions to is new, or the pack's own.
        var kernel = OnVersion(version, "inventory+orders+manufacturing", rename1500: false);
        var existed = kernel.Streams().Keys.ToHashSet();
        var mark = PackFinalState.Mark.Of(kernel);

        Assert.True(Run(kernel, SystemRun(version), Additions()).Committed);

        var written = kernel.Log.Skip(mark.Log).Select(r => r.Stream)
            .Concat(kernel.RecordVersions.Skip(mark.Records).Select(v => v.Record))
            .Where(s => s != FinanceStreams.SetupPack(Company, Ee) && s.Category != Numbering.PrefixesCategory && existed.Contains(s)) // #549: auto-pack-updates §5 erratum
            .Select(s => s.ToString())
            .Distinct()
            .ToArray();
        Assert.True(written.Length == 0, "The additions wrote to existing streams: " + string.Join(", ", written));
        Assert.NotEmpty(kernel.Log.Skip(mark.Log));
    }

    [Fact]
    public void AP50_from_version_11_the_additions_hold_exactly_the_1500_update_and_the_GOODS_setup()
    {
        var kernel = OnVersion(11, "inventory+orders+manufacturing", rename1500: false);

        var result = Run(kernel, SystemRun(11), Additions());

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var applied = Assert.IsType<CountryPackAdditionsApplied>(result.Steps[0].Events.Select(e => e.Event).Single(e => e is CountryPackAdditionsApplied));
        Assert.Equal((22, 11), (applied.Version, applied.FromVersion));
        Assert.Equal(new[] { Update1500, GoodsSetup }.Concat(LaterModifying).Order(StringComparer.Ordinal).ToArray(), applied.Held.Order(StringComparer.Ordinal).ToArray());

        // What v12–20 brought exists: accounts, series and setups of section 8.
        foreach (var account in new[] { "2110", "1510", "1530", "4040", "4060" })
        {
            Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Company, account)));
        }

        foreach (var series in new[] { "ST", "PO", "GR", "SO", "SH", "CA", "PRT", "SRT", "MO", "MP" })
        {
            Assert.NotNull(kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, series)));
        }

        Assert.NotNull(kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, EstonianPostingGroups.Products)));

        // What waits did not happen.
        Assert.True(kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.Inventory))!.DirectPosting);
        Assert.Null(kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, "GOODS")));

        // The EU pack is not applied by the update of EE, so no ECB schedule.
        Assert.Null(Applied(kernel, EuLocalization.EuPack));
        Assert.Null(kernel.Load(Schedules.Record(Company, EuLocalization.EcbSchedule)).State);

        var state = Applied(kernel)!;
        Assert.Equal(11, state.Version);
        Assert.Equal((11, 22, false), (state.Auto!.FromVersion, state.Auto.Version, state.Auto.Acknowledged));
    }

    [Fact]
    public async Task AP50_the_planner_holds_the_two_steps_and_EffectiveVersion_stays_at_11()
    {
        var kernel = OnVersion(11, "inventory+orders+manufacturing", rename1500: false);
        Assert.True(Run(kernel, SystemRun(11), Additions()).Committed);

        var plan = await PlanAsync(kernel);

        Assert.Equal(new[] { Update1500, GoodsSetup }.Concat(LaterModifying).Order(StringComparer.Ordinal).Select(k => (k, false)).ToArray(), plan.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        Assert.Equal(11, await kernel.ReadCommittedAsync(Person, reads => SetupPacks.EffectiveVersion(Company, Ee, reads), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AP51_after_the_additions_the_full_apply_does_exactly_the_two_held_steps()
    {
        var kernel = OnVersion(11, "inventory+orders+manufacturing", rename1500: false);
        Assert.True(Run(kernel, SystemRun(11), Additions()).Committed);
        var apply = CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee));

        var preview = kernel.Simulate(Person, apply);

        Assert.True(preview.Succeeded, KernelJson.Canonical(preview.Errors));
        Assert.Contains(preview.Steps[0].Events, e => e.Event is CountryPackApplied { Version: 22 });
        var rest = preview.Steps.Skip(1).Select(s => s.Command).ToArray();
        Assert.Equal(10, rest.Length); // the two held steps of v12, version 18's three modifying steps, version 19's one, version 20's two and version 22's two
        Assert.Contains(rest, c => c is UpdateAccount { No: EstonianAccounts.Inventory, DirectPosting: false });
        Assert.Contains(rest, c => c is SetInventoryPostingSetup { ProductGroup: "GOODS" });

        Assert.Equal(2, rest.OfType<SetTaxRate>().Count(c => c.Category == EstonianTaxCategories.Press));
        Assert.Equal([PartyVatTreatment.Eu, PartyVatTreatment.NonEu], rest.OfType<SetTaxTreatmentMapping>().Select(c => c.Treatment).Order());
        Assert.True(kernel.Execute(Person, apply).Committed);
        Assert.Equal(22, Applied(kernel)!.Version);
        Assert.False(kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.Inventory))!.DirectPosting);
        var goods = kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, "GOODS"));
        Assert.Equal((EstonianAccounts.Inventory, (string?)EstonianAccounts.PurchasePriceVariance), (goods!.InventoryAccount, goods.PurchasePriceVarianceAccount));
    }

    [Fact]
    public void AP52_when_the_tenant_renamed_1500_nothing_is_held_and_the_GOODS_setup_is_skipped()
    {
        var kernel = OnVersion(11, "inventory+orders+manufacturing", rename1500: true);

        var result = Run(kernel, SystemRun(11), Additions());

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var applied = Assert.IsType<CountryPackAdditionsApplied>(result.Steps[0].Events.Select(e => e.Event).Single(e => e is CountryPackAdditionsApplied));
        // Nothing of v12 is held; version 18's, 19's, 20's and 22's modifying steps still wait for a person, except the GOODS one, which is moot.
        Assert.Equal(LaterModifyingWithoutGoods, applied.Held.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(11, Applied(kernel)!.Version);
        Assert.Null(kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, "GOODS")));
        Assert.True(kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.Inventory))!.DirectPosting);
    }

    [Fact]
    public async Task AP56_renaming_1500_after_the_additions_makes_v12s_held_steps_moot_but_version_18s_keep_the_effective_version_at_11()
    {
        var kernel = OnVersion(11, "inventory+orders+manufacturing", rename1500: false);
        Assert.True(Run(kernel, SystemRun(11), Additions()).Committed);

        RenameStockAccount(kernel);

        // v12's held steps are moot, and with them the GOODS consumption step; version 18's other two modifying steps still
        // wait, and EffectiveVersion is Auto.Version only when nothing is held (auto-pack-updates section 3), so it stays
        // at the applied 11 (erratum E16: AP56's 17 assumed v17 was the current pack).
        Assert.Equal(LaterModifyingWithoutGoods.Select(k => (k, false)).ToArray(), (await PlanAsync(kernel)).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray());
        Assert.Equal(11, Applied(kernel)!.Version);
        Assert.Equal(11, await kernel.ReadCommittedAsync(Person, reads => SetupPacks.EffectiveVersion(Company, Ee, reads), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EffectiveVersion_is_the_applied_version_at_the_installed_one_and_null_for_a_pack_never_applied()
    {
        var kernel = OnVersion(20, "inventory+orders+manufacturing", rename1500: false);

        Assert.Equal(20, await kernel.ReadCommittedAsync(Person, reads => SetupPacks.EffectiveVersion(Company, Ee, reads), TestContext.Current.CancellationToken));
        Assert.Null(await kernel.ReadCommittedAsync(Person, reads => SetupPacks.EffectiveVersion(Company, EuLocalization.EuPack, reads), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AP54_a_company_at_the_current_version_has_nothing_to_plan()
    {
        var kernel = OnVersion(EstonianSetup.Version, "inventory+orders+manufacturing", rename1500: false);

        Assert.Empty(await PlanAsync(kernel));
    }

    private static class EuLocalization
    {
        public const string EuPack = NewDay.Localization.EU.EuLocalizationModule.PackCode;
        public const string EcbSchedule = NewDay.Localization.EU.EuLocalizationModule.EcbScheduleCode;
    }
}
