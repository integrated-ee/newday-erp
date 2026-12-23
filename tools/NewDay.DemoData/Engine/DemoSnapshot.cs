using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData;

/// <summary>
/// What the company's commands wrote, read from a target in process (docs/specs/demo-data.md 1.2, 2.6, 7): its audit
/// records in commit order, the events and journal entries of those commands, the record versions they saved, and the
/// services the checks read through (kernel, catalog, read scope, clock). The fingerprints and <c>verify</c> work on
/// this alone, so <c>memory</c> and <c>local</c> are judged by the same code.
/// </summary>
internal sealed class DemoSnapshot
{
    private readonly Func<DateOnly, ReadScope> _scope;
    private readonly Func<CancellationToken, Task<string?>> _replay;

    private DemoSnapshot(
        IReadOnlyList<AuditRecord> audit,
        IReadOnlyList<RecordedEvent> log,
        IReadOnlyList<PostedEntry> journal,
        IReadOnlyList<StoredRecordVersion> records,
        int unaudited,
        IKernel kernel,
        ModuleCatalog catalog,
        DemoClock clock,
        Func<DateOnly, ReadScope> scope,
        Func<CancellationToken, Task<string?>> replay)
    {
        Audit = audit;
        Log = log;
        Journal = journal;
        RecordVersions = records;
        Unaudited = unaudited;
        Kernel = kernel;
        Catalog = catalog;
        Clock = clock;
        _scope = scope;
        _replay = replay;
    }

    /// <summary>The company's audit records, in commit order.</summary>
    public IReadOnlyList<AuditRecord> Audit { get; }

    /// <summary>The events of the company's commands, in log order.</summary>
    public IReadOnlyList<RecordedEvent> Log { get; }

    /// <summary>The journal entries of the company's commands.</summary>
    public IReadOnlyList<PostedEntry> Journal { get; }

    /// <summary>The record versions the company's commands saved.</summary>
    public IReadOnlyList<StoredRecordVersion> RecordVersions { get; }

    /// <summary>Journal entries without an audit record (V1).</summary>
    public int Unaudited { get; }

    /// <summary>The kernel (V8 simulates on it).</summary>
    public IKernel Kernel { get; }

    /// <summary>The installed modules.</summary>
    public ModuleCatalog Catalog { get; }

    /// <summary>The kernel's clock.</summary>
    public DemoClock Clock { get; }

    /// <summary>A read scope of the company as of <paramref name="today"/>.</summary>
    public ReadScope Scope(DemoRun run, DateOnly today) => _scope(today) with { Tenant = run.Tenant, Company = run.Company };

    /// <summary>V5: null when replaying the log rebuilds identical state, else what differs.</summary>
    public Task<string?> ReplayProblemAsync(CancellationToken cancellationToken) => _replay(cancellationToken);

    /// <summary>True for a stream (or record) of the company: its key starts with the company id (2.6, the state fingerprint).</summary>
    public static bool OfCompany(StreamId stream, CompanyId company) =>
        stream.Key.StartsWith(company.Value.ToString("D"), StringComparison.OrdinalIgnoreCase);

    /// <summary>The memory target's kernel, read from its lists.</summary>
    public static DemoSnapshot Of(MemoryTarget target, DemoRun run)
    {
        var kernel = target.Kernel;
        var audit = kernel.Audit.Where(a => a.Company == run.Company).ToArray();
        var commands = audit.Select(a => a.CommandId).ToHashSet();
        var all = kernel.Audit.Select(a => a.CommandId).ToHashSet();
        return new DemoSnapshot(
            audit,
            [.. kernel.Log.Where(e => commands.Contains(e.CommandId))],
            [.. kernel.Journal.Where(p => commands.Contains(p.CommandId))],
            [.. kernel.RecordVersions.Where(r => commands.Contains(r.CommandId))],
            kernel.Journal.Count(p => !all.Contains(p.CommandId)),
            kernel,
            kernel.Catalog,
            target.Clock,
            today => new ReadScope(run.Tenant, run.Company, kernel, kernel, kernel.Explainer()) { Today = today, Committed = kernel },
            _ =>
            {
                try
                {
                    ReplayAssert.RebuildsIdenticalState(kernel);
                    return Task.FromResult<string?>(null);
                }
                catch (ScenarioFailedException e)
                {
                    return Task.FromResult<string?>(e.Message);
                }
            });
    }

