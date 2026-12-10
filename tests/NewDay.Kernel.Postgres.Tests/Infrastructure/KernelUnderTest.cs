using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A committed journal entry, as either kernel reports it.</summary>
/// <param name="CommandId">The command that posted it.</param>
/// <param name="Entry">The entry.</param>
public sealed record LedgerRow(Guid CommandId, JournalEntry Entry);

/// <summary>
/// One view over both kernels, so the shared scenarios and properties are written once and run
/// against the in-memory kernel and the PostgreSQL kernel. Givens go through commands only: the
/// PostgreSQL kernel has no seeding API.
/// </summary>
public interface IKernelUnderTest : IAsyncDisposable
{
    /// <summary>The kernel's client API.</summary>
    IKernel Kernel { get; }

    /// <summary>The installed modules.</summary>
    ModuleCatalog Catalog { get; }

    /// <summary>The kernel's committed history (audit records, entry queries, events by command and stream).</summary>
    /// <exception cref="InvalidOperationException">The kernel does not implement <see cref="IKernelHistory"/> yet.</exception>
    IKernelHistory History { get; }

    /// <summary>Every committed journal entry with the sequence the kernel gave it, in commit order.</summary>
    Task<IReadOnlyList<PostedEntry>> PostedEntriesAsync();

    /// <summary>A stream's committed state and version.</summary>
    /// <param name="stream">The stream.</param>
    Task<StreamSnapshot> LoadAsync(StreamId stream);

    /// <summary>A stream's committed state, or null.</summary>
    /// <typeparam name="TState">The state type of the stream's category.</typeparam>
    /// <param name="stream">The stream.</param>
    Task<TState?> StateAsync<TState>(StreamId stream)
        where TState : class;

    /// <summary>Every committed event, in commit (position) order.</summary>
    Task<IReadOnlyList<RecordedEvent>> LogAsync();

    /// <summary>Every committed journal entry, in commit order.</summary>
    Task<IReadOnlyList<LedgerRow>> JournalAsync();

    /// <summary>The last committed sequence of a company's series; 0 when none.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The series code.</param>
    Task<long> LastSequenceAsync(CompanyId company, string code);

    /// <summary>Every stream's state and version as the kernel keeps it.</summary>
    Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> StreamsAsync();

    /// <summary>Every stream's state and version folded from the event log from scratch.</summary>
    Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> ReplayAsync();
}

/// <summary>Starts a fresh, empty kernel (a new tenant) with the given modules.</summary>
public interface IKernelFactory
{
    /// <summary>Starts the kernel.</summary>
    /// <param name="modules">The modules, in hook order.</param>
    Task<IKernelUnderTest> StartAsync(params IModule[] modules);
}

/// <summary>Fresh <see cref="InMemoryKernel"/>s.</summary>
/// <param name="time">The kernel's clock for commit times; null for the system clock.</param>
public sealed class InMemoryKernelFactory(TimeProvider? time = null) : IKernelFactory
{
    /// <inheritdoc />
    public Task<IKernelUnderTest> StartAsync(params IModule[] modules) =>
        Task.FromResult<IKernelUnderTest>(new InMemoryUnderTest(time is null ? new InMemoryKernel(modules) : new InMemoryKernel(ModuleCatalog.Build(modules), time)));
}

/// <summary>Fresh <see cref="PostgresKernel"/>s, each on its own new database of the shared server.</summary>
/// <param name="server">The PostgreSQL server.</param>
/// <param name="options">Kernel options; null for defaults.</param>
public sealed class PostgresKernelFactory(PostgresServer server, PostgresKernelOptions? options = null) : IKernelFactory
{
    /// <inheritdoc />
    public async Task<IKernelUnderTest> StartAsync(params IModule[] modules)
    {
        var connectionString = await server.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(connectionString, modules, options, TestContext.Current.CancellationToken);
        return new PostgresUnderTest(kernel, connectionString);
    }
}

