using Spike.Model;

namespace Spike.Paths.OwnTables;

/// <summary>
/// What the kernel runs between reading a command's state and its handler (Q8): hooks such as
/// validators, trusted in-process or partner plugins, and the policy check. The rows they read are
/// declared up front, so phase 1 reads them on the handler's snapshot and phase 2 checks them under
/// their locks like any other read. Must be pure over the command and the snapshot.
/// </summary>
internal interface ICommandStages
{
    /// <summary>Rows the hooks read, in addition to the handler's plan.</summary>
    IReadOnlyList<Read> Reads(Command command);

    /// <summary>Runs the hooks and the policy on <paramref name="snapshot"/>; a refusal code, or null to go on to the handler.</summary>
    string? Run(Command command, Snapshot snapshot);
}

/// <summary>Where the time of one command went, in ms, for its last attempt.</summary>
internal sealed class CommandTrace
{
    public int Attempt { get; private set; }

    /// <summary>Phase 1: reading the snapshot (0 when the command ran lock-first).</summary>
    public double Phase1ReadMs { get; set; }

    /// <summary>Hooks, policy and handler on the snapshot.</summary>
    public double DecideMs { get; set; }

    /// <summary>Phase 2, first round trip: locks, claim, reads again, number.</summary>
    public double Phase2ReadMs { get; set; }

    /// <summary>Phase 2, second round trip: projections, journal entry, events, outbox.</summary>
    public double WriteMs { get; set; }

    /// <summary>COMMIT; or for a simulate, the deferred checks and the rollback.</summary>
    public double FinishMs { get; set; }

    public long? Number { get; set; }
    public int JournalLines { get; set; }
    public int Events { get; set; }

    /// <summary>Hash of the journal lines and events the decision posts, number aside.</summary>
    public string? Digest { get; set; }

    public void Reset(int attempt)
    {
        Attempt = attempt;
        Phase1ReadMs = DecideMs = Phase2ReadMs = WriteMs = FinishMs = 0;
        Number = null;
        JournalLines = Events = 0;
        Digest = null;
    }
}
