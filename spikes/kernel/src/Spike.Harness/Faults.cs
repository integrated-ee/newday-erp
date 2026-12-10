using System.Collections.Concurrent;
using Npgsql;

namespace Spike.Harness;

public enum FaultPoint
{
    /// <summary>Inside the commit transaction, after the invoice number has been drawn. Before COMMIT.</summary>
    AfterNumberDrawn,
    /// <summary>Just before COMMIT is sent. A fault here lets the commit happen and loses the reply.</summary>
    AtCommit,
}

public enum FaultKind
{
    /// <summary>The network connection is cut abruptly mid-transaction (TCP reset through the proxy).</summary>
    ConnectionDrop,
    /// <summary>A statement in the transaction violates a constraint.</summary>
    ConstraintViolation,
    /// <summary>The database backend serving the transaction is killed.</summary>
    BackendKill,
    /// <summary>COMMIT succeeds on the server but the connection is cut before the reply arrives.</summary>
    CommitReplyLost,
}

public interface IFaultInjector
{
    /// <summary>Returns the fault to inject for this command at this point, or null.</summary>
    FaultKind? Decide(FaultPoint point, Guid commandId);
}

public sealed class NoFaults : IFaultInjector
{
    public static readonly NoFaults Instance = new();
    public FaultKind? Decide(FaultPoint point, Guid commandId) => null;
}

/// <summary>
/// Injects faults with fixed probabilities. Each decision depends only on the seed, the command
/// id, the point and the harness attempt number (set by <see cref="StartAttempt"/>), so the same
/// seed hits the same commands in every run regardless of thread timing or of a path's own
/// internal retries, which get the same decision as the try before them.
/// </summary>
public sealed class RandomFaultInjector : IFaultInjector
{
    private readonly double _preCommitRate;
    private readonly double _replyLostRate;
    private readonly int _seed;
    private readonly FaultKind[] _preCommitKinds;
    private readonly ConcurrentDictionary<Guid, int> _attempt = new();
    private readonly ConcurrentDictionary<FaultKind, int> _injected = new();

    /// <param name="preCommitRate">Probability of a fault at <see cref="FaultPoint.AfterNumberDrawn"/>.</param>
    /// <param name="replyLostRate">Probability of <see cref="FaultKind.CommitReplyLost"/> at <see cref="FaultPoint.AtCommit"/>.</param>
    /// <param name="network">Whether a <see cref="NetworkFaultProxy"/> is in place; without one only non-network faults are injected.</param>
    public RandomFaultInjector(double preCommitRate, double replyLostRate = 0, int seed = 7, bool network = true)
    {
        _preCommitRate = preCommitRate;
        _replyLostRate = network ? replyLostRate : 0;
        _seed = seed;
        _preCommitKinds = network
            ? [FaultKind.ConnectionDrop, FaultKind.ConstraintViolation, FaultKind.BackendKill]
            : [FaultKind.ConstraintViolation, FaultKind.BackendKill];
    }

    public int Injected => _injected.Values.Sum();
    public IReadOnlyDictionary<FaultKind, int> InjectedByKind =>
        _injected.OrderBy(k => k.Key).ToDictionary(k => k.Key, k => k.Value);

    /// <summary>The harness is about to send attempt <paramref name="attempt"/> (0-based) of this command.</summary>
    public void StartAttempt(Guid commandId, int attempt) => _attempt[commandId] = attempt;

    public FaultKind? Decide(FaultPoint point, Guid commandId)
    {
        var bits = Seeds.Mix(_seed, Seeds.Of(commandId), (int)point, _attempt.GetValueOrDefault(commandId));
        var roll = (bits & 0xFFFFFF) / (double)0x1000000;   // uniform in [0, 1)
        FaultKind? kind = point switch
        {
            FaultPoint.AfterNumberDrawn when roll < _preCommitRate => _preCommitKinds[(int)((uint)(bits >> 32) % (uint)_preCommitKinds.Length)],
            FaultPoint.AtCommit when roll < _replyLostRate => FaultKind.CommitReplyLost,
            _ => null,
        };
        if (kind is { } k) _injected.AddOrUpdate(k, 1, (_, v) => v + 1);
        return kind;
    }
}

public sealed class InjectedFaultException(FaultKind kind, Exception? inner = null)
    : Exception($"Injected fault: {kind}", inner)
{
    public FaultKind Kind { get; } = kind;
}

/// <summary>Carries out an injected fault on a live transaction.</summary>
public static class FaultActions
{
    public const string ProbeTableDdl = "CREATE TABLE IF NOT EXISTS spike_fault_probe (id int PRIMARY KEY)";

    /// <summary>Carries out a pre-commit fault. Always throws <see cref="InjectedFaultException"/>.</summary>
    public static async Task ApplyAsync(FaultKind kind, NpgsqlConnection conn, NpgsqlTransaction tx, RunContext context, string connectionString, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            switch (kind)
            {
                case FaultKind.ConnectionDrop:
                    if (context.Network?.Sever(conn.ProcessID) != true)
                        throw new InvalidOperationException("ConnectionDrop needs the network fault proxy");
                    await Probe(conn, tx, ct).ConfigureAwait(false);
                    break;
                case FaultKind.ConstraintViolation:
                    await using (var cmd = new NpgsqlCommand("INSERT INTO spike_fault_probe (id) VALUES (1), (1)", conn, tx))
                        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    break;
                case FaultKind.BackendKill:
                    var pid = conn.ProcessID;
                    await using (var killer = new NpgsqlConnection(connectionString))
                    {
                        await killer.OpenAsync(ct).ConfigureAwait(false);
                        await using var cmd = new NpgsqlCommand("SELECT pg_terminate_backend(@pid)", killer);
                        cmd.Parameters.AddWithValue("pid", pid);
                        await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    }
                    await Probe(conn, tx, ct).ConfigureAwait(false);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a pre-commit fault");
            }
        }
        catch (NpgsqlException ex)
        {
            throw new InjectedFaultException(kind, ex);
        }
        throw new InjectedFaultException(kind);
    }

    /// <summary>
    /// Arms <see cref="FaultKind.CommitReplyLost"/>: the next request on this connection (the
    /// COMMIT) reaches the server, and the connection is cut as soon as the server replies.
    /// </summary>
    public static void ArmCommitReplyLost(NpgsqlConnection conn, RunContext context)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Network?.LoseNextReply(conn.ProcessID) != true)
            throw new InvalidOperationException("CommitReplyLost needs the network fault proxy");
    }

    private static async Task Probe(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var probe = new NpgsqlCommand("SELECT 1", conn, tx);
        await probe.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }
}
