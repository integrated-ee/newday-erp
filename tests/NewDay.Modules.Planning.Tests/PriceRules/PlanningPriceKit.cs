using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Orders.Tests.PriceRules;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Planning.Tests.PriceRules;

/// <summary>
/// PRICE RULES PENDING MEMBER of Planning (test-first, #549): <c>SavedProposal.PriceDefaulted</c> (decision 14). THE
/// IMPLEMENTATION REPLACES THE BODY WITH THE EXPRESSION IN ITS COMMENT.
/// </summary>
public static class PendingPlanningPrice
{
    /// <summary><c>proposal.PriceDefaulted</c></summary>
    public static bool? PriceDefaultedOf(SavedProposal proposal) => proposal.PriceDefaulted;
}

/// <summary>
/// G-PRICE with Planning installed (docs/specs/price-rules.md *Givens*): the orders givens of <see cref="PriceKit"/> on a
/// kernel with Manufacturing and Planning after the orders modules, a fixed clock (the approvals of PR35 need a recent
/// sign-in), and the sourcing of W: at V1 from 1 Nov 11.80 EUR and from 20 Nov 12.10 EUR; at V2 from 1 Nov 13.00 USD.
/// K has no sourcing. Sets are saved without a basis (X2) at MAIN by person P.
/// </summary>
public static class PlanningPriceKit
{
    public static readonly DateTimeOffset ClockNow = new(2026, 11, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Ann: person P, signed in now (she accepts).</summary>
    public static CommandContext Ann => TestContexts.SignedIn(ClockNow);

    /// <summary>Ben: another person, signed in now (he approves).</summary>
    public static CommandContext Ben => TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = ClockNow };

    public static Command[] Sourcing() =>
    [
        new SetSourcing(Id(), W, V1, Nov(1), 11.80m, "EUR"),
        new SetSourcing(Id(), W, V1, Nov(20), 12.10m, "EUR"),
        new SetSourcing(Id(), W, V2, Nov(1), 13.00m, Usd),
    ];

    public static IModule[] PlanningModules() => [new ManufacturingModule(), new PlanningModule()];

    /// <summary>G-PRICE with Planning and its sourcing (and G-TOY-PRICE unless <paramref name="toys"/> is false), then <paramref name="more"/>.</summary>
    public static PriceWorld PlanningWorld(bool toys = true, params Command[] more) =>
        World(toys, PlanningModules(), new Clock(ClockNow), [.. Sourcing(), .. more]);

    /// <summary>The same world on a catalog without G-TOY-PRICE (the toy module uninstalled), the log replayed.</summary>
    public static PriceWorld Uninstall(PriceWorld w) =>
        new(w.Kernel.Replay(ModuleCatalog.Build(PriceModules(w.Spy, toys: false, PlanningModules()))), w.Spy);

    /// <summary>A purchase proposal at MAIN: order 12 Nov, due 20 Nov, V1 EUR unless said otherwise.</summary>
    public static ProposalInput PurchaseProposal(string id, string item, decimal quantity, decimal? price = null, Guid? vendor = null, string currency = "EUR", DateOnly? order = null, DateOnly? due = null) =>
        new(id, ProposalKind.Purchase, item, due ?? Nov(20), Quantity: quantity, OrderDate: order ?? Nov(12), VendorId: vendor ?? V1, UnitPrice: price, Currency: currency);

    /// <summary><c>planning.save-proposals</c> at MAIN without a basis (X2), as of 12 Nov.</summary>
    public static SaveProposals SaveWithoutBasis(string setId, params ProposalInput[] proposals) => new(Id(), Main, Nov(12), proposals, setId);

    /// <summary>The proposals a save stored.</summary>
    public static SavedProposal[] Saved(ExecutionResult result) =>
        [.. Assert.Single(result.Events.Select(e => e.Event).OfType<ProposalsSaved>()).Proposals];

    /// <summary>The steps of an acceptance that create purchase orders.</summary>
    public static StepResult[] PurchaseSteps(ExecutionResult result) => [.. result.Steps.Where(s => s.Command is CreatePurchaseOrder)];

    /// <summary>The purchase order lines of the one purchase follow-up step, as <c>lineNo item q×price=amount marker</c>.</summary>
    public static string[] PurchaseFollowUpLines(ExecutionResult result)
    {
        var step = Assert.Single(PurchaseSteps(result));
        var created = Assert.Single(step.Events.Select(e => e.Event).OfType<PurchaseOrderCreated>());
        return [.. created.Lines.Select(Text)];
    }
}
