namespace NewDay.Kernel;

/// <summary>
/// Account names as a posting saw them, folded from the log (ADR 0013 item 4, spec kernel-ids-audit §3): an
/// account's events up to a cut-off, never current state, which would show today's names. Explain and the PostgreSQL
/// kernel's stored results (a retried command, #259) both use it, so they name a line the same way.
/// </summary>
/// <param name="Position">Fold the events at or before this log position; null to use <paramref name="At"/>.</param>
/// <param name="At">Without a position, fold the events committed at or before this time; unused (default) with one.</param>
/// <param name="Versions">
/// For a plan without events on PostgreSQL, each account stream's version before the plan in transaction order
/// (<see cref="PlanLogPositions.StreamsBefore"/>): a listed stream is folded up to that version, whatever the positions.
/// </param>
internal readonly record struct AccountNameCutoff(long? Position, DateTimeOffset At, IReadOnlyDictionary<StreamId, long>? Versions = null)
{
    /// <summary>
    /// The cut-off of step <paramref name="step"/> of a committed plan (spec kernel-ids-audit §3, #270), a place in the
    /// log, never a time, whenever the log can place the plan: the position of the last event appended by this step or
    /// an earlier step of the plan; when none of those appended events, the last event before the plan's first event;
    /// when the plan appended none, what was committed before the plan (on PostgreSQL each stream's version before it in
    /// transaction order, <see cref="PlanLogPositions.StreamsBefore"/>; else <see cref="PlanLogPositions.Before"/>).
    /// Only a plan the log cannot place (a test double's history, or a plan without events that posted nothing either)
    /// falls back to everything committed by its commit time. The command result of a retry (PostgreSQL) and explain
    /// both use it.
    /// </summary>
    /// <param name="plan">Where the plan sits in the log.</param>
    /// <param name="step">The step, from 0.</param>
    public static AccountNameCutoff ForStep(PlanLogPositions plan, int step)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Steps.Take(step + 1).Max(s => s.Last) is { } last)
        {
            return new(last, default);
        }

        if (plan.Steps.Min(s => s.First) is { } first)
        {
            return new(first - 1, default);
        }

        return plan.Before is { } before
            ? new(before, default, plan.StreamsBefore)
            : new(null, plan.CommittedAt, plan.StreamsBefore);
    }

    /// <summary>True when <paramref name="recorded"/> is at or before the cut-off.</summary>
    /// <param name="recorded">An event of the log.</param>
    public bool Includes(RecordedEvent recorded) =>
        Versions is not null && Versions.TryGetValue(recorded.Stream, out var version)
            ? recorded.Version <= version
            : Position is { } last ? recorded.Position <= last : recorded.CommittedAt <= At;
}

/// <summary>Folds account names from account streams' history (see <see cref="AccountNameCutoff"/>), caching per account and cut-off.</summary>
internal sealed class AccountNameFold
{
    private readonly ModuleCatalog _catalog;
    private readonly AccountNameSource _source;
    private readonly IReadOnlyDictionary<string, RecordedEvent[]> _histories;
    private readonly Dictionary<(string Account, AccountNameCutoff Cutoff), string?> _names = [];

    /// <summary>Creates a fold over the given accounts' events.</summary>
    /// <param name="catalog">The projections.</param>
    /// <param name="source">How accounts are named.</param>
    /// <param name="histories">Each account's stream events, in log order, by account number.</param>
    public AccountNameFold(ModuleCatalog catalog, AccountNameSource source, IReadOnlyDictionary<string, RecordedEvent[]> histories)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _histories = histories ?? throw new ArgumentNullException(nameof(histories));
    }

    /// <summary>
    /// The account streams of <paramref name="accounts"/> of a company, by stream; an account number that cannot be an
    /// account is left out.
    /// </summary>
    /// <param name="source">How accounts are named.</param>
    /// <param name="company">The company.</param>
    /// <param name="accounts">The account numbers.</param>
    public static Dictionary<StreamId, string> Streams(AccountNameSource source, CompanyId company, IEnumerable<string> accounts)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(accounts);
        var streams = new Dictionary<StreamId, string>();
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            if (source.Stream(company, account) is { } stream)
            {
                streams[stream] = account;
            }
        }

        return streams;
    }

    /// <summary>Groups events read for <paramref name="streams"/> by account number, keeping log order.</summary>
    /// <param name="streams">The account streams, by stream.</param>
    /// <param name="events">Their events, in log order.</param>
    public static Dictionary<string, RecordedEvent[]> Histories(IReadOnlyDictionary<StreamId, string> streams, IEnumerable<RecordedEvent> events)
    {
        ArgumentNullException.ThrowIfNull(streams);
        ArgumentNullException.ThrowIfNull(events);
        return events
            .Where(e => streams.ContainsKey(e.Stream))
            .GroupBy(e => streams[e.Stream], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    }

    /// <summary>The account's name at the cut-off; null when the account has no state or no name then.</summary>
    /// <param name="account">The account number.</param>
    /// <param name="cutoff">The cut-off.</param>
    public string? At(string account, AccountNameCutoff cutoff)
    {
        if (!_histories.TryGetValue(account, out var history))
        {
            return null;
        }

        if (_names.TryGetValue((account, cutoff), out var cached))
        {
            return cached;
        }

        object? state = null;
        foreach (var recorded in history)
        {
            if (!cutoff.Includes(recorded))
            {
                break;
            }

            state = _catalog.Apply(recorded.Stream, state, recorded.Event);
        }

        return _names[(account, cutoff)] = _source.Name(state);
    }

    /// <summary>The names of <paramref name="accounts"/> at the cut-off, as <see cref="StepResult.AccountNames"/>: an account without a name is left out.</summary>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="cutoff">The cut-off.</param>
    public IReadOnlyDictionary<string, string> Name(IEnumerable<string> accounts, AccountNameCutoff cutoff)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            if (At(account, cutoff) is { } name)
            {
                names[account] = name;
            }
        }

        return names;
    }
}