    /// <summary>The local target's database, read through the kernel's history in pages.</summary>
    /// <param name="target">The local target.</param>
    /// <param name="run">The run.</param>
    /// <param name="onReplayRead">Told the streams of each read of the database V5 makes (<see cref="DemoRunSettings.OnReplayRead"/>); null for none.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public static async Task<DemoSnapshot> OfAsync(LocalTarget target, DemoRun run, Action<IReadOnlyList<string>>? onReplayRead, CancellationToken cancellationToken)
    {
        var services = target.Services;
        var kernel = target.Kernel;
        var history = kernel;
        var readModels = services.GetRequiredService<IReadModelStore>();

        // The audit trail: activity pages, newest first; with the streams each command changed (for its record versions).
        var entries = new List<ActivityEntry>();
        string? after = null;
        do
        {
            var page = await history.FindActivityAsync(run.Tenant, run.Company, ActivityQuery.All, ActivityQuery.MaxLimit, after, cancellationToken).ConfigureAwait(false);
            entries.AddRange(page.Entries);
            after = page.Next;
        }
        while (after is not null);

        entries.Reverse();
        var audit = entries.Select(e => e.Audit).ToArray();
        var commands = audit.Select(a => a.CommandId).Distinct().ToArray();
        var commandSet = commands.ToHashSet();

        var log = new List<RecordedEvent>();
        foreach (var chunk in commands.Chunk(500))
        {
            log.AddRange(await history.FindEventsAsync(run.Tenant, chunk, cancellationToken).ConfigureAwait(false));
        }

        var journal = new List<PostedEntry>();
        long? last = null;
        while (true)
        {
            var page = await history.FindEntriesAsync(run.Tenant, run.Company, new EntryQuery(), 1000, last, cancellationToken).ConfigureAwait(false);
            journal.AddRange(page);
            if (page.Count < 1000)
            {
                break;
            }

            last = page[^1].Sequence;
        }

        var eventStreams = log.Select(e => e.Stream).ToHashSet();
        var records = new List<StoredRecordVersion>();
        foreach (var stream in entries.SelectMany(e => e.Streams).Where(s => !eventStreams.Contains(s)).Distinct().OrderBy(s => s.ToString(), StringComparer.Ordinal))
        {
            records.AddRange((await history.ReadRecordVersionsAsync(run.Tenant, stream, cancellationToken).ConfigureAwait(false)).Where(v => commandSet.Contains(v.CommandId)));
        }

        var explain = new ExplainService(kernel.Catalog, kernel);
        return new DemoSnapshot(
            audit,
            [.. log.OrderBy(e => e.Position)],
            journal,
            records,
            journal.Count(p => !commandSet.Contains(p.CommandId)),
            kernel,
            kernel.Catalog,
            target.Clock,
            today => new ReadScope(run.Tenant, run.Company, kernel, readModels, explain) { Today = today, Committed = kernel, Services = services },
            ct => ReplayAsync(kernel, run, log, onReplayRead, ct));
    }

