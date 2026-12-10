using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>One call of a toy due-date provider: the provider, the request, the answer before it and its answer (null when it threw).</summary>
public sealed record DueDateAsk(string Provider, DueDateRequest Request, DueDateResult Previous, DueDateResult? Result);

/// <summary>Counts every call of the providers of <see cref="DueDateToys"/> and <see cref="LawToys"/>.</summary>
public sealed class DueDateSpy
{
    private readonly ConcurrentQueue<DueDateAsk> _asks = new();

    public IReadOnlyList<DueDateAsk> Asks => [.. _asks];

    public int this[string provider] => _asks.Count(a => a.Provider == provider);

    public int AllCalls => _asks.Count;

    public void Hit(DueDateAsk ask) => _asks.Enqueue(ask);

    public void Reset() => _asks.Clear();
}

/// <summary><c>toy.set-due-day</c>: saves <c>toy-due-day/{company}:{party.kind}:{party.id}</c>.</summary>
[ContractName("toy.set-due-day")]
public sealed record SetToyDueDay(Guid CommandId, string PartyKind, string PartyId, int Day) : Command(CommandId);

/// <summary>The state of <c>toy-due-day/{company}:{party.kind}:{party.id}</c> (G-TOY-DUE).</summary>
public sealed record ToyDueDay(int Day);

/// <summary>
/// G-TOY-DUE of docs/specs/reservation-due-date-numbering-rules.md: the test module <c>toy.due-dates</c> with the rule
/// providers the scenarios name on <c>finance.due-date</c>. Each records its calls in a <see cref="DueDateSpy"/>.
/// </summary>
public sealed class DueDateToys(DueDateSpy spy) : IModule
{
    public const string ModuleName = "toy.due-dates";

    public const string DueDayCategory = "toy-due-day";

    /// <summary>The text <c>toy.throws</c> throws; it must never reach a refusal.</summary>
    public const string ThrowSecret = "secret due-date provider detail 51aa";

    public const string MonthEnd = "toy.month-end";
    public const string FixedDay = "toy.fixed-day";
    public const string Before = "toy.before";
    public const string TooFar = "toy.too-far";
    public const string Pass = "toy.pass";
    public const string Throws = "toy.throws";
    public const string Null = "toy.null";
    public const string DefaultDate = "toy.default-date";

    /// <summary>The providers with their English titles (RDN50 shows "Toy month end").</summary>
    public static readonly (string Name, string Title)[] Providers =
    [
        (MonthEnd, "Toy month end"), (FixedDay, "Toy fixed day"), (Before, "Toy before"), (TooFar, "Toy too far"),
        (Pass, "Toy pass"), (Throws, "Toy throws"), (Null, "Toy null"), (DefaultDate, "Toy default date"),
    ];

    public static StreamId DueDayOf(CompanyId company, PartyRef party) => DueDayOf(company, party.Kind, party.Id);

    public static StreamId DueDayOf(CompanyId company, string kind, string id) =>
        StreamId.For(DueDayCategory, company.Value.ToString("D") + ":" + kind + ":" + id);

    public string Name => ModuleName;

    private static RuleProviderDefinition Def(string name)
    {
        var title = Providers.Single(p => p.Name == name).Title;
        return new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));
    }

    /// <summary>The last day of the month of <paramref name="date"/>.</summary>
    public static DateOnly MonthEndOf(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    /// <summary>The first date on or after <paramref name="from"/> whose day is <paramref name="day"/> (the month's last day when the month is shorter).</summary>
    public static DateOnly FixedDayFrom(DateOnly from, int day)
    {
        for (var month = new DateOnly(from.Year, from.Month, 1); ; month = month.AddMonths(1))
        {
            var candidate = new DateOnly(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
            if (candidate >= from)
            {
                return candidate;
            }
        }
    }

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var slot = PendingDueDate.Slot;
        builder
            .Record<ToyDueDay>(DueDayCategory)
            .Handle<SetToyDueDay>((c, reads) => Decision.Save(DueDayOf(reads.Context.Company, c.PartyKind, c.PartyId), new ToyDueDay(c.Day)))
            .Rule(slot, Def(MonthEnd), new Toy(spy, MonthEnd, (_, p, _) => new DueDateResult(MonthEndOf(p.DueDate))))
            .Rule(slot, Def(FixedDay), new Toy(spy, FixedDay, (r, p, reads) =>
                reads.Get<ToyDueDay>(DueDayOf(r.Company, r.Party)) is { } due ? new DueDateResult(FixedDayFrom(p.DueDate, due.Day)) : p))
            .Rule(slot, Def(Before), new Toy(spy, Before, (r, _, _) => new DueDateResult(r.DocumentDate.AddDays(-1))))
            .Rule(slot, Def(TooFar), new Toy(spy, TooFar, (r, _, _) => new DueDateResult(r.DocumentDate.AddDays(1000))))
            .Rule(slot, Def(Pass), new Toy(spy, Pass, (_, p, _) => p))
            .Rule(slot, Def(Throws), new Toy(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)))
            .Rule(slot, Def(Null), new Toy(spy, Null, (_, _, _) => null!))
            .Rule(slot, Def(DefaultDate), new Toy(spy, DefaultDate, (_, _, _) => new DueDateResult(default)));
    }

    internal sealed class Toy(DueDateSpy spy, string name, Func<DueDateRequest, DueDateResult, IReadContext, DueDateResult> answer)
        : IChainedProvider<DueDateRequest, DueDateResult>
    {
        public DueDateResult Provide(DueDateRequest request, DueDateResult previous, IReadContext reads)
        {
            DueDateResult? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new DueDateAsk(name, request, previous, result));
            }
        }
    }
}

/// <summary>
/// The second test module of G-TOY-DUE, <c>toy.law</c>: the statutory refinement <c>toy.cap-60</c>
/// (<see cref="Refinement.Statutory"/>): for a receivable, min(previous, document date + 60 days); for a payable, previous.
/// </summary>
public sealed class LawToys(DueDateSpy spy) : IModule
{
    public const string ModuleName = "toy.law";

    public const string Cap60 = "toy.cap-60";

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Provide(
            PendingDueDate.Slot,
            new DueDateToys.Toy(spy, Cap60, (r, p, _) =>
                r.Side == DueDateSide.Receivable && p.DueDate > r.DocumentDate.AddDays(60) ? new DueDateResult(r.DocumentDate.AddDays(60)) : p),
            Refinement.Statutory);
    }
}
