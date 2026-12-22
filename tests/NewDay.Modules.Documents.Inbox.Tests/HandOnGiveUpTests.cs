using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL15 and WL16 for the inbox: an item
/// whose hand-on kept failing gets its sign (inbox-hand-on.md IN95) also when that could not be recorded at once. The hosted service
/// runs in a generic host on PostgreSQL, with a worker that always fails at the first of two items. Needs Docker. Written with the
/// code.
/// </summary>
public sealed class HandOnGiveUpTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private const string Subscriber = "test.inbox";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("the connection is lost")]
    [InlineData("a failover ends the session")]
    [InlineData("conflicts do not end")]
    [InlineData("the lock table is full")]
    public async Task WL16_a_failure_that_the_database_could_not_take_is_recorded_when_it_can(string trouble)
    {
        // [SCENARIO] WL16: the tenth attempt has failed, and so does recording that. The event comes again instead of being skipped,
        // and the eleventh attempt is the last one: the ten before it still count.
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await KernelAsync(database, new AtTheRefusal(() => trouble switch
        {
            "the connection is lost" => throw new NpgsqlException("injected", new IOException("injected")),
            "a failover ends the session" => throw new PostgresException("injected", "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown),
            "conflicts do not end" => throw new KernelConflictException("injected"),
            _ => [new TypedError(KernelErrorCodes.LocksExhausted, "injected")],
        }));
        await ReceiveAsync(kernel);
        var worker = new FailingWorker();

        await RunAsync(kernel, database, worker, () => worker.WentOn);

        await AssertGivenUpOnceAsync(kernel);
        Assert.Equal(InboxHandOnService.MaxAttempts + 1, worker.Attempts);
    }

    [Fact]
    public async Task WL16_an_error_that_the_database_would_give_each_time_is_logged_and_holds_no_other_item()
    {
        // [SCENARIO] WL16: the database never takes the record of the failure, as with a value that it refuses. The worker logs that
        // and goes on: one that waited here would never come to the items behind this one, of whichever tenant.
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await KernelAsync(
            database, new AtTheRefusal(() => throw new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation), eachTime: true));
        await ReceiveAsync(kernel);
        var worker = new FailingWorker();
        var log = new ListLogger();

        await RunAsync(kernel, database, worker, () => worker.WentOn, log: log);

        Assert.Equal(InboxHandOnService.MaxAttempts, worker.Attempts);
        Assert.Equal([typeof(InboxItemReceived)], (await kernel.ReadStreamAsync(Tenant, StreamOf(P1), Ct)).Select(e => e.Event.GetType()));
        Assert.Single(log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("could not record inbox.hand-on-failed", StringComparison.Ordinal) && e.Exception is PostgresException);
    }

    [Fact]
    public async Task WL15_a_failure_that_could_not_be_recorded_as_the_server_stopped_is_recorded_by_the_next_server()
    {
        // [SCENARIO] WL15: recording the failure of the tenth attempt breaks on a bug just as the server stops. A lost lease cancels
        // the same token.
        var database = await postgres.CreateDatabaseAsync();
        var (reached, go) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        await using var kernel = await KernelAsync(database, new AtTheRefusal(() => BreakOnceLetGo(reached, go)));
        await ReceiveAsync(kernel);
        var first = new FailingWorker();
        await RunAsync(kernel, database, first, () => reached.Task, stopping: async () =>
        {
            await first.Ended.WaitAsync(Limit, Ct);
            go.SetResult();
        });
        Assert.False(first.WentOn.IsCompleted);

        var next = new FailingWorker();
        await RunAsync(kernel, database, next, () => next.WentOn);

        await AssertGivenUpOnceAsync(kernel);
    }

    private static Task<PostgresKernel> KernelAsync(string database, IModule trouble) =>
        PostgresKernel.CreateAsync(database, [new InboxModule(), trouble], new PostgresKernelOptions(), Ct);

    /// <summary>Two items: P1, at which the worker fails, and after it P2, which shows that the service went on.</summary>
    private static async Task ReceiveAsync(PostgresKernel kernel)
    {
        foreach (var file in new[] { P1, P2 })
        {
            var result = await kernel.ExecuteAsync(Person, CommandPlan.Of(Upload(file)), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }
    }

    private static async Task AssertGivenUpOnceAsync(PostgresKernel kernel)
    {
        var events = (await kernel.ReadStreamAsync(Tenant, StreamOf(P1), Ct)).Select(e => e.Event).ToArray();
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxHandOnRefused)], events.Select(e => e.GetType()));
        Assert.Equal(InboxErrors.HandOnFailed, Assert.Single(((InboxHandOnRefused)events[1]).Errors).Code);
    }

    /// <summary>
    /// Runs the hosted service of the worker until <paramref name="until"/>, and stops it; <paramref name="stopping"/> runs once the
    /// stop has begun, and <paramref name="log"/> gets what was logged.
    /// </summary>
    private static async Task RunAsync(PostgresKernel kernel, string database, FailingWorker worker, Func<Task> until, Func<Task>? stopping = null, ListLogger? log = null)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InboxHandOnService.IntervalKey] = "00:00:00.050",
            [InboxHandOnService.RetryDelayKey] = "00:00:00.001",
        });
        builder.Services.AddLogging(logging => logging.AddProvider(new Kept(log ?? new ListLogger())));
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        InboxHandOnService.Add(builder.Services, Subscriber, InboundKinds.Other, new Actor(Subscriber, ActorKind.System), "test.hand-on", (_, _, _, _) => worker.HandleAsync);
        using var host = builder.Build();
        await host.StartAsync(Ct);
        try
        {
            await until().WaitAsync(Limit, Ct);
        }
        finally
        {
            var stopped = host.StopAsync(Ct);
            await (stopping?.Invoke() ?? Task.CompletedTask);
            await stopped;
        }
    }

    private static IEnumerable<TypedError> BreakOnceLetGo(TaskCompletionSource reached, TaskCompletionSource go)
    {
        reached.TrySetResult();
        go.Task.Wait(Limit, Ct);
        throw new InvalidOperationException("injected");
    }

    /// <summary>Fails at P1 each time, and has nothing to do with any other item.</summary>
    private sealed class FailingWorker
    {
        private readonly TaskCompletionSource _wentOn = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _attempts;

        /// <summary>How often it was given P1.</summary>
        public int Attempts => Volatile.Read(ref _attempts);

        /// <summary>Completes when it is given P2: the service is past P1.</summary>
        public Task WentOn => _wentOn.Task;

        /// <summary>Completes when the token of the work is cancelled.</summary>
        public Task Ended => _ended.Task;

        public Task<InboxHandOnOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken)
        {
            if (recorded.Stream == StreamOf(P1))
            {
                if (Interlocked.Increment(ref _attempts) == 1)
                {
                    cancellationToken.Register(() => _ended.TrySetResult());
                }

                throw new InvalidOperationException("injected");
            }

            _wentOn.TrySetResult();
            return Task.FromResult(new InboxHandOnOutcome(InboxHandOnOutcomeKind.Ignored));
        }
    }

    /// <summary>Everything the host logs, in one list.</summary>
    private sealed class Kept(ListLogger log) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => log;

        public void Dispose()
        {
        }
    }

    /// <summary>A module that has its say when the first failure is being recorded, and no objection after that, or the same <paramref name="eachTime"/>.</summary>
    private sealed class AtTheRefusal(Func<IEnumerable<TypedError>> say, bool eachTime = false) : IModule, ICommandValidator<RecordInboxHandOnRefusal>
    {
        private int _asked;

        public string Name => "test-hand-on-trouble";

        public void Register(IModuleBuilder builder) => builder.Validate<RecordInboxHandOnRefusal>(this);

        public IEnumerable<TypedError> Validate(RecordInboxHandOnRefusal command, IReadContext reads) => Interlocked.Increment(ref _asked) == 1 || eachTime ? say() : [];
    }
}
