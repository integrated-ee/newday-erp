using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// What a tenant may have done to company C1 after it applied XL v1 and before v2 arrives (the givens of the properties
/// AP14 and AP31): each flag is one change. <see cref="All"/> enumerates every combination.
/// </summary>
/// <param name="Rename1000">Renamed 1000 (the pack's update and setup X become moot).</param>
/// <param name="NoDirect1000">Turned direct posting off on 1000 themselves, keeping the pack's name.</param>
/// <param name="GroupByHand">Created group G by hand, without a default.</param>
/// <param name="Row2025">Added the 2025-07-01 row of STD by hand.</param>
/// <param name="Account2000">Created account 2000 by hand.</param>
public sealed record XlTenantChanges(bool Rename1000, bool NoDirect1000, bool GroupByHand, bool Row2025, bool Account2000)
{
    public static XlTenantChanges None { get; } = new(false, false, false, false, false);

    public static IEnumerable<XlTenantChanges> All() =>
        from bits in Enumerable.Range(0, 32)
        select new XlTenantChanges((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0);

    public IEnumerable<Command> Commands()
    {
        if (Rename1000)
        {
            yield return new UpdateAccount(Guid.NewGuid(), "1000", Name: "Our cash");
        }

        if (NoDirect1000)
        {
            yield return new UpdateAccount(Guid.NewGuid(), "1000", DirectPosting: false);
        }

        if (GroupByHand)
        {
            yield return new CreateToyGroup(Guid.NewGuid(), "G");
        }

        if (Row2025)
        {
            yield return new SetTaxRate(Guid.NewGuid(), "STD", Xl.Jul2025, 24m);
        }

        if (Account2000)
        {
            yield return new CreateAccount(Guid.NewGuid(), "2000", "Our bank", AccountCategory.Asset);
        }
    }

    public override string ToString() =>
        string.Join("+", new[] { (Rename1000, "rename"), (NoDirect1000, "no-direct"), (GroupByHand, "group"), (Row2025, "row"), (Account2000, "2000") }
            .Where(x => x.Item1).Select(x => x.Item2).DefaultIfEmpty("none"));
}

/// <summary>Kernels for the XL scenarios: C1 (the default company, country XL) on XL v1, the module then answering v2.</summary>
public static class XlCompany
{
    public static readonly CompanyId C1 = TestContexts.Default.Company;

    public static CreateCompany NewCompany(Guid? company = null, string country = Xl.Code) =>
        new(Guid.NewGuid(), (company ?? C1.Value), "Toy Ltd", "12345678", "EUR", country, new DateOnly(2026, 1, 1));

    /// <summary>Runs each command as its own plan in <paramref name="context"/>; fails unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>A kernel with finance, the toy module and <paramref name="more"/>; C1 applied XL v1, then the module answers its installed version.</summary>
    public static (InMemoryKernel Kernel, ToyXlModule Toy) OnV1(XlTenantChanges? changes = null, ToyXlModule? toy = null, params IModule[] more)
    {
        toy ??= new ToyXlModule();
        var kernel = new InMemoryKernel([new FinanceModule(), toy, .. more]);
        toy.Content = 1;
        Given(kernel, Xl.Person, NewCompany(), new ApplyCountryPack(Guid.NewGuid(), Xl.Code));
        Given(kernel, Xl.Person, [.. (changes ?? XlTenantChanges.None).Commands()]);
        toy.Content = toy.Installed;
        Assert.Equal(1, Xl.Applied(kernel)?.Version);
        return (kernel, toy);
    }

    /// <summary>The planner's answer for the current pack the provider gives, as (key, auto) pairs.</summary>
    public static async Task<(string Key, bool Auto)[]> PlanAsync(InMemoryKernel kernel, SetupPack pack, CompanyId? company = null)
    {
        var plan = await kernel.ReadCommittedAsync(
            TestContexts.Default with { Company = company ?? C1 },
            reads => SetupPackPlanner.Plan(pack, company ?? C1, reads),
            TestContext.Current.CancellationToken);
        return [.. plan.Select(p => (p.Step.Key, p.Auto))];
    }

    /// <summary>Executes <paramref name="plan"/> as <paramref name="context"/> after simulating it; asserts simulate equals commit (AP-P2) and that the simulation wrote nothing.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var before = kernel.Log.Count;
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, kernel.Log.Count);
        var executed = kernel.Execute(context, plan);
        Assert.Equal(KernelJson.Canonical(Shape(simulated)), KernelJson.Canonical(Shape(executed)));
        return executed;
    }

    /// <summary>What simulate and execute must agree on: per step the command, events, entries, numbers and errors.</summary>
    public static object Shape(ExecutionResult result) => result.Steps.Select(s => new
    {
        Command = s.Command,
        Events = s.Events,
        Entries = s.JournalEntries,
        Numbers = s.Numbers.Select(n => n.Series).ToArray(),
        Errors = s.Errors.Select(e => new { e.Code, e.Field, e.Rule }).ToArray(),
    }).ToArray();
}
