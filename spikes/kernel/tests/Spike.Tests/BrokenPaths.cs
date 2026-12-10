using System.Collections.Concurrent;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths;

namespace Spike.Tests;

/// <summary>
/// Test-only paths that break <see cref="BaselinePath"/> in one specific way, to prove the checks
/// catch it. Each wraps a real baseline path and sabotages it from outside.
/// </summary>
internal abstract class SabotagedPath : IPostingPath
{
    private readonly ConcurrentDictionary<string, int> _counts = new();
    protected BaselinePath Inner { get; } = new();
    private string _connectionString = "";

    public string Name => GetType().Name;

    protected SeedData Seed { get; private set; } = null!;

    public Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct)
    {
        _connectionString = connectionString;
        Seed = seed;
        return Inner.InitializeAsync(connectionString, seed, context, ct);
    }

    public abstract Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct);
    public Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct) => Inner.VerifyAsync(ledger, ct);
    public ValueTask DisposeAsync() => Inner.DisposeAsync();

    /// <summary>True for the first <paramref name="times"/> calls with this key.</summary>
    protected bool FirstTimes(string key, int times) => _counts.AddOrUpdate(key, 1, (_, n) => n + 1) <= times;

    /// <summary>
    /// The inner path's outcome, with whether this was the command's first attempt. Sabotage acts on
    /// first attempts only, so a real injected fault followed by a resubmit cannot confound a test.
    /// </summary>
    protected async Task<(CommandOutcome Outcome, bool FirstAttempt)> RunInner(Command command, CancellationToken ct)
    {
        var first = FirstTimes(command.CommandId.ToString(), 1);
        return (await Inner.ExecuteAsync(command, ct), first);
    }

    protected async Task Sql(string sql, params object[] args)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Posts a second copy of the command's entry under the next number of its series: balanced and gapless.</summary>
    protected Task PostCopyOfEntry(Command command) => Sql("""
        WITH n AS (UPDATE number_series SET next_no = next_no + 1
                   WHERE code = (SELECT series FROM journal_entry WHERE command_id = $1 LIMIT 1) RETURNING next_no - 1 AS no),
             e AS (INSERT INTO journal_entry (command_id, series, series_no, posting_date)
                   SELECT command_id, series, (SELECT no FROM n), posting_date FROM journal_entry WHERE command_id = $1 RETURNING id)
        INSERT INTO journal_line
        SELECT (SELECT id FROM e), line_no, account, amount, dim1, dim2 FROM journal_line
        WHERE entry_id = (SELECT id FROM journal_entry WHERE command_id = $1 ORDER BY id LIMIT 1)
        """, command.CommandId);
}

/// <summary>Posts one sales invoice twice under one command id, numbers N and N+1.</summary>
internal sealed class DoublePostingPath : SabotagedPath
{
    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        var outcome = await Inner.ExecuteAsync(command, ct);
        if (command is PostSalesInvoice && outcome.Status == OutcomeStatus.Committed && FirstTimes("double", 1))
            await PostCopyOfEntry(command);
        return outcome;
    }
}

/// <summary>Reports a payment committed but its journal entry is gone.</summary>
internal sealed class LosingPostingsPath : SabotagedPath
{
    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        var outcome = await Inner.ExecuteAsync(command, ct);
        if (command is PostPayment && outcome.Status == OutcomeStatus.Committed && FirstTimes("lose", 1))
        {
            await Sql("DELETE FROM journal_line WHERE entry_id IN (SELECT id FROM journal_entry WHERE command_id = $1)", command.CommandId);
            await Sql("DELETE FROM journal_entry WHERE command_id = $1", command.CommandId);
        }
        return outcome;
    }
}

/// <summary>An "injected" failure that actually committed: the resubmit finds the command already there.</summary>
internal sealed class CommitsDespiteFaultPath : SabotagedPath
{
    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        var (outcome, first) = await RunInner(command, ct);
        return first && command is PostSalesInvoice && outcome.Status == OutcomeStatus.Committed && FirstTimes("fault", 3)
            ? CommandOutcome.Failed(CommandOutcome.InjectedPrefix + FaultKind.ConnectionDrop)
            : outcome;
    }
}

