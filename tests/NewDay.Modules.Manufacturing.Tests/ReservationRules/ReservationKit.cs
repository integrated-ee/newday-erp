using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// G-RES of docs/specs/reservation-due-date-numbering-rules.md on a harness: G-COIL (COIL-1000/PLANT lot K-2 30 m and lot
/// K-4 2 m) and three draft BLANK-B orders of 10 (component line 1: COIL-1000 30 m at PLANT). <see cref="Mo91"/> starts
/// 8 Dec, due 9 Dec; <see cref="Mo92"/> starts 5 Dec, due 6 Dec; <see cref="Mo93"/> is as MO-91 with planned lot K-4 2 on
/// line 1. The numbers are what the orders drew (the spec's "MO-91" is a name, not a number).
/// </summary>
public sealed record ResWorld(ManufacturingHarness H, ReservationSpy Spy, CompanyId Company, string Mo91, string Mo92, string Mo93)
{
    public InMemoryKernel Kernel => H.Kernel;
}

/// <summary>The givens, the binding and running helpers of the reservation rule tests.</summary>
public static class ReservationKit
{
    public const string Slot = PendingReservation.SlotName;

    /// <summary>Company B of G-CO.</summary>
    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>The texts of the slot's checks (Model §1, Checks), by check number.</summary>
    public static readonly IReadOnlyDictionary<int, string> CheckText = new Dictionary<int, string>
    {
        [1] = "Each lot appears once, with a quantity above 0 and at most 6 decimals.",
        [2] = "A lot must be on hand at the line's location.",
        [3] = "A lot's reservation must be within what is free of that lot.",
        [4] = "The reservation must be within the line's open quantity and what is free at the location.",
        [5] = "A change may not lower what the line already holds.",
    };

    /// <summary>The releases of G-RES are dated 2 Dec.</summary>
    public static DateOnly ReleaseDate => Dec(2);

    /// <summary>
    /// Changes are dated 8 Dec: a change is an order row and may not be dated before the order's start
    /// (<c>production.posting-before-order</c>; MO-91 and MO-93 start on 8 Dec). The spec gives no date for them.
    /// </summary>
    public static DateOnly ChangeDate => Dec(8);

    /// <summary>Closes are dated 9 Dec, after every G-RES order's start.</summary>
    public static DateOnly CloseDate => Dec(9);

    /// <summary>Person P in company A.</summary>
    public static CommandContext P => TestContexts.Default;

    /// <summary>Person P in company B.</summary>
    public static CommandContext InB => TestContexts.Default with { Company = CompanyB };

    // ---- worlds -----------------------------------------------------------------------------------------------------------

    public static IModule[] ModulesWith(ReservationSpy? spy) => [.. TestModules(), .. spy is null ? [] : new IModule[] { new ReservationToys(spy) }];

    /// <summary>The M1 givens, G-STOCK and G-COIL for <paramref name="company"/>: the givens of the harness of M2's CoilHarness.</summary>
    public static Command[] CoilGivens(CompanyId company) =>
    [
        .. Givens().Select(c => c is CreateCompany create ? create with { CompanyId = company.Value } : c),
        .. GStock(), .. CoilItems(), .. Gr80(),
    ];

    /// <summary>G-RES's three draft orders.</summary>
    public static Command[] GResOrders() =>
    [
        new CreateProductionOrder(Id(), BlankB, Plant, Dec(8), 10m, DueDate: Dec(9)),
        new CreateProductionOrder(Id(), BlankB, Plant, Dec(5), 10m, DueDate: Dec(6)),
        new CreateProductionOrder(Id(), BlankB, Plant, Dec(8), 10m, DueDate: Dec(9), PlannedLots: [new ProductionPlannedLot(1, "K-4", 2m)]),
    ];

