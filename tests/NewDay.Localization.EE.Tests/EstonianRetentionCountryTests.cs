using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>Asks the retention slot (spec personal-data decision 9) for a record of <paramref name="RecordDate"/> in the context's company.</summary>
[ContractName("probe.retention")]
public sealed record ProbeRetention(Guid CommandId, DateOnly RecordDate) : Command(CommandId);

/// <summary>The retention slot's answer: the last day to keep the record.</summary>
[ContractName("probe.retention-answered")]
public sealed record RetentionAnswered(DateOnly LastDay) : Event;

public sealed record RetentionProbeState(int Count);

/// <summary>A test module that asks <see cref="PersonalDataSlots.Retention"/> the way the kernel's erasure does, and records the answer.</summary>
public sealed class RetentionProbeModule : IModule
{
    public string Name => "probe-retention";

    public void Register(IModuleBuilder builder) => builder
        .Event<RetentionAnswered>()
        .Projection<RetentionProbeState>("probe-retention.answers", (s, _) => new RetentionProbeState((s?.Count ?? 0) + 1))
        .Handle<ProbeRetention>((c, reads) =>
        {
            var lastDay = reads.Provide(PersonalDataSlots.Retention, new RetentionRequest(reads.Context.Company, c.RecordDate));
            return Decision.Emit(StreamId.For("probe-retention.answers", c.CommandId), new RetentionAnswered(lastDay));
        });
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD83-PD84 (#451): the Estonian retention (decision 9: the last day of the
/// opened financial year that holds the record, plus seven years) answers only for a company whose country is EE. A
/// company in another country (FI) gets no answer from it, so the slot's default applies: with no other provider,
/// <c>kernel.no-provider</c> (PD22). Both companies live in one tenant with the same modules installed.
/// </summary>
public sealed class EstonianRetentionCountryTests
{
    private static readonly CommandContext Estonia = TestContexts.Default;

    private static readonly CommandContext Finland = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000f1")) };

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static Guid Id() => Guid.NewGuid();

    private static IModule[] Modules() => [new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new RetentionProbeModule()];

    private static CreateCompany NewCompany(CommandContext context, string country) =>
        new(Id(), context.Company.Value, country == "EE" ? "Demo OÜ" : "Demo Oy", "12345678", "EUR", country, new DateOnly(2026, 1, 1));

    private static void Run(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>A kernel with company A (EE, optionally with the Estonian pack) and company F (FI, no pack) in one tenant.</summary>
    private static InMemoryKernel NewKernel(bool estonianPack = true)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()));
        Run(kernel, Estonia, NewCompany(Estonia, "EE"));
        if (estonianPack)
        {
            Run(kernel, Estonia, new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));
        }

        Run(kernel, Finland, NewCompany(Finland, "FI"));
        return kernel;
    }

    private static DateOnly Answered(ExecutionResult result)
    {
        Assert.True(result.Succeeded, KernelJson.Canonical(result.Errors));
        return Assert.IsType<RetentionAnswered>(Assert.Single(result.Events).Event).LastDay;
    }

    // --- PD83: an Estonian company gets the Estonian answer --------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PD83_an_estonian_company_keeps_a_2026_record_until_31_December_2033(bool estonianPack)
    {
        // [SCENARIO] PD83: the country decides, not whether the pack was applied. Simulate equals execute.
        var kernel = NewKernel(estonianPack);
        var probe = new ProbeRetention(Id(), Nov5);

        var simulated = kernel.Simulate(Estonia, CommandPlan.Of(probe));
        var executed = kernel.Execute(Estonia, CommandPlan.Of(probe));

        Assert.Equal(new DateOnly(2033, 12, 31), Answered(simulated));
        Assert.Equal(new DateOnly(2033, 12, 31), Answered(executed));
    }

    [Fact]
    public void PD83_a_record_in_the_next_opened_year_is_kept_one_year_longer()
    {
        // [SCENARIO] PD83: 5 Nov 2027 in the opened year 2027 -> 31 Dec 2034.
        var kernel = NewKernel();
        Run(kernel, Estonia, new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)));

        Assert.Equal(new DateOnly(2034, 12, 31), Answered(kernel.Execute(Estonia, CommandPlan.Of(new ProbeRetention(Id(), new DateOnly(2027, 11, 5))))));
    }

    // --- PD84: a company in another country gets no Estonian answer ------------------------------

    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2026-11-05")]
    [InlineData("2026-12-31")]
    public void PD84_a_finnish_company_gets_no_answer_from_the_estonian_provider(string recordDate)
    {
        // [SCENARIO] PD84: F's financial year 2026 is opened like A's, so the bug answers 31 Dec 2033 here; the fix gives
        // no answer, and with no other provider the slot's default is kernel.no-provider, on simulate and on execute.
        var kernel = NewKernel();
        var probe = new ProbeRetention(Id(), DateOnly.Parse(recordDate, System.Globalization.CultureInfo.InvariantCulture));

        foreach (var result in new[] { kernel.Simulate(Finland, CommandPlan.Of(probe)), kernel.Execute(Finland, CommandPlan.Of(probe)) })
        {
            Assert.False(result.Succeeded, $"FI must get no Estonian retention, got {KernelJson.Canonical(result.Events.Select(e => e.Event))}");
            Assert.Empty(result.Events);
            Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.NoProvider);
        }
    }

    [Fact]
    public void PD84_the_estonian_company_in_the_same_tenant_still_gets_its_answer_after_the_finnish_one_asked()
    {
        // [SCENARIO] PD84: the answer is per company, never per tenant or per installed module; asking for F first changes
        // nothing for A.
        var kernel = NewKernel();

        var finnish = kernel.Execute(Finland, CommandPlan.Of(new ProbeRetention(Id(), Nov5)));
        var estonian = kernel.Execute(Estonia, CommandPlan.Of(new ProbeRetention(Id(), Nov5)));

        Assert.Contains(finnish.Errors, e => e.Code == KernelErrorCodes.NoProvider);
        Assert.Equal(new DateOnly(2033, 12, 31), Answered(estonian));
    }
}
