using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// The footprint of one plan (docs/specs/slice-4/period-close.md decision 17, #318): the distinct names it reads, appends
/// to, saves, folds, draws from, plus the company's period calendar when a step posts. These are exactly the names
/// <c>LockSet.For</c> turns into advisory locks on PostgreSQL; the footprint counts names, not lock hashes, so both
/// kernels count the same. One counter per plan, shared by every read context the runner creates for it: a read that
/// would make the count <see cref="Limit"/> + 1 is not served (<see cref="PlanFootprintExceededException"/>).
/// </summary>
internal sealed class PlanFootprint
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly CompanyId _company;

    /// <summary>Creates the counter of one plan.</summary>
    /// <param name="limit">The most distinct names the plan may touch.</param>
    /// <param name="company">The plan's company (number series names are per company).</param>
    public PlanFootprint(int limit, CompanyId company)
    {
        Limit = limit;
        _company = company;
    }

    /// <summary>The most distinct names the plan may touch.</summary>
    public int Limit { get; }

    /// <summary>The distinct names counted so far.</summary>
    public int Count => _names.Count;

    /// <summary>The name of a stream, record, synchronous row or the period calendar.</summary>
    /// <param name="stream">The stream.</param>
    public static string StreamName(StreamId stream) => "s:" + stream;

    /// <summary>The name of a company's number series.</summary>
    /// <param name="company">The company.</param>
    /// <param name="series">The series code.</param>
    public static string SeriesName(CompanyId company, string series) => string.Create(CultureInfo.InvariantCulture, $"n:{company}/{series}");

    /// <summary>The name a recorded read stands for: its series for a number draw, else its stream.</summary>
    /// <param name="read">The read.</param>
    /// <param name="company">The plan's company.</param>
    public static string ReadName(RecordedRead read, CompanyId company) =>
        read is NumberRead number ? SeriesName(company, number.Series) : StreamName(read.Stream);

    /// <summary>
    /// Every name a decided plan touches, as <c>LockSet.For</c> locks them: the steps' reads, the events' streams, the
    /// records saved, the synchronous projection rows folded and the period calendar when a step posts.
    /// </summary>
    /// <param name="outcome">The decided plan.</param>
    /// <param name="company">The plan's company.</param>
    public static HashSet<string> Names(PlanOutcome outcome, CompanyId company)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var names = new HashSet<string>(StringComparer.Ordinal);
        names.UnionWith(outcome.Steps.SelectMany(s => s.Reads).Select(r => ReadName(r, company)));
        names.UnionWith(outcome.Events.Select(e => StreamName(e.Stream)));
        names.UnionWith(outcome.Records.Select(r => StreamName(r.Record)));
        names.UnionWith(outcome.Projections.Select(p => StreamName(p.Row)));
        if (outcome.Steps.Any(s => s.JournalEntries.Count > 0))
        {
            names.Add(StreamName(Periods.Calendar(company)));
        }

        return names;
    }

    /// <summary>Counts a stream about to be read; throws the footprint abort instead of serving the read that goes over.</summary>
    /// <param name="stream">The stream.</param>
    /// <exception cref="PlanFootprintExceededException">The read would take the plan over its limit.</exception>
    public void Read(StreamId stream) => Touch(StreamName(stream));

    /// <summary>Counts a number series about to be drawn from.</summary>
    /// <param name="series">The series code.</param>
    /// <exception cref="PlanFootprintExceededException">The draw would take the plan over its limit.</exception>
    public void Series(string series) => Touch(SeriesName(_company, series));

    /// <summary>Counts what a decided step writes; false when that takes the plan over its limit.</summary>
    /// <param name="streams">The streams appended to, records saved, rows folded (and the calendar when it posts).</param>
    public bool TryWrite(IEnumerable<StreamId> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        foreach (var stream in streams)
        {
            _names.Add(StreamName(stream));
        }

        return _names.Count <= Limit;
    }

    private void Touch(string name)
    {
        if (_names.Contains(name))
        {
            return;
        }

        if (_names.Count >= Limit)
        {
            throw new PlanFootprintExceededException(Limit);
        }

        _names.Add(name);
    }
}
