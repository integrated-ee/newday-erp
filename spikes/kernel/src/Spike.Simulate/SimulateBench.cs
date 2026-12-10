using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;
using PolicyActor = PluginSpike.Policy.Actor;

namespace Spike.Simulate;

public sealed record SimulateOptions(int Count = 2_000, int Warmup = 200, bool Background = false, int Seed = 42);

/// <summary>Latency of one step, in ms.</summary>
public sealed record StepSummary(string Step, Summary Ms);

public sealed record SimulateResult(
    SimulateOptions Options,
    int PluginInputBytes,
    IReadOnlyList<StepSummary> Simulate,
    Summary Commit,
    long Simulated,
    long Refused,
    long Reruns,
    long RequireApproval,
    long Allowed,
    long BackgroundCommitted,
    IReadOnlyList<Check> Checks)
{
    public bool AllPassed => Checks.All(c => c.Passed);
}

/// <summary>
/// Q8. Simulates one 3-line sales invoice at a time through the hooks, the policy and the own-tables
/// posting path, then rolls back; then commits the same command through the same stages, so every
/// simulate is checked against what the commit actually did. With <see cref="SimulateOptions.Background"/>
/// the steady mix (50 commands/s) posts into the same database meanwhile.
/// </summary>
public static class SimulateBench
{
    private static readonly string[] Steps =
        ["total", "phase 1 read", "trusted hook", "plugin (fresh instance)", "policy (CEL)", "hooks + policy + handler", "phase 2 locks and reads", "writes", "deferred checks + rollback"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static async Task<SimulateResult> RunAsync(string connectionString, SimulateOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        Pacer.UseHighResolutionTimer();
        var seed = SeedData.Create(options.Seed);
        await using var path = new OwnTablesPath();
        await path.InitializeAsync(connectionString, seed, new RunContext(NoFaults.Instance, new PathMetrics()), ct).ConfigureAwait(false);

        // An agent that may auto-run with notice: both policies are evaluated in full, and invoices
        // over €5,000 come back as require-approval.
        using var stages = new SalesInvoiceStages(new PolicyActor(PluginSpike.Policy.ActorKind.Agent, "agent-sales-1", PluginSpike.Policy.Autonomy.AutoRunWithNotice));

        using var stopBackground = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var backgroundCommitted = 0L;
        var background = options.Background
            ? Enumerable.Range(0, 10).Select(w => Task.Run(() => Background(w), CancellationToken.None)).ToList()
            : [];

        var ctx = new WriterContext(new Random(Seeds.For(options.Seed, 8)), 0, seed);
        var steps = Steps.ToDictionary(s => s, _ => new SampleSet(), StringComparer.Ordinal);
        var commit = new SampleSet();
        long simulated = 0, refused = 0, reruns = 0, mismatches = 0;
        var simulatedIds = new List<Guid>();
        var trace = new CommandTrace();
        var commitTrace = new CommandTrace();
        try
        {
            for (var i = 0; i < options.Warmup + options.Count; i++)
            {
                var measured = i >= options.Warmup;
                stages.Record = measured;
                ctx.Sequence = i;
                var command = (PostSalesInvoice)Workloads.SalesInvoice(ctx);

                var sw = Stopwatch.StartNew();
                var outcome = await path.SimulateAsync(command, stages, trace, ct).ConfigureAwait(false);
                var simulateMs = sw.Elapsed.TotalMilliseconds;
                if (measured)
                {
                    simulated++;
                    simulatedIds.Add(command.CommandId);
                    reruns += trace.Attempt;
                    if (outcome.Status != OutcomeStatus.Committed) refused++;
                    steps["total"].Add(simulateMs);
                    steps["phase 1 read"].Add(trace.Phase1ReadMs);
                    steps["trusted hook"].Add(stages.LastTrustedHookMs);
                    steps["plugin (fresh instance)"].Add(stages.LastPluginMs);
                    steps["policy (CEL)"].Add(stages.LastPolicyMs);
                    steps["hooks + policy + handler"].Add(trace.DecideMs);
                    steps["phase 2 locks and reads"].Add(trace.Phase2ReadMs);
                    steps["writes"].Add(trace.WriteMs);
                    steps["deferred checks + rollback"].Add(trace.FinishMs);
                }

                // Commit the same command through the same stages: the simulate must have predicted it,
                // line by line and event by event. Under background load another invoice may take the
                // simulated number first, so the commit's number may only be higher.
                stages.Record = false;
                sw.Restart();
                var committed = await path.ExecuteAsync(command, stages, commitTrace, ct).ConfigureAwait(false);
                if (measured) commit.Add(sw.Elapsed.TotalMilliseconds);
                var numberOk = options.Background ? commitTrace.Number >= trace.Number : commitTrace.Number == trace.Number;
                // A refusal is predicted when the commit is refused with the same code; a success when the
                // commit posts the same lines and events, with a number drawn.
                var predicted = outcome.Status == committed.Status && outcome.ErrorCode == committed.ErrorCode
                    && (outcome.Status != OutcomeStatus.Committed
                        || (trace.Number is not null && numberOk && trace.Digest is not null && trace.Digest == commitTrace.Digest));
                if (!predicted) mismatches++;
            }
        }
        finally
        {
            await stopBackground.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(background).ConfigureAwait(false);
        }

        // Simulates that are never committed: with nothing to hide them, any row they left would show.
        var before = await SeriesNextAsync(connectionString, ct).ConfigureAwait(false);
        var onlySimulated = new List<Guid>();
        var drew = 0;
        stages.Record = false;
        for (var i = 0; i < SimulateOnly; i++)
        {
            ctx.Sequence = options.Warmup + options.Count + i;
            var command = (PostSalesInvoice)Workloads.SalesInvoice(ctx);
            var outcome = await path.SimulateAsync(command, stages, trace, ct).ConfigureAwait(false);
            if (outcome.Status == OutcomeStatus.Committed && trace.Number == before) drew++;
            onlySimulated.Add(command.CommandId);
        }
        var after = await SeriesNextAsync(connectionString, ct).ConfigureAwait(false);

        var checks = new List<Check>
        {
            new("Every simulate predicted its commit: same outcome, same journal lines and events (hashed), same number (without background load; never lower with it)", mismatches == 0,
                string.Create(CultureInfo.InvariantCulture, $"{mismatches} of {options.Warmup + options.Count} differed")),
            new("The plugin read the customer exactly once, through the command's snapshot", stages.UnexpectedPluginReads == 0,
                string.Create(CultureInfo.InvariantCulture, $"{stages.UnexpectedPluginReads} plugin calls read something else")),
        };
        checks.AddRange(await LeftNoTraceAsync(connectionString, simulatedIds, ct).ConfigureAwait(false));
        checks.Add(await NeverCommittedLeftNothingAsync(connectionString, onlySimulated, ct).ConfigureAwait(false));
        checks.Add(new("Simulates that drew the next number gave it back", drew == SimulateOnly && after == before,
            string.Create(CultureInfo.InvariantCulture, $"{drew} of {SimulateOnly} simulates drew SI number {before}; next number before {before}, after {after}")));

        return new SimulateResult(options, stages.PluginInputBytes,
            steps.Select(s => new StepSummary(s.Key, s.Value.Summarize())).ToList(), commit.Summarize(),
            simulated, refused, reruns, stages.RequireApproval, stages.Allowed, Interlocked.Read(ref backgroundCommitted), checks);
        async Task Background(int writer)
        {
            var wctx = new WriterContext(new Random(Seeds.For(options.Seed, 9, writer)), writer, seed);
            var clock = Stopwatch.StartNew();
            var start = TimeSpan.FromSeconds(writer / 50.0);
            for (long seq = 0; !stopBackground.IsCancellationRequested; seq++)
            {
                try { await Pacer.WaitUntilAsync(clock, start + TimeSpan.FromSeconds(seq / 5.0), stopBackground.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                wctx.Sequence = seq;
                var o = await path.ExecuteAsync(Workloads.Mixed(wctx), CancellationToken.None).ConfigureAwait(false);
                if (o.Committed) Interlocked.Increment(ref backgroundCommitted);
            }
        }
    }

    private const int SimulateOnly = 100;

    private static async Task<long> SeriesNextAsync(string connectionString, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand($"SELECT next_no FROM number_series WHERE code = '{SeedData.SalesSeries}'", conn);
        return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    private static async Task<Check> NeverCommittedLeftNothingAsync(string connectionString, List<Guid> ids, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM command_log WHERE command_id = ANY($1))
                 + (SELECT count(*) FROM journal_entry WHERE command_id = ANY($1))
                 + (SELECT count(*) FROM event WHERE command_id = ANY($1))
                 + (SELECT count(*) FROM outbox WHERE command_id = ANY($1))
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = ids.ToArray() });
        var rows = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        return new("Simulates never committed left no row (command log, journal, events, outbox)", rows == 0,
            string.Create(CultureInfo.InvariantCulture, $"{ids.Count} simulated-only commands, {rows} rows found"));
    }
    /// <summary>
    /// Simulated commands left nothing behind: their own rows are gone (the commits that followed them
    /// used the same command ids, so those rows belong to the commits, exactly one per command), and
    /// every series is still gapless although each simulate drew a number.
    /// </summary>
    private static async Task<IReadOnlyList<Check>> LeftNoTraceAsync(string connectionString, List<Guid> ids, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand("""
            SELECT
              (SELECT count(*) FROM journal_entry WHERE command_id = ANY($1)),
              (SELECT count(*) FROM (SELECT command_id FROM journal_entry WHERE command_id = ANY($1) GROUP BY command_id HAVING count(*) > 1) d),
              (SELECT count(*) FROM (SELECT command_id FROM event WHERE command_id = ANY($1) GROUP BY command_id HAVING count(*) > 1) d),
              (SELECT count(*) FROM outbox WHERE command_id = ANY($1)),
              (SELECT string_agg(code || ' next ' || next_no || ', max ' || coalesce((SELECT max(series_no) FROM journal_entry e WHERE e.series = s.code), 0)
                                 || ', count ' || (SELECT count(*) FROM journal_entry e WHERE e.series = s.code), '; ') FROM number_series s),
              (SELECT bool_and(next_no - 1 = coalesce((SELECT max(series_no) FROM journal_entry e WHERE e.series = s.code), 0)
                           AND next_no - 1 = (SELECT count(*) FROM journal_entry e WHERE e.series = s.code)) FROM number_series s)
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = ids.ToArray() });
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await r.ReadAsync(ct).ConfigureAwait(false);
        var (entries, doubleEntries, doubleEvents, outbox, series, gapless) = (r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetString(4), r.GetBoolean(5));
        return
        [
            new("Simulates left no rows: each simulated-then-committed command has exactly one entry, one event and one outbox row",
                entries == ids.Count && doubleEntries == 0 && doubleEvents == 0 && outbox == ids.Count,
                string.Create(CultureInfo.InvariantCulture, $"{ids.Count} commands: {entries} entries, {doubleEntries} with more than one, {doubleEvents} with more than one event, {outbox} outbox rows")),
            new("Series gapless although every simulate drew a number", gapless, series),
        ];
    }

    public static string ToText(SimulateResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var o = result.Options;
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Q8 simulate: {o.Count} sales invoices (3 lines) after {o.Warmup} warm-up, background load {(o.Background ? "steady 50/s" : "none")}, plugin input {result.PluginInputBytes} bytes");
        sb.AppendLine("| Step | p50 ms | p95 ms | p99 ms | max ms |");
        sb.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var s in result.Simulate)
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {s.Step} | {s.Ms.P50:0.000} | {s.Ms.P95:0.000} | {s.Ms.P99:0.000} | {s.Ms.Max:0.000} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"| commit of the same command, same stages | {result.Commit.P50:0.000} | {result.Commit.P95:0.000} | {result.Commit.P99:0.000} | {result.Commit.Max:0.000} |");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Simulated {result.Simulated}, refused {result.Refused}, reruns {result.Reruns}; policy: require-approval {result.RequireApproval}, allow {result.Allowed} (measured simulates; a rerun counts again); background commands committed {result.BackgroundCommitted}");
        foreach (var c in result.Checks) sb.AppendLine(CultureInfo.InvariantCulture, $"[{(c.Passed ? "PASS" : "FAIL")}] {c.Name}: {c.Detail}");
        return sb.ToString();
    }

    public static string ToJson(SimulateResult result) => JsonSerializer.Serialize(result, JsonOptions);
}
