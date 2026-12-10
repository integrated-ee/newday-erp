using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>One call of a toy reservation provider: the provider, the request, the answer before it and its answer (null when it threw or answered null).</summary>
public sealed record ReservationAsk(string Provider, ReserveMaterialRequest Request, ReserveMaterialResult Previous, ReserveMaterialResult? Result);

/// <summary>Counts every call of the providers of <see cref="ReservationToys"/> (G-TOY-RES's spy).</summary>
public sealed class ReservationSpy
{
    private readonly ConcurrentQueue<ReservationAsk> _asks = new();

    public IReadOnlyList<ReservationAsk> Asks => [.. _asks];

    public int this[string provider] => _asks.Count(a => a.Provider == provider);

    public int AllCalls => _asks.Count;

    public void Hit(ReservationAsk ask) => _asks.Enqueue(ask);

    public void Reset() => _asks.Clear();
}

/// <summary><c>toy.set-priority</c>: saves <c>toy-priority/{company}:{orderNo}</c>.</summary>
[ContractName("toy.set-priority")]
public sealed record SetToyPriority(Guid CommandId, string OrderNo, bool Hold) : Command(CommandId);

/// <summary>The state of <c>toy-priority/{company}:{orderNo}</c> (G-TOY-RES).</summary>
public sealed record ToyPriority(bool Hold);

/// <summary>
/// G-TOY-RES of docs/specs/reservation-due-date-numbering-rules.md: the test module <c>toy.reservations</c> with the rule
/// providers the scenarios name on <c>manufacturing.reserve-material</c>. Each records its calls in a
/// <see cref="ReservationSpy"/>.
/// </summary>
public sealed class ReservationToys(ReservationSpy spy) : IModule
{
    public const string ModuleName = "toy.reservations";

    public const string PriorityCategory = "toy-priority";

    /// <summary>The text <c>toy.throws</c> throws; it must never reach a refusal (RDN22).</summary>
    public const string ThrowSecret = "secret reservation provider detail 7d21";

    public const string Priority = "toy.priority";
    public const string LotsDesc = "toy.lots-desc";
    public const string OverOpen = "toy.over-open";
    public const string UnknownLot = "toy.unknown-lot";
    public const string OverLot = "toy.over-lot";
    public const string DupLot = "toy.dup-lot";
    public const string SevenDecimals = "toy.seven-decimals";
    public const string Throws = "toy.throws";
    public const string Null = "toy.null";
    public const string NullLots = "toy.null-lots";
    public const string NullEntry = "toy.null-entry";

    /// <summary>The providers with their English titles ("Toy priority" and so on; RDN16 shows "Toy priority").</summary>
    public static readonly (string Name, string Title)[] Providers =
    [
        (Priority, "Toy priority"), (LotsDesc, "Toy lots desc"), (OverOpen, "Toy over open"), (UnknownLot, "Toy unknown lot"),
        (OverLot, "Toy over lot"), (DupLot, "Toy dup lot"), (SevenDecimals, "Toy seven decimals"), (Throws, "Toy throws"),
        (Null, "Toy null"), (NullLots, "Toy null lots"), (NullEntry, "Toy null entry"),
    ];

    public static StreamId PriorityOf(CompanyId company, string orderNo) => StreamId.For(PriorityCategory, company.Value.ToString("D") + ":" + orderNo);

    public string Name => ModuleName;

    private static RuleProviderDefinition Def(string name)
    {
        var title = Providers.Single(p => p.Name == name).Title;
        return new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));
    }

    private static ReserveMaterialResult Of(params LotReservation[] lots) => new(lots);

    /// <summary>toy.lots-desc: lots in descending ordinal order, each min(its free, what is left of min(open, free)); none left out with nothing.</summary>
    private static ReserveMaterialResult LotsDescending(ReserveMaterialRequest r)
    {
        var left = Math.Min(r.Open, r.Free);
        var lots = new List<LotReservation>();
        foreach (var lot in r.Lots.OrderByDescending(l => l.Lot, StringComparer.Ordinal))
        {
            var take = Math.Min(lot.Free, left);
            if (take > 0m)
            {
                lots.Add(new LotReservation(lot.Lot, take));
                left -= take;
            }
        }

        return new ReserveMaterialResult(lots);
    }

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var slot = PendingReservation.Slot;
        builder
            .Record<ToyPriority>(PriorityCategory)
            .Handle<SetToyPriority>((c, reads) => Decision.Save(PriorityOf(reads.Context.Company, c.OrderNo), new ToyPriority(c.Hold)))
            .Rule(slot, Def(Priority), new Toy(spy, Priority, (r, p, reads) =>
                reads.Get<ToyPriority>(PriorityOf(r.Company, r.OrderNo)) is { Hold: true } ? Of() : p))
            .Rule(slot, Def(LotsDesc), new Toy(spy, LotsDesc, (r, _, _) => LotsDescending(r)))
            .Rule(slot, Def(OverOpen), new Toy(spy, OverOpen, (r, _, _) => Of(new LotReservation(null, r.Open + 1m))))
            .Rule(slot, Def(UnknownLot), new Toy(spy, UnknownLot, (_, _, _) => Of(new LotReservation("K-9", 1m))))
            .Rule(slot, Def(OverLot), new Toy(spy, OverLot, (_, _, _) => Of(new LotReservation("K-4", 3m))))
            .Rule(slot, Def(DupLot), new Toy(spy, DupLot, (_, _, _) => Of(new LotReservation("K-2", 1m), new LotReservation("K-2", 1m))))
            .Rule(slot, Def(SevenDecimals), new Toy(spy, SevenDecimals, (_, _, _) => Of(new LotReservation(null, 1.0000001m))))
            .Rule(slot, Def(Throws), new Toy(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)))
            .Rule(slot, Def(Null), new Toy(spy, Null, (_, _, _) => null!))
            .Rule(slot, Def(NullLots), new Toy(spy, NullLots, (_, _, _) => new ReserveMaterialResult(null!)))
            .Rule(slot, Def(NullEntry), new Toy(spy, NullEntry, (_, _, _) => new ReserveMaterialResult([null!])));
    }

    private sealed class Toy(ReservationSpy spy, string name, Func<ReserveMaterialRequest, ReserveMaterialResult, IReadContext, ReserveMaterialResult> answer)
        : IChainedProvider<ReserveMaterialRequest, ReserveMaterialResult>
    {
        public ReserveMaterialResult Provide(ReserveMaterialRequest request, ReserveMaterialResult previous, IReadContext reads)
        {
            ReserveMaterialResult? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new ReservationAsk(name, request, previous, result));
            }
        }
    }
}
