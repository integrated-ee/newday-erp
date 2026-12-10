using System.Collections.Concurrent;
using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>One call of a toy numbering provider: the provider, the request and its answer (null when it threw).</summary>
public sealed record NumberingAsk(string Provider, NumberSeriesRequest Request, NumberSeriesResult? Result);

/// <summary>Counts every call of the providers of <see cref="NumberingToys"/>.</summary>
public sealed class NumberingSpy
{
    private readonly ConcurrentQueue<NumberingAsk> _asks = new();

    public IReadOnlyList<NumberingAsk> Asks => [.. _asks];

    public int AllCalls => _asks.Count;

    public void Hit(NumberingAsk ask) => _asks.Enqueue(ask);

    public void Reset() => _asks.Clear();
}

/// <summary><c>toy.set-series</c>: saves <c>toy-series/{company}:{location}</c>.</summary>
[ContractName("toy.set-series")]
public sealed record SetToySeries(Guid CommandId, string LocationCode, string Series) : Command(CommandId);

/// <summary>The state of <c>toy-series/{company}:{location}</c> (G-TOY-NUM).</summary>
public sealed record ToySeries(string Series);

/// <summary>
/// G-TOY-NUM of docs/specs/reservation-due-date-numbering-rules.md: the test module <c>toy.numbering</c> with the rule
/// providers the scenarios name on <c>numbering.series</c>. Each records its calls in a <see cref="NumberingSpy"/>.
/// </summary>
public sealed class NumberingToys(NumberingSpy spy) : IModule
{
    public const string ModuleName = "toy.numbering";

    public const string SeriesCategory = "toy-series";

    /// <summary>The text <c>toy.throws</c> throws; it must never reach a refusal.</summary>
    public const string ThrowSecret = "secret numbering provider detail 7c19";

    public const string Yearly = "toy.yearly";
    public const string ByLocation = "toy.by-location";
    public const string OtherKind = "toy.other-kind";
    public const string BadSuffix = "toy.bad-suffix";
    public const string Legacy = "toy.legacy";
    public const string Null = "toy.null";
    public const string Empty = "toy.empty";
    public const string Pass = "toy.pass";
    public const string Throws = "toy.throws";

    public static readonly string[] Providers = [Yearly, ByLocation, OtherKind, BadSuffix, Legacy, Null, Empty, Pass, Throws];

    public static StreamId SeriesOf(CompanyId company, string location) =>
        StreamId.For(SeriesCategory, company.Value.ToString("D") + ":" + location);

    /// <summary>toy.yearly's answer: <c>{DefaultSeries}.{yyyy}</c> of the document date, else of the posting date; neither → previous.</summary>
    public static string YearlyOf(NumberSeriesRequest r, string previous) =>
        (r.DocumentDate ?? r.PostingDate) is { } date ? r.DefaultSeries + "." + date.Year.ToString("D4", CultureInfo.InvariantCulture) : previous;

    public string Name => ModuleName;

    private static RuleProviderDefinition Def(string name)
    {
        var title = "Toy " + name["toy.".Length..].Replace('-', ' ');
        return new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));
    }

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var slot = PendingNumbering.Slot;
        builder
            .Record<ToySeries>(SeriesCategory)
            .Handle<SetToySeries>((c, reads) => Decision.Save(SeriesOf(reads.Context.Company, c.LocationCode), new ToySeries(c.Series)))
            .Rule(slot, Def(Yearly), new Toy(spy, Yearly, (r, p, _) => new NumberSeriesResult(YearlyOf(r, p.Series))))
            .Rule(slot, Def(ByLocation), new Toy(spy, ByLocation, (r, p, reads) =>
                r.LocationCode is { } location && reads.Get<ToySeries>(SeriesOf(r.Company, location)) is { } s ? new NumberSeriesResult(s.Series) : p))
            .Rule(slot, Def(OtherKind), new Toy(spy, OtherKind, (_, _, _) => new NumberSeriesResult("PM")))
            .Rule(slot, Def(BadSuffix), new Toy(spy, BadSuffix, (r, _, _) => new NumberSeriesResult(r.DefaultSeries + ".a b")))
            .Rule(slot, Def(Legacy), new Toy(spy, Legacy, (r, p, _) => r.DocumentKind == "sales.invoice" ? new NumberSeriesResult("SI.OLD") : p))
            .Rule(slot, Def(Null), new Toy(spy, Null, (_, _, _) => null!))
            .Rule(slot, Def(Empty), new Toy(spy, Empty, (_, _, _) => new NumberSeriesResult("")))
            .Rule(slot, Def(Pass), new Toy(spy, Pass, (_, p, _) => p))
            .Rule(slot, Def(Throws), new Toy(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)));
    }

    private sealed class Toy(NumberingSpy spy, string name, Func<NumberSeriesRequest, NumberSeriesResult, IReadContext, NumberSeriesResult> answer)
        : IChainedProvider<NumberSeriesRequest, NumberSeriesResult>
    {
        public NumberSeriesResult Provide(NumberSeriesRequest request, NumberSeriesResult previous, IReadContext reads)
        {
            NumberSeriesResult? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new NumberingAsk(name, request, result));
            }
        }
    }
}
