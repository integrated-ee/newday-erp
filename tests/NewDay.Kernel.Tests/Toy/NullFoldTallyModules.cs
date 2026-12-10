namespace NewDay.Kernel.Tests.Toy;

// The toy of docs/specs/kernel-ids-audit.md section 3a (#627): `toy.tally`, keyed by ToyTallied.Tag, with the fold
// `e.Clear ? null : e.Count is { } c ? new Tally((row?.Total ?? 0) + c) : row`. An event without a count keys the row
// but folds an absent row to null ("nothing"); Clear folds an existing row to null. Shared as source with the
// PostgreSQL tests (NewDay.Kernel.Postgres.Tests links Toy/*.cs), so both kernels run the same module.

/// <summary>Tallies a tag: adds <see cref="Count"/> to its row, or clears the row; <see cref="Read"/> makes the handler read the row first.</summary>
[ContractName("toy-null-fold.tally")]
public sealed record TallyTag(Guid CommandId, string Tag, int? Count, bool Clear = false, bool Read = false) : Command(CommandId);

/// <summary>A tally of a tag: keys <c>toy.tally/{Tag}</c> whatever its count.</summary>
[ContractName("toy-null-fold.tallied")]
public sealed record ToyTallied(string Tag, int? Count, bool Clear) : Event;

/// <summary>A row of <c>toy.tally</c>.</summary>
public sealed record Tally(int Total);

/// <summary>The state of the stream a <see cref="ToyTallied"/> is appended to (one stream per command).</summary>
public sealed record TallyEntry(string Tag);

/// <summary>How <c>toy.tally</c> is registered; the scenarios hold for each.</summary>
public enum TallyForm
{
    /// <summary><c>SyncProjection&lt;ToyTallied, Tally&gt;</c>, keyed by the event alone.</summary>
    SingleKey,

    /// <summary><c>SyncProjectionByKeys&lt;ToyTallied, Tally&gt;</c>, one key per event.</summary>
    ByKeys,

    /// <summary><c>SyncProjectionByKeys&lt;Tally&gt;</c> over the event type with <c>keepVersions: true</c> (ADR 0036).</summary>
    KeepVersions,
}

/// <summary>The tally command, its event and the event's own stream; no projection of <c>toy.tally</c>.</summary>
public sealed class NullFoldTallyEventsModule : IModule
{
    public const string EntryCategory = "toy.tally-entry";

    public string Name => "toy-null-fold";

    public void Register(IModuleBuilder builder) => builder
        .Event<ToyTallied>()
        .Projection<TallyEntry>(EntryCategory, (s, e) => e is ToyTallied t ? new TallyEntry(t.Tag) : s)
        .Handle<TallyTag>((c, reads) =>
        {
            if (c.Read)
            {
                _ = reads.Get<Tally>(NullFoldTallyModule.Row(c.Tag));
            }

            return Decision.Emit(StreamId.For(EntryCategory, c.CommandId), new ToyTallied(c.Tag, c.Count, c.Clear));
        });
}

/// <summary>The synchronous projection <c>toy.tally</c> in one of its <see cref="TallyForm"/>s, and a list index over it.</summary>
/// <param name="form">The registration form.</param>
public sealed class NullFoldTallyModule(TallyForm form) : IModule
{
    public const string Category = "toy.tally";

    public const string ByTotal = "toy-null-fold.by-total";

    public string Name => "toy-null-fold-tally";

    public TallyForm Form => form;

    public static StreamId Row(string tag) => StreamId.For(Category, tag);

    /// <summary>The spec's fold.</summary>
    public static Tally? Fold(Tally? row, ToyTallied e) => e.Clear ? null : e.Count is { } c ? new Tally((row?.Total ?? 0) + c) : row;

    /// <summary>The events module and this projection in <paramref name="form"/>.</summary>
    public static IModule[] With(TallyForm form) => [new NullFoldTallyEventsModule(), new NullFoldTallyModule(form)];

    public void Register(IModuleBuilder builder)
    {
        _ = form switch
        {
            TallyForm.SingleKey => builder.SyncProjection<ToyTallied, Tally>(Category, e => e.Tag, Fold),
            TallyForm.ByKeys => builder.SyncProjectionByKeys<ToyTallied, Tally>(Category, (_, e) => [e.Tag], (_, row, e) => Fold(row, e)),
            TallyForm.KeepVersions => builder.SyncProjectionByKeys<Tally>(
                Category,
                [typeof(ToyTallied)],
                (_, e) => [((ToyTallied)e).Tag],
                (_, row, e) => Fold(row, (ToyTallied)e),
                keepVersions: true),
            _ => throw new InvalidOperationException("Unknown tally form " + form + "."),
        };
        builder.ListIndex<Tally>(ByTotal, Category, (_, row) => [new ListIndexEntry("all", row.Total.ToString("D8", System.Globalization.CultureInfo.InvariantCulture))]);
    }
}

/// <summary>
/// The oracle of the rule (spec 3a): folds a log of tallies tag by tag. A row that does not exist (no earlier fold gave it a
/// state or a version) and folds to null stays absent; every other fold is a version, a null state included.
/// </summary>
public static class TallyModel
{
    /// <summary>Each row's history: the state of version 1, 2, … (index 0 is version 1).</summary>
    /// <param name="events">The tallies in log order.</param>
    public static IReadOnlyDictionary<string, IReadOnlyList<Tally?>> Histories(IEnumerable<ToyTallied> events)
    {
        var rows = new Dictionary<string, List<Tally?>>(StringComparer.Ordinal);
        foreach (var e in events)
        {
            var exists = rows.TryGetValue(e.Tag, out var history);
            var next = NullFoldTallyModule.Fold(exists ? history![^1] : null, e);
            if (!exists && next is null)
            {
                continue;
            }

            if (!exists)
            {
                history = [];
                rows[e.Tag] = history;
            }

            history!.Add(next);
        }

        return rows.ToDictionary(r => r.Key, r => (IReadOnlyList<Tally?>)r.Value, StringComparer.Ordinal);
    }

    /// <summary>Each row's final snapshot.</summary>
    /// <param name="events">The tallies in log order.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> Rows(IEnumerable<ToyTallied> events) =>
        Histories(events).ToDictionary(h => NullFoldTallyModule.Row(h.Key), h => new StreamSnapshot(h.Value[^1], h.Value.Count));

    /// <summary>The tallies of a log, in order.</summary>
    /// <param name="log">The event log.</param>
    public static IEnumerable<ToyTallied> Tallies(IEnumerable<RecordedEvent> log) => log.Select(e => e.Event).OfType<ToyTallied>();

    /// <summary>The <c>toy.tally</c> rows of a stream map.</summary>
    /// <param name="streams">Every stream.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> Only(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        streams.Where(s => s.Key.Category == NullFoldTallyModule.Category).ToDictionary(s => s.Key, s => s.Value);

    /// <summary>Canonical text of rows, ordered by stream, for readable comparisons.</summary>
    /// <param name="rows">The rows.</param>
    public static string Text(IReadOnlyDictionary<StreamId, StreamSnapshot> rows) => KernelJson.Canonical(rows
        .OrderBy(r => r.Key.ToString(), StringComparer.Ordinal)
        .Select(r => new { Stream = r.Key.ToString(), r.Value.Version, r.Value.State })
        .ToArray());
}
