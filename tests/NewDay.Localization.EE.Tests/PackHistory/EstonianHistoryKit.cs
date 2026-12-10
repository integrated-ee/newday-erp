using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// In-memory kernels for the shipped-pack scenarios of docs/specs/auto-pack-updates.md (#505): an EE company that applied
/// <see cref="EstonianPackHistory.At"/>(v) with today's <c>countrypack.apply</c>, then meets the installed pack (17).
/// The modules are those of the shipped distribution in hook order, with the optional inventory, orders and
/// manufacturing modules chosen per case; the history module comes last so its content provider answers first.
/// </summary>
public static class EstonianHistoryKit
{
    public const string Ee = EstonianLocalizationModule.PackCode;

    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>A person (the default test context) who applies packs by hand.</summary>
    public static CommandContext Person => TestContexts.Default;

    /// <summary>The optional module combinations AP53 and AP-P1 run over.</summary>
    public static IReadOnlyList<string> Combinations { get; } = ["none", "inventory", "inventory+orders", "inventory+orders+manufacturing"];

    /// <summary>Every optional module.</summary>
    public static IModule[] AllOptional => Optional("inventory+orders+manufacturing");

    /// <summary>The optional modules of a combination.</summary>
    public static IModule[] Optional(string combination) => combination switch
    {
        "none" => [],
        "inventory" => [new InventoryModule()],
        "inventory+orders" => [new InventoryModule(), new OrdersModule()],
        "inventory+orders+manufacturing" => [new InventoryModule(), new OrdersModule(), new ManufacturingModule()],
        _ => throw new ArgumentOutOfRangeException(nameof(combination), combination, null),
    };

    public static InMemoryKernel Kernel(EstonianPackHistoryModule history, IModule[] optional) => new(
    [
        new FinanceModule(), new LedgerModule(), new PaymentsModule(), new PurchasePaymentsModule(), new PurchasingModule(), new SalesModule(),
        .. optional,
        new EuLocalizationModule(), new EstonianLocalizationModule(), history,
    ]);

    /// <summary>Creates the EE company and applies pack EE at <paramref name="version"/> as a person; the provider then answers the installed pack.</summary>
    public static void ApplyAt(InMemoryKernel kernel, EstonianPackHistoryModule history, int version)
    {
        history.Version = version;
        Given(kernel, Person,
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), Ee));
        history.Version = null;
        Assert.Equal(version, Applied(kernel)?.Version);
    }

    /// <summary>A company on <paramref name="version"/>, optionally with 1500 renamed by the tenant, the provider answering 17.</summary>
    public static InMemoryKernel OnVersion(int version, string combination, bool rename1500)
    {
        var history = new EstonianPackHistoryModule();
        var kernel = Kernel(history, Optional(combination));
        ApplyAt(kernel, history, version);
        if (rename1500)
        {
            RenameStockAccount(kernel);
        }

        return kernel;
    }

    public static void RenameStockAccount(InMemoryKernel kernel) =>
        Given(kernel, Person, new UpdateAccount(Guid.NewGuid(), EstonianAccounts.Inventory, Name: "Our stock"));

    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>The context the worker uses: the system actor, the reason and the vouched country-pack source (section 4).</summary>
    public static CommandContext SystemRun(int from, int version = 17) => TestContexts.Default with
    {
        Actor = SetupPacks.UpdateActor,
        OnBehalfOf = null,
        Provenance = new Provenance(
            FormattableString.Invariant($"Country pack {Ee} {from} → {version}: automatic additions."),
            [new SourceReference("country-pack", FormattableString.Invariant($"{Ee}@{version}"))]) { Vouched = true },
    };

    /// <summary>One <c>countrypack.apply-additions</c> of EE as an add-only plan.</summary>
    public static CommandPlan Additions(string pack = Ee) =>
        new(Guid.NewGuid(), [new ApplyCountryPackAdditions(Guid.NewGuid(), pack)]) { AddOnly = true };

    public static AppliedSetupPackState? Applied(InMemoryKernel kernel, string pack = Ee) =>
        kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, pack));

    /// <summary>Simulates, asserts the simulation wrote nothing, executes, and asserts simulate equals commit (AP-P2).</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var before = kernel.Log.Count;
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, kernel.Log.Count);
        var executed = kernel.Execute(context, plan);
        Assert.Equal(KernelJson.Canonical(Shape(simulated)), KernelJson.Canonical(Shape(executed)));
        return executed;
    }

    private static object Shape(ExecutionResult result) => result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        Entries = s.JournalEntries,
        Numbers = s.Numbers.Select(n => n.Series).ToArray(),
        Errors = s.Errors.Select(e => new { e.Code, e.Field, e.Rule }).ToArray(),
    }).ToArray();

    /// <summary>The planner's answer for the installed pack, as (key, auto) pairs.</summary>
    public static async Task<(string Key, bool Auto)[]> PlanAsync(InMemoryKernel kernel)
    {
        var plan = await kernel.ReadCommittedAsync(Person, reads => SetupPackPlanner.Plan(EstonianSetup.Pack, Company, reads), TestContext.Current.CancellationToken);
        return [.. plan.Select(p => (p.Step.Key, p.Auto))];
    }
}