/// <summary>An injected failure leaves its entry behind and the resubmit posts again instead of finding it.</summary>
internal sealed class LeavesTraceAfterFaultPath : SabotagedPath
{
    private readonly ConcurrentDictionary<Guid, byte> _faulted = new();

    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        if (_faulted.ContainsKey(command.CommandId))
        {
            await PostCopyOfEntry(command);
            return CommandOutcome.Ok(0);
        }
        var (outcome, first) = await RunInner(command, ct);
        if (first && command is PostSalesInvoice && outcome.Status == OutcomeStatus.Committed && FirstTimes("trace", 3))
        {
            _faulted[command.CommandId] = 0;
            return CommandOutcome.Failed(CommandOutcome.InjectedPrefix + FaultKind.BackendKill);
        }
        return outcome;
    }
}

/// <summary>After a lost reply, the resubmit runs the command again under a fresh id instead of finding the commit.</summary>
internal sealed class NotIdempotentAfterLostReplyPath : SabotagedPath
{
    private readonly ConcurrentDictionary<Guid, byte> _unknown = new();

    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        if (_unknown.ContainsKey(command.CommandId))
        {
            // A fresh id derived from the original, so the run (and its fault decisions) stays reproducible.
            var bytes = command.CommandId.ToByteArray();
            bytes[15] ^= 0xFF;
            return await Inner.ExecuteAsync(command with { CommandId = new Guid(bytes) }, ct);
        }
        var outcome = await Inner.ExecuteAsync(command, ct);
        if (outcome.Status == OutcomeStatus.Unknown) _unknown[command.CommandId] = 0;
        return outcome;
    }
}

/// <summary>Fails every command without touching the database.</summary>
internal sealed class FailsEverythingPath : SabotagedPath
{
    public override Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct) =>
        Task.FromResult(CommandOutcome.Failed("path.broken"));
}

/// <summary>Refuses every 10th shipment for insufficient stock without looking at the stock.</summary>
internal sealed class FalseRefusalPath : SabotagedPath
{
    private int _n;

    public override Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct) =>
        command is PostShipment && Interlocked.Increment(ref _n) % 10 == 0
            ? Task.FromResult(CommandOutcome.Failed("stock.insufficient"))
            : Inner.ExecuteAsync(command, ct);
}

/// <summary>
/// Not broken: a genuine ambiguous commit. One payment commits and one does not, and the client
/// never learns which (every attempt answers "unknown"). The checks must resolve both from the store.
/// </summary>
internal sealed class AmbiguousCommitPath : SabotagedPath
{
    private readonly ConcurrentDictionary<Guid, bool> _ambiguous = new();
    private int _payments;

    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        if (_ambiguous.TryGetValue(command.CommandId, out var executed))
        {
            if (executed) await Inner.ExecuteAsync(command, ct);   // a Duplicate the client never hears about
            return CommandOutcome.Unknown(CommandOutcome.CommitOutcomeUnknown);
        }
        if (command is PostPayment && Interlocked.Increment(ref _payments) is var n && n <= 2)
        {
            var execute = n == 1;   // the first commits, the second never reaches the server
            _ambiguous[command.CommandId] = execute;
            if (execute) await Inner.ExecuteAsync(command, ct);
            return CommandOutcome.Unknown(CommandOutcome.CommitOutcomeUnknown);
        }
        return await Inner.ExecuteAsync(command, ct);
    }
}

/// <summary>Cost adjustments of one item revalue its stock but leave the item at its old unit cost.</summary>
internal sealed class RevertsUnitCostPath : SabotagedPath
{
    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        var outcome = await Inner.ExecuteAsync(command, ct);
        var item = Seed.HotItems[0];
        if (command is RunCostAdjustment c && c.ItemId == item.Id && outcome.Status == OutcomeStatus.Committed)
            await Sql("UPDATE item SET unit_cost = $2 WHERE id = $1", item.Id, item.UnitCost);
        return outcome;
    }
}

/// <summary>Applies one rename twice (version bumped twice).</summary>
internal sealed class DoubleRenamePath : SabotagedPath
{
    public override async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        var outcome = await Inner.ExecuteAsync(command, ct);
        if (command is UpdatePartyName u && outcome.Status == OutcomeStatus.Committed && FirstTimes("rename", 1))
            await Sql("UPDATE party SET version = version + 1 WHERE id = $1", u.PartyId);
        return outcome;
    }
}
