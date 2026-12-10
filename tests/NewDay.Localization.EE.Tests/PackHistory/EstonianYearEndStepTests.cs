using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Localization.EE.Tests.EstonianHistoryKit;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/year-end-close.md YE4 with erratum YEE26 "The EE step" (#71; review of #547, m2): version 19's step that sets
/// the year-end result account 2990 is skipped where 2990 cannot be one: a company on 18 that recategorised 2990 as
/// non-equity, or made it a control account, applies v19 without a refusal (by the worker's additions and by a person);
/// its ledger setup keeps no year-end result account. Since EE v20 (spec vat-returns-history "EE pack v20", E6) the
/// worker's run also holds v20's two press steps, so it leaves the company on 18 until a person applies; then it is on 22 (v21 adds only the planning series, skipped without planning; v22 only steps gated on inventory).
/// </summary>
public sealed class EstonianYearEndStepTests
{
    private const string Step = "ledger-setup:year-end-result-account";

    private const string ResultForTheYear = "2990";

    private static readonly CompanyId Ee18Company = Company;

    private static LedgerSetupState? Setup(InMemoryKernel kernel) => kernel.State<LedgerSetupState>(LedgerStreams.Setup(Ee18Company));

    public static TheoryData<string> Changes => new() { "liability", "income", "control" };

    /// <summary>A company on 18 whose 2990 can no longer be the result account.</summary>
    private static InMemoryKernel On18With2990Changed(string change)
    {
        var kernel = OnVersion(18, "none", rename1500: false);
        Assert.Null(Setup(kernel)!.YearEndResultAccount);
        Command command = change switch
        {
            "liability" => new UpdateAccount(Guid.NewGuid(), ResultForTheYear, Category: AccountCategory.Liability),
            "income" => new UpdateAccount(Guid.NewGuid(), ResultForTheYear, Category: AccountCategory.Income),
            "control" => new CreateVendorPostingGroup(Guid.NewGuid(), "EQ", "Owners", ResultForTheYear),
            _ => throw new ArgumentOutOfRangeException(nameof(change)),
        };
        Given(kernel, Person, command);
        return kernel;
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void YE4_a_person_applying_19_skips_the_step_and_is_not_refused(string change)
    {
        var kernel = On18With2990Changed(change);

        var result = Run(kernel, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));

        Assert.True(result.Committed, change + ": " + KernelJson.Canonical(result.Errors));
        Assert.DoesNotContain(result.Steps, s => s.Command is SetLedgerSetup);
        Assert.Null(Setup(kernel)!.YearEndResultAccount);
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void YE4_the_workers_additions_from_18_commit_and_hold_only_v20s_press_steps(string change)
    {
        var kernel = On18With2990Changed(change);

        var result = Run(kernel, SystemRun(18, 22), Additions());

        Assert.True(result.Committed, change + ": " + KernelJson.Canonical(result.Errors));
        var applied = Assert.Single(result.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
        Assert.DoesNotContain(Step, applied.Held);
        Assert.Equal(["tax-rate:PRESS:2022-08-01", "tax-rate-correction:PRESS:2022-01-01"], applied.Held);
        Assert.Empty(result.Events.Select(e => e.Event).OfType<CountryPackAdditionsRefused>());
        Assert.DoesNotContain(result.Steps, s => s.Command is SetLedgerSetup);
        Assert.Null(Setup(kernel)!.YearEndResultAccount);
        Assert.Equal(18, Applied(kernel)!.Version);
    }

    [Fact]
    public void YE4_with_2990_unchanged_the_step_waits_for_a_person_and_then_sets_2990()
    {
        // The control case: the same company without the change holds the step and the person's apply sets 2990.
        var kernel = OnVersion(18, "none", rename1500: false);

        var additions = Run(kernel, SystemRun(18, 22), Additions());
        Assert.Contains(Step, Assert.Single(additions.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>()).Held);
        Assert.Null(Setup(kernel)!.YearEndResultAccount);

        var apply = Run(kernel, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));

        Assert.True(apply.Committed, KernelJson.Canonical(apply.Errors));
        Assert.Equal(ResultForTheYear, Setup(kernel)!.YearEndResultAccount);
        Assert.Equal(22, Applied(kernel)!.Version);
    }
}