    /// <summary>
    /// G-RES in company A (and in company B too when <paramref name="withB"/>), with G-TOY-RES unless <paramref name="toys"/>
    /// is false. No binding record. The spy is reset.
    /// </summary>
    public static ResWorld World(bool toys = true, bool withB = false)
    {
        var spy = new ReservationSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ModulesWith(toys ? spy : null)), new FixedClock(ClockNow));
        var h = new ManufacturingHarness(kernel, Company);
        var numbers = Given(h, P, Company);
        if (withB)
        {
            var b = Given(h, InB, CompanyB);
            Assert.Equal(numbers, b);
        }

        spy.Reset();
        return new ResWorld(h, spy, Company, numbers[0], numbers[1], numbers[2]);
    }

    private static string[] Given(ManufacturingHarness h, CommandContext context, CompanyId company)
    {
        foreach (var command in CoilGivens(company))
        {
            h.Run(command, context);
        }

        return [.. GResOrders().Select(o => No(h.Run(o, context), MoSeries))];
    }

    /// <summary>The same world over another catalog: a restart with <c>toy.reservations</c> uninstalled (RDN23).</summary>
    public static ResWorld WithoutToys(ResWorld w)
    {
        var kernel = w.Kernel.Replay(ModuleCatalog.Build(ModulesWith(null)));
        return w with { H = new ManufacturingHarness(kernel, w.Company), Spy = new ReservationSpy() };
    }

    /// <summary>P binds the slot to <paramref name="provider"/>; must commit.</summary>
    public static ExecutionResult Bind(ResWorld w, string provider, CommandContext? context = null)
    {
        var result = w.H.Run(new SetRuleBinding(Id(), Slot, provider), context ?? P);
        w.Spy.Reset();
        return result;
    }

    /// <summary>Saves <c>toy-priority/{company}:{orderNo}</c>; must commit.</summary>
    public static void SetHold(ResWorld w, string orderNo, bool hold, CommandContext? context = null)
    {
        w.H.Run(new SetToyPriority(Id(), orderNo, hold), context ?? P);
        w.Spy.Reset();
    }

    /// <summary>RDN10's givens: bound to <c>toy.priority</c> (version 1) and <c>toy-priority/{A}:MO-91</c> = Hold (version 1).</summary>
    public static ResWorld Rdn10(bool withB = false)
    {
        var w = World(withB: withB);
        Bind(w, ReservationToys.Priority);
        SetHold(w, w.Mo91, true);
        if (withB)
        {
            SetHold(w, w.Mo91, true, InB);
        }

        return w;
    }

    // ---- commands ---------------------------------------------------------------------------------------------------------

    public static ReleaseProductionOrder ReleaseOf(string orderNo) => new(Id(), orderNo, ReleaseDate);

    /// <summary><c>production.change-order</c> to <paramref name="batches"/> blanks (3 m of COIL-1000 each).</summary>
    public static ChangeProductionOrder ChangeTo(string orderNo, decimal batches) => new(Id(), orderNo, ChangeDate, Quantity: batches);

    public static ReserveProductionMaterial ReserveOf(string orderNo, decimal quantity, string? lot = null) => new(Id(), orderNo, 1, quantity, Lot: lot);

    // ---- running ----------------------------------------------------------------------------------------------------------

    /// <summary>What simulate and execute must agree on: each step's command, events, numbers, errors and read set.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
        reads = s.Reads.Select(r => r.ToString()).Order(StringComparer.Ordinal),
    }));

    /// <summary>Simulates (which must write nothing), then executes through the harness; both must agree, read sets included (design rule 3).</summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Both(ResWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var simulated = w.Kernel.Simulate(context ?? P, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(w.Kernel));
        w.Spy.Reset();
        var executed = w.H.Execute(command, context ?? P);
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; must commit. The spy holds the execute run's calls.</summary>
    public static ExecutionResult Commit(ResWorld w, Command command, CommandContext? context = null)
    {
        var (_, executed) = Both(w, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; must be refused, write nothing and draw nothing.</summary>
    public static ExecutionResult Refuse(ResWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var states = Json(w.Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { s = s.Key.ToString(), v = s.Value.Version }));
        var (_, executed) = Both(w, command, context);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.Equal(before, Footprint(w.Kernel));
        Assert.Equal(states, Json(w.Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { s = s.Key.ToString(), v = s.Value.Version })));
        return executed;
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------

    public static ReservationState? ReservationOf(ResWorld w, string orderNo, CompanyId? company = null) =>
        w.Kernel.State<ReservationState>(InventoryM2Streams.Reservation(company ?? w.Company, Coil1000, Plant, orderNo, 1));

    public static decimal Reserved(ResWorld w, string orderNo, CompanyId? company = null) => ReservationOf(w, orderNo, company)?.Quantity ?? 0m;

    /// <summary>The line's reservation as "lot quantity" texts ("* 28" for any lot), ordinal.</summary>
    public static string[] LotsOf(ResWorld w, string orderNo, CompanyId? company = null) =>
        LotTexts(ReservationOf(w, orderNo, company)?.Lots ?? []);

    public static string[] LotTexts(IEnumerable<LotReservation> lots) =>
        [.. lots.Where(l => l.Quantity != 0m).Select(l => $"{l.Lot ?? "*"} {N(l.Quantity)}").Order(StringComparer.Ordinal)];

    /// <summary>A number without trailing zeros.</summary>
    public static string N(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The single <c>production.material-reserved</c> of <paramref name="orderNo"/> in <paramref name="result"/>.</summary>
    public static ProductionMaterialReserved ReservedEvent(ExecutionResult result, string orderNo) =>
        Assert.Single(Emitted<ProductionMaterialReserved>(result), e => e.OrderNo == orderNo);

    /// <summary>The last committed <c>production.material-reserved</c> of the order's line 1 in the log.</summary>
    public static ProductionMaterialReserved LastReserved(ResWorld w, string orderNo) =>
        w.Kernel.Log.Select(e => e.Event).OfType<ProductionMaterialReserved>().Last(e => e.OrderNo == orderNo && e.ComponentLineNo == 1);

    /// <summary>The read set of every step, as <c>category/key@version</c>.</summary>
    public static string[] Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.ToString()!)];

    public static string BindingOf(CompanyId company) => RuleBindings.RecordOf(company, Slot).ToString();

    /// <summary>Whether any read of the result is of the slot's binding stream (any version).</summary>
    public static bool ReadsBinding(ExecutionResult result, CompanyId company) =>
        result.Steps.SelectMany(s => s.Reads).Any(r => r.Stream == RuleBindings.RecordOf(company, Slot));

    public static string? ArgOf(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    /// <summary>A kernel rule refusal naming the slot and the provider, suggesting <c>rule-binding.set</c>.</summary>
    public static TypedError RuleRefusal(ExecutionResult result, string code, string provider)
    {
        var error = result.Errors.FirstOrDefault(e => e.Code == code);
        Assert.True(error is not null, $"Expected {code}, got {Json(result.Errors)}");
        Assert.Equal(Slot, ArgOf(error!, "slot"));
        Assert.Equal(provider, ArgOf(error!, "provider"));
        Assert.Equal("rule-binding.set", error!.Suggestion?.Command);
        return error;
    }

    public static ProductionOrderStatus StatusOf(ResWorld w, string orderNo, CompanyId? company = null) =>
        w.Kernel.State<ProductionOrderState>(ProductionStreams.Order(company ?? w.Company, orderNo))!.Status;
}