    /// <summary>
    /// V5 on a database: the company's streams are rebuilt from their events alone, fed to a fresh in-memory kernel one by
    /// one in log position order across streams (as <see cref="ReplayAssert"/> replays the memory target, #581), and
    /// compared with the state the database serves. A company stream of a category no module projects, or whose events the
    /// company's history does not hold in full (versions 1 to n), cannot be rebuilt; any such stream fails V5, naming how
    /// many and the first. <paramref name="onRead"/> is told the streams of each read of the database the comparison makes.
    /// </summary>
    private static async Task<string?> ReplayAsync(PostgresKernel kernel, DemoRun run, IReadOnlyList<RecordedEvent> log, Action<IReadOnlyList<string>>? onRead, CancellationToken cancellationToken)
    {
        var replay = new InMemoryKernel(kernel.Catalog);
        var streams = log.Where(e => OfCompany(e.Stream, run.Company)).GroupBy(e => e.Stream).ToArray();
        var skipped = new List<StreamId>();
        foreach (var stream in streams)
        {
            var events = stream.OrderBy(e => e.Version).ToArray();
            if (!kernel.Catalog.IsEventStream(stream.Key.Category) || events[0].Version != 1 || events[^1].Version != events.Length)
            {
                skipped.Add(stream.Key);
            }
        }

        if (skipped.Count > 0)
        {
            return string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{skipped.Count} of {streams.Length} company streams could not be rebuilt (no projection, or versions not 1 to n in the company's history), first {skipped.Select(s => s.ToString()).Order(StringComparer.Ordinal).First()}.");
        }

        // The whole log in position (commit) order, as the memory target's replay does: a projection fed by several streams
        // (projects.unbilled from the projects.entry streams) folds its events in the order the commits made them (#581).
        // Position order is commit order wherever it matters: commands that write the same stream or projection row hold
        // its advisory lock before inserting, so their positions follow their commits; unrelated commands share no row.
        foreach (var recorded in log.Where(e => OfCompany(e.Stream, run.Company)).OrderBy(e => e.Position))
        {
            replay.Seed(recorded.Stream, recorded.Event);
        }

        // The rebuilt streams in stream order, a page of ComparePage at a time: one read of the database per page, its rows
        // fetched together (ADR 0047), several pages side by side (#786, #916). A page that has a problem or throws keeps its
        // place: the first problem in stream order is the one reported or thrown, as one by one.
        var rebuilt = replay.Streams();
        var compared = rebuilt.Where(s => s.Value.Version > 0 && s.Value.State is not null).OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).ToArray();
        foreach (var wave in compared.Chunk(ComparePage).Chunk(CompareLanes))
        {
            var problems = new string?[wave.Length];
            var failures = new ExceptionDispatchInfo?[wave.Length];
            await Parallel.ForAsync(0, wave.Length, new ParallelOptions { MaxDegreeOfParallelism = CompareLanes, CancellationToken = cancellationToken }, async (i, ct) =>
            {
                try
                {
                    problems[i] = await ComparePageAsync(kernel, run, wave[i], onRead, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    failures[i] = ExceptionDispatchInfo.Capture(e);
                }
            }).ConfigureAwait(false);
            for (var i = 0; i < wave.Length; i++)
            {
                failures[i]?.Throw();
                if (problems[i] is { } problem)
                {
                    return problem;
                }
            }
        }

        return null;
    }

    /// <summary>How many rebuilt streams V5 reads from the database at once: as many as one prefetch hint loads (ADR 0047).</summary>
    private const int ComparePage = IReadContext.MaxPrefetch;

    /// <summary>How many pages V5 reads side by side before it looks for a problem.</summary>
    private const int CompareLanes = 8;

    /// <summary>The actor of V5's reads; a read checks no permission.</summary>
    private static readonly Actor Verifier = new("demo-verify", ActorKind.System);

    /// <summary>
    /// The first problem of a page of rebuilt streams, in stream order; null when none. The page is one read of committed
    /// state: its rows fetched together, then each stream read as <see cref="CompareAsync"/> reads one (the same row, opened
    /// with the tenant's keys) and compared the same way. When that read throws (a stored state that does not deserialize,
    /// say), the page is compared again one stream at a time, so the problem or failure that comes first in stream order is
    /// the one given or thrown, as one by one.
    /// </summary>
    private static async Task<string?> ComparePageAsync(PostgresKernel kernel, DemoRun run, KeyValuePair<StreamId, StreamSnapshot>[] page, Action<IReadOnlyList<string>>? onRead, CancellationToken cancellationToken)
    {
        StateRow?[] stored;
        onRead?.Invoke([.. page.Select(s => s.Key.ToString())]);
        try
        {
            stored = await kernel.ReadCommittedAsync(
                new CommandContext(run.Tenant, run.Company, Verifier),
                reads =>
                {
                    reads.Prefetch([.. page.Select(s => s.Key)]);
                    return page.Select(s => reads.GetWithVersion<object>(s.Key) is ({ } state, var version) ? new StateRow(s.Key, version, state) : null).ToArray();
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (var (stream, snapshot) in page)
            {
                onRead?.Invoke([stream.ToString()]);
                if (await CompareAsync(kernel, run, stream, snapshot, cancellationToken).ConfigureAwait(false) is { } problem)
                {
                    return problem;
                }
            }

            return null;
        }

        for (var i = 0; i < page.Length; i++)
        {
            if (Difference(page[i].Key, page[i].Value, stored[i]) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    /// <summary>What differs between a rebuilt stream and the state the database serves, read alone; null when nothing does.</summary>
    private static async Task<string?> CompareAsync(PostgresKernel kernel, DemoRun run, StreamId stream, StreamSnapshot snapshot, CancellationToken cancellationToken) =>
        Difference(stream, snapshot, await kernel.GetStateAsync(run.Tenant, stream, cancellationToken).ConfigureAwait(false));

    /// <summary>What differs between a rebuilt stream and <paramref name="stored"/>, the state the database serves (null: none); null when nothing does.</summary>
    private static string? Difference(StreamId stream, StreamSnapshot snapshot, StateRow? stored)
    {
        if (stored is null || stored.Version != snapshot.Version)
        {
            return $"Replaying {stream} gives version {snapshot.Version}; the database serves {stored?.Version.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.";
        }

        var live = KernelJson.Canonical(stored.State);
        var again = KernelJson.Canonical(snapshot.State!);
        if (string.Equals(live, again, StringComparison.Ordinal))
        {
            return null;
        }

        var at = FirstDifference(live, again);
        return $"Replaying {stream} gives different state at character {at}.{Environment.NewLine}Live:     {Cut(live, at)}{Environment.NewLine}Replayed: {Cut(again, at)}";
    }

    private static int FirstDifference(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < n && a[i] == b[i])
        {
            i++;
        }

        return i;
    }

    /// <summary>Up to 150 characters from shortly before the first difference, so both sides fit in V5's 500-character finding.</summary>
    private static string Cut(string text, int at)
    {
        var start = Math.Clamp(at - 40, 0, text.Length);
        return text.Substring(start, Math.Min(150, text.Length - start));
    }
}
