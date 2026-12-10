using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §6 "Simulation, replay and concurrency", in memory: PR40 (simulate is execute, read set
/// included) and PR41 (re-simulating a committed command's decided command at its recorded read versions gives the same
/// prices, amounts and numbers; only a rule-set marker comes back null, decision 9). The state at a command's recorded
/// read versions is the state after the commands committed before it (one writer), as in rule-bindings RB53. PR42 and
/// PR43 are on PostgreSQL (<see cref="PricePostgresTests"/>).
/// </summary>
public sealed class PriceSimulationTests
{
    [Fact]
    public void PR40_the_simulation_returns_the_decided_command_events_read_set_and_number_preview_that_execute_commits()
    {
        // [SCENARIO] PR40
        var w = Pr10();
        var command = SalesOrder(Nov(12), SLine(W, 8m));
        var before = Footprint(w.Kernel);

        var simulated = w.Kernel.Simulate(Person, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(w.Kernel));
        var executed = w.Kernel.Execute(Person, CommandPlan.Of(command));

        Assert.True(executed.Committed, Json(executed.Errors));
        var decided = Assert.Single(Assert.IsType<CreateSalesOrder>(simulated.Steps[0].Command).Lines);
        Assert.Equal((20.000000m, PriceToys.ListPrice), (PendingPrice.UnitPriceOf(decided)!.Value, PendingPrice.PriceRuleOf(decided)));
        Assert.Equal(Json(simulated.Steps[0].Command), Json(executed.Steps[0].Command));
        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        Assert.Equal(Reads(simulated).Order(StringComparer.Ordinal), Reads(executed).Order(StringComparer.Ordinal));
        Assert.Equal(simulated.Numbers.Select(n => n.Value), executed.Numbers.Select(n => n.Value));
        Assert.Equal("SO-1", Assert.Single(executed.Numbers).Value);
        Assert.Equal(Json(executed.Steps[0].Command), Json(AuditOf(w.Kernel, command.CommandId).Command));
    }

    /// <summary>A world and the commands committed on it after its givens, so a prefix can be rebuilt.</summary>
    private sealed class History(Func<PriceWorld> start)
    {
        private readonly List<(CommandContext Context, Command Command)> _done = [];

        public PriceWorld World { get; } = start();

        public int Count => _done.Count;

        /// <summary>Simulates then executes; records it when it committed.</summary>
        public ExecutionResult Run(Command command, CommandContext? context = null)
        {
            var (_, executed) = Both(World, command, context);
            if (executed.Committed)
            {
                _done.Add((context ?? Person, command));
            }

            return executed;
        }

        /// <summary>A fresh world with the first <paramref name="count"/> committed commands run again.</summary>
        public PriceWorld At(int count)
        {
            var w = start();
            foreach (var (context, command) in _done.Take(count))
            {
                Assert.True(w.Kernel.Execute(context, CommandPlan.Of(command)).Committed);
            }

            return w;
        }
    }

    /// <summary>What must come back the same: per line the number, item, quantity, price and amount; the numbers; the errors.</summary>
    private static string Decision(ExecutionResult r) => Json(new
    {
        sales = r.Events.Select(e => e.Event).OfType<SalesOrderCreated>().SelectMany(c => c.Lines)
            .Concat(r.Events.Select(e => e.Event).OfType<SalesOrderChanged>().SelectMany(c => c.Lines))
            .Select(l => $"{l.LineNo} {l.ItemNo} {N(l.Quantity)} {N(l.UnitPrice)} {N(l.Amount)}"),
        purchase = r.Events.Select(e => e.Event).OfType<PurchaseOrderCreated>().SelectMany(c => c.Lines)
            .Concat(r.Events.Select(e => e.Event).OfType<PurchaseOrderChanged>().SelectMany(c => c.Lines))
            .Select(l => $"{l.LineNo} {l.ItemNo} {N(l.Quantity)} {N(l.UnitPrice)} {N(l.Amount)}"),
        numbers = r.Numbers.Select(n => n.Value),
        errors = r.Errors.Select(e => $"{e.Code} {e.Field}"),
    });

    private static string?[] Markers(ExecutionResult r) =>
    [
        .. r.Events.Select(e => e.Event).OfType<SalesOrderCreated>().SelectMany(c => c.Lines).Select(l => PendingPrice.PriceRuleOf(l)),
        .. r.Events.Select(e => e.Event).OfType<SalesOrderChanged>().SelectMany(c => c.Lines).Select(l => PendingPrice.PriceRuleOf(l)),
        .. r.Events.Select(e => e.Event).OfType<PurchaseOrderCreated>().SelectMany(c => c.Lines).Select(l => PendingPrice.PriceRuleOf(l)),
        .. r.Events.Select(e => e.Event).OfType<PurchaseOrderChanged>().SelectMany(c => c.Lines).Select(l => PendingPrice.PriceRuleOf(l)),
    ];

    /// <summary>Re-simulates the audit record's decided command of the <paramref name="index"/>-th committed command.</summary>
    private static ExecutionResult Resimulate(History h, int index, ExecutionResult committed)
    {
        var decided = AuditOf(h.World.Kernel, committed.Steps[0].Command.CommandId).Command;
        var at = h.At(index);
        var again = at.Kernel.Simulate(Person, CommandPlan.Of(decided));
        Assert.True(again.Succeeded, Json(again.Errors));
        return again;
    }

    [Fact]
    public void PR41_re_simulating_PR4_gives_an_identical_decision()
    {
        // [SCENARIO] PR41: PR4's marker was null, so its decision is identical, marker included.
        var h = new History(() => Toys());
        var committed = h.Run(PurchaseOrder(Nov(12), lines: PLine(W, 5m)));

        var again = Resimulate(h, 0, committed);

        Assert.Equal(Decision(committed), Decision(again));
        Assert.Equal(Markers(committed), Markers(again));
        Assert.Equal(new string?[] { null }, Markers(again));
    }

    [Fact]
    public void PR41_re_simulating_PR10_PR18_and_PR20_gives_the_same_prices_and_numbers_and_only_rule_priced_markers_come_back_null()
    {
        // [SCENARIO] PR41 for PR10, PR18 and PR20 in one history (each command's prefix rebuilt).
        // PR18's price change (toy-price version 2) is a recorded command, so the prefix of PR18 includes it.
        var full = new History(Pr10);
        var pr10 = full.Run(SalesOrder(Nov(12), SLine(W, 8m)));
        full.Run(new SetToyPrice(Id(), W, 21.00m, "EUR"));
        var pr18 = full.Run(ChangeSo("SO-1", SLine(W, 9m, lineNo: 1), SLine(W, 2m)));
        var pr20a = full.Run(SalesOrder(Nov(12), SLine(W, 8m, 15.00m, priceRule: PriceToys.ListPrice)));
        var pr20c = full.Run(SalesOrder(Nov(12), SLine(W, 8m, priceRule: "acme.other")));
        Assert.All(new[] { pr10, pr18, pr20a, pr20c }, r => Assert.True(r.Committed, Json(r.Errors)));

        // Only the lines the rule priced lose the marker. PR18's line 1 is case (a) on re-simulate too: its explicit price
        // equals the stored one and item and currency are unchanged, so it keeps toy.list-price (decision 9, PR19).
        var cases = new (ExecutionResult Committed, int Index, string?[] After)[]
        {
            (pr10, 0, [null]),
            (pr18, 2, [PriceToys.ListPrice, null]),
            (pr20a, 3, [null]),
            (pr20c, 4, [null]),
        };
        foreach (var (committed, index, after) in cases)
        {
            var again = Resimulate(full, index, committed);

            Assert.Equal(Decision(committed), Decision(again));
            Assert.Equal(after, Markers(again));
        }

        // The markers that were set: PR10's line, PR18's two lines, PR20's third order; PR20's first had none.
        Assert.Equal(new string?[] { PriceToys.ListPrice }, Markers(pr10));
        Assert.Equal(new string?[] { PriceToys.ListPrice, PriceToys.ListPrice }, Markers(pr18));
        Assert.Equal(new string?[] { null }, Markers(pr20a));
        Assert.Equal(new string?[] { PriceToys.ListPrice }, Markers(pr20c));
    }

    [Fact]
    public void PR104_a_re_simulated_decided_command_asks_no_provider()
    {
        // Decision 9: the decided command has the price, so the rule is not asked (and so the marker is cleared).
        var h = new History(Pr10);
        var committed = h.Run(SalesOrder(Nov(12), SLine(W, 8m)));
        var decided = AuditOf(h.World.Kernel, committed.Steps[0].Command.CommandId).Command;
        var at = h.At(0);
        at.Spy.Reset();

        var again = at.Kernel.Simulate(Person, CommandPlan.Of(decided));

        Assert.True(again.Succeeded, Json(again.Errors));
        Assert.Equal(0, at.Spy.AllCalls);
        Assert.DoesNotContain(ReadStreams(again), s => s.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal) && !s.EndsWith(":" + KernelSlots.SeriesChoice.Name, StringComparison.Ordinal)); // #549 RDN80: numbering reads its own binding
    }
}
