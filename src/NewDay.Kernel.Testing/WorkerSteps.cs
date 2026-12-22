namespace NewDay.Kernel.Testing;

/// <summary>
/// Writes down what a background worker does, in order: that it reads, each question whether it may go on, each command, and what
/// a test notes for a call to somebody outside. For workers that run under a lease and ask before every step whether they still
/// have it (docs/specs/e-invoice-channel-seams.md, "every worker's lease"). The worker gets this instead of the kernel,
/// <see cref="AskAsync"/> as its question and <see cref="Held"/> as its token.
/// </summary>
/// <param name="kernel">The kernel that does the work.</param>
/// <param name="loseAt">The question that finds the lease gone, counted from 1; 0 when it is never lost.</param>
public sealed class WorkerSteps(InMemoryKernel kernel, int loseAt = 0) : IKernel, IStateStore, ICommittedReads, IDisposable
{
    /// <summary>What is written down for reads, once for several in a row.</summary>
    public const string Read = "read";

    /// <summary>What is written down for a question.</summary>
    public const string Ask = "ask";

    private readonly CancellationTokenSource _lost = new();
    private readonly List<string> _log = [];
    private int _asked;

    /// <summary>What the worker did: <see cref="Read"/>, <see cref="Ask"/>, the contract names of its commands, and the notes.</summary>
    public IReadOnlyList<string> Log => _log;

    /// <summary>The token of the work. A lost lease cancels it, before the question throws.</summary>
    public CancellationToken Held => _lost.Token;

    /// <summary>The question before a step. The one that finds the lease gone ends the work the way a server's lease does; later ones are answered again.</summary>
    /// <param name="cancellationToken">Not used.</param>
    /// <exception cref="OperationCanceledException">The lease is gone.</exception>
    public async Task AskAsync(CancellationToken cancellationToken)
    {
        _log.Add(Ask);
        if (++_asked == loseAt)
        {
            await _lost.CancelAsync().ConfigureAwait(false);
            throw new OperationCanceledException("The lease is gone.", _lost.Token);
        }
    }

    /// <summary>Writes down a call to somebody outside.</summary>
    /// <param name="step">What is written down.</param>
    public void Note(string step) => _log.Add(step);

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        kernel.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _log.AddRange(plan.Commands.Select(c => ContractNameAttribute.Of(c.GetType()) ?? c.GetType().Name));
        return kernel.ExecuteAsync(context, plan, cancellationToken);
    }

    /// <inheritdoc />
    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
        Reading().GetStateAsync(tenant, stream, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        Reading().ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
        Reading().ListIndexAsync(tenant, read, cancellationToken);

    /// <inheritdoc />
    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        Reading().LastNumberAsync(tenant, company, series, cancellationToken);

    /// <inheritdoc />
    public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
        Reading().ReadCommittedAsync(context, read, cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _lost.Dispose();

    private InMemoryKernel Reading()
    {
        if (_log is not [.., Read])
        {
            _log.Add(Read);
        }

        return kernel;
    }
}