/// <summary>The in-memory kernel behind <see cref="IKernelUnderTest"/>.</summary>
/// <param name="kernel">The kernel.</param>
public sealed class InMemoryUnderTest(InMemoryKernel kernel) : IKernelUnderTest
{
    /// <summary>The wrapped kernel.</summary>
    public InMemoryKernel Inner => kernel;

    /// <inheritdoc />
    public IKernel Kernel => kernel;

    /// <inheritdoc />
    public ModuleCatalog Catalog => kernel.Catalog;

    /// <inheritdoc />
    public IKernelHistory History => kernel;

    /// <inheritdoc />
    public Task<IReadOnlyList<PostedEntry>> PostedEntriesAsync() => Task.FromResult(kernel.Journal);

    /// <inheritdoc />
    public Task<StreamSnapshot> LoadAsync(StreamId stream) => Task.FromResult(kernel.Load(stream));

    /// <inheritdoc />
    public Task<TState?> StateAsync<TState>(StreamId stream)
        where TState : class => Task.FromResult(kernel.State<TState>(stream));

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> LogAsync() => Task.FromResult(kernel.Log);

    /// <inheritdoc />
    public Task<IReadOnlyList<LedgerRow>> JournalAsync() =>
        Task.FromResult<IReadOnlyList<LedgerRow>>(kernel.Journal.Select(p => new LedgerRow(p.CommandId, p.Entry)).ToArray());

    /// <inheritdoc />
    public Task<long> LastSequenceAsync(CompanyId company, string code) => Task.FromResult(kernel.LastSequence(company, code));

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> StreamsAsync() => Task.FromResult(kernel.Streams());

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> ReplayAsync() => Task.FromResult(kernel.Replay().Streams());

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The PostgreSQL kernel behind <see cref="IKernelUnderTest"/>.</summary>
/// <param name="kernel">The kernel; disposed with this wrapper.</param>
/// <param name="connectionString">The tenant database.</param>
public sealed class PostgresUnderTest(PostgresKernel kernel, string connectionString) : IKernelUnderTest
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The wrapped kernel.</summary>
    public PostgresKernel Inner => kernel;

    /// <summary>The tenant database.</summary>
    public string ConnectionString => connectionString;

    /// <inheritdoc />
    public IKernel Kernel => kernel;

    /// <inheritdoc />
    public ModuleCatalog Catalog => kernel.Catalog;

    /// <inheritdoc />
    /// <remarks>Cast through object so this compiles before <see cref="PostgresKernel"/> implements the interface; until then it throws.</remarks>
    public IKernelHistory History => (object)kernel as IKernelHistory
        ?? throw new InvalidOperationException("PostgresKernel does not implement IKernelHistory yet.");

    /// <inheritdoc />
    public async Task<IReadOnlyList<PostedEntry>> PostedEntriesAsync() =>
        (await kernel.ReadJournalAsync(Ct)).Select(p => new PostedEntry(p.EntryId, p.CommandId, p.Entry)).ToArray();

    /// <inheritdoc />
    public Task<StreamSnapshot> LoadAsync(StreamId stream) => kernel.LoadAsync(stream, Ct);

    /// <inheritdoc />
    public Task<TState?> StateAsync<TState>(StreamId stream)
        where TState : class => kernel.StateAsync<TState>(stream, Ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<RecordedEvent>> LogAsync() => kernel.ReadLogAsync(Ct);

    /// <inheritdoc />
    public async Task<IReadOnlyList<LedgerRow>> JournalAsync() =>
        (await kernel.ReadJournalAsync(Ct)).Select(p => new LedgerRow(p.CommandId, p.Entry)).ToArray();

    /// <inheritdoc />
    public Task<long> LastSequenceAsync(CompanyId company, string code) => kernel.LastSequenceAsync(company, code, Ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> StreamsAsync() => kernel.StreamsAsync(Ct);

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<StreamId, StreamSnapshot>> ReplayAsync() => kernel.ReplayAsync(Ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await kernel.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
