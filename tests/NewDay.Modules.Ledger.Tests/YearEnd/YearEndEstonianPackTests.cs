using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md YE4 (#71, increment B), section "Model / Setup": an existing EE company gets the year-end
/// result account 2990 from the next EE pack version as a <b>Modifying</b> step, so the automatic pack update (#505) holds
/// it and the ledger setup is unchanged until an admin applies the pack. YE3 (a new company gets 2990 next to 3520 / 4520)
/// is asserted in <see cref="LedgerSurfaceTests"/> G43.
/// <para>
/// The step is found by what it creates (a <c>ledger-setup.set</c> naming 2990), not by its key: the spec names no key
/// (erratum YEE20 proposes <c>ledger-setup:year-end-result-account</c>). This needs a new EE pack version (19): flagged for
/// Villem, because a new EE pack version is held for his confirmation.
/// </para>
/// </summary>
public sealed class YearEndEstonianPackTests
{
    private const string Ee = EstonianLocalizationModule.PackCode;

    /// <summary>2990 Aruandeaasta kasum in the EE chart.</summary>
    private const string ResultForTheYear = "2990";

    private static bool IsYearEndStep(SetupStep step) =>
        step.Create(Guid.Empty) is SetLedgerSetup { YearEndResultAccount: ResultForTheYear };

    private static SetupStep YearEndStep() => Assert.Single(EstonianSetup.Pack.Steps, IsYearEndStep);

    private static CommandContext SystemRun(int from, int version) => TestContexts.Default with
    {
        Actor = SetupPacks.UpdateActor,
        OnBehalfOf = null,
        Provenance = new Provenance(
            FormattableString.Invariant($"Country pack {Ee} {from} → {version}: automatic additions."),
            [new SourceReference("country-pack", FormattableString.Invariant($"{Ee}@{version}"))]) { Vouched = true },
    };

    /// <summary>
    /// A company as it stands on the EE pack version before the year-end step: the pack without that step applied, and the
    /// ledger setup without a year-end result account (as every version before increment B made it: 3520 / 4520 only).
    /// Then the stand-in is switched off, so the kernel sees the current pack, as after an upgrade.
    /// </summary>
    private static InMemoryKernel OnPreviousVersion()
    {
        var previous = new SetupPack(Ee, EstonianSetup.Version - 1, "EE", [.. EstonianSetup.Pack.Steps.Where(s => !IsYearEndStep(s))]);
        var standIn = new PackModule(previous);
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), standIn]));
        _ = Run(kernel, NewCompany());
        _ = Run(kernel, ApplyPack());
        _ = Run(kernel, new SetLedgerSetup(Id(), YearEndResultAccount: ""));
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, null), kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
        Assert.Equal(EstonianSetup.Version - 1, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, Ee))?.Version);
        standIn.Pack = null;
        return kernel;
    }

    [Fact]
    public void YE4_the_year_end_result_account_comes_with_a_new_EE_pack_version_as_one_modifying_step()
    {
        // The flag for Villem: increment B needs EE pack version 19 (18 is the version on main at 5a66a37).
        Assert.InRange(EstonianSetup.Version, 19, int.MaxValue);

        var step = YearEndStep();
        Assert.Equal(PackStepKind.Modifying, step.Kind);
        Assert.Empty(step.Requires);

        // It sets only the year-end result account: null keeps the two unrealised accounts the company has.
        var command = Assert.IsType<SetLedgerSetup>(step.Create(Guid.Empty));
        Assert.Equal(((string?)null, (string?)null, (string?)"2990"), (command.UnrealizedGainsAccount, command.UnrealizedLossesAccount, command.YearEndResultAccount));
    }

    [Fact]
    public void YE4_the_automatic_update_holds_the_step_and_leaves_the_ledger_setup_unchanged_until_an_admin_applies_the_pack()
    {
        // [SCENARIO] YE4
        var kernel = OnPreviousVersion();
        var records = kernel.RecordVersions.Count(v => v.Record == LedgerStreams.Setup(Company));
        var key = YearEndStep().Key;

        var additions = kernel.Execute(
            SystemRun(EstonianSetup.Version - 1, EstonianSetup.Version),
            new CommandPlan(Guid.NewGuid(), [new ApplyCountryPackAdditions(Guid.NewGuid(), Ee)]) { AddOnly = true });

        Assert.True(additions.Committed, KernelJson.Canonical(additions.Errors));
        var applied = Assert.Single(additions.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
        Assert.Equal((EstonianSetup.Version, EstonianSetup.Version - 1), (applied.Version, applied.FromVersion));
        Assert.Contains(key, applied.Held);
        Assert.DoesNotContain(additions.Steps, s => s.Command is SetLedgerSetup);
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, null), kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
        Assert.Equal(records, kernel.RecordVersions.Count(v => v.Record == LedgerStreams.Setup(Company)));

        // An admin applies the pack: the held step sets 2990 and keeps 3520 / 4520.
        var full = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ApplyCountryPack(Id(), Ee)));

        Assert.True(full.Committed, KernelJson.Canonical(full.Errors));
        Assert.Single(full.Steps, s => s.Command is SetLedgerSetup { YearEndResultAccount: "2990" });
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, "2990"), kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
        Assert.Equal(EstonianSetup.Version, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, Ee))?.Version);
    }

    [Fact]
    public void YE4_a_company_that_chose_another_result_account_keeps_it_and_nothing_is_held()
    {
        // Erratum YEE25, ruling 3: the pack step never overwrites a result account the company has already set.
        var kernel = OnPreviousVersion();
        _ = Run(kernel, new SetLedgerSetup(Id(), YearEndResultAccount: "2900"));
        var additions = kernel.Execute(
            SystemRun(EstonianSetup.Version - 1, EstonianSetup.Version),
            new CommandPlan(Guid.NewGuid(), [new ApplyCountryPackAdditions(Guid.NewGuid(), Ee)]) { AddOnly = true });
        Assert.True(additions.Committed, KernelJson.Canonical(additions.Errors));
        Assert.Empty(Assert.Single(additions.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>()).Held);
        Assert.DoesNotContain(additions.Steps, s => s.Command is SetLedgerSetup);

        // Nothing waits, so the additions bring the company to the current version: no admin step is left.
        Assert.Equal(EstonianSetup.Version, kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, Ee))?.Version);
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, "2900"), kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company)));
    }

    /// <summary>
    /// Supplies the Estonian pack code with the previous version's content while <see cref="Pack"/> is set, and passes the
    /// request on (to the current pack) when it is null. Install it after the Estonian localization.
    /// </summary>
    private sealed class PackModule(SetupPack pack) : IModule
    {
        public SetupPack? Pack { get; set; } = pack;

        public string Name => "ee-before-year-end";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(this));

        private sealed class Supplier(PackModule owner) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                owner.Pack is { } pack && request.PackCode == pack.Code ? pack : previous;
        }
    }
}
