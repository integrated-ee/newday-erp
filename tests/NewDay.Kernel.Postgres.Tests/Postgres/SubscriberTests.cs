using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A failure a test handler throws on purpose.</summary>
public sealed class HandlerFailureException : Exception
{
    public HandlerFailureException()
    {
    }

    public HandlerFailureException(string message)
        : base(message)
    {
    }

    public HandlerFailureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// #24 subscribers with a high-water mark: every committed event exactly once, each stream in version
/// order and each series in number order, a stored position per subscriber name, and async reactors.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SubscriberTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    private static Func<RecordedEvent, CancellationToken, Task> Into(List<RecordedEvent> sink) => (e, _) =>
    {
        lock (sink)
        {
            sink.Add(e);
        }

        return Task.CompletedTask;
    };

    [Fact]
    public async Task A_subscriber_delivers_committed_events_in_order_and_a_new_instance_with_the_same_name_continues()
    {
        // [SCENARIO] #24: the position is stored per subscriber name, so after a restart a consumer
        // continues where it stopped (no redelivery) while a consumer with another name starts from the
        // beginning; maxEvents bounds one poll.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m), new Deposit(Id(), "A", 2m), new Deposit(Id(), "A", 3m));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var seen = new List<RecordedEvent>();

        var subscriber = new EventSubscriber(dataSource, kernel.Catalog, "billing");
        Assert.Equal("billing", subscriber.Name);
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: another transaction on the server may hold the mark.
        Assert.Equal(3, await subscriber.PollAsync(Into(seen), 3, Ct));
        Assert.Equal(1, await subscriber.PollAsync(Into(seen), 3, Ct));
        Assert.Equal(0, await subscriber.PollAsync(Into(seen), 3, Ct));

        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));

        await kernel.GivenAsync(new Deposit(Id(), "A", 4m));
        var restarted = new EventSubscriber(dataSource, kernel.Catalog, "billing");
        var afterRestart = new List<RecordedEvent>();
        await restarted.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: the new deposit may be held back briefly.
        Assert.Equal(1, await restarted.PollAsync(Into(afterRestart), 500, Ct));
        Assert.Equal([new Deposited("A", 4m)], afterRestart.Select(e => e.Event));

        var fresh = new List<RecordedEvent>();
        Assert.Equal(5, await new EventSubscriber(dataSource, kernel.Catalog, "audit").PollAsync(Into(fresh), 500, Ct));
    }

    [Fact]
    public async Task When_the_handler_throws_the_exception_propagates_and_the_failed_event_comes_again_but_earlier_ones_do_not()
    {
        // [SCENARIO] #24 at-least-once: a handler failure must not lose the event (it is delivered again
        // on the next poll) and must not redeliver the events the handler already completed.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m), new Deposit(Id(), "A", 2m), new Deposit(Id(), "A", 3m));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var subscriber = new EventSubscriber(dataSource, kernel.Catalog, "flaky");
        var delivered = new List<long>();
        var failOnce = true;

        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: a held-back poll would return 0 and not throw.
        await Assert.ThrowsAsync<HandlerFailureException>(() => subscriber.PollAsync(
            (e, _) =>
            {
                delivered.Add(e.Version);
                if (e.Version == 3 && failOnce)
                {
                    failOnce = false;
                    throw new HandlerFailureException("Handler failed on version 3.");
                }

                return Task.CompletedTask;
            },
            500,
            Ct));
        Assert.Equal([1L, 2L, 3L], delivered);

        delivered.Clear();
        Assert.Equal(2, await subscriber.PollAsync((e, _) => { delivered.Add(e.Version); return Task.CompletedTask; }, 500, Ct));
        Assert.Equal([3L, 4L], delivered);
    }

    [Fact]
    public async Task The_high_water_mark_holds_back_events_committed_after_a_transaction_still_in_flight()
    {
        // [SCENARIO] #24: plan 1 is inside its commit transaction (held in BeforeCommit) while plan 2, on
        // another stream, commits. Delivering plan 2 now would let a subscriber move its position past
        // plan 1, which would then be skipped forever; so neither is delivered until plan 1 commits,
        // and then plan 1's events come first.
        var connectionString = await server.CreateDatabaseAsync();
        var first = new OpenAccount(Id(), "A", "Alice");
        var second = new OpenAccount(Id(), "B", "Bob");
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hooks = new KernelTestHooks
        {
            BeforeCommit = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == first.CommandId)
                {
                    reached.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], new PostgresKernelOptions { Hooks = hooks }, Ct);
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var subscriber = new EventSubscriber(dataSource, kernel.Catalog, "watcher");
        var seen = new List<RecordedEvent>();

        var held = kernel.ExecuteAsync(Ctx, CommandPlan.Of(first), Ct);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var committed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(second), Ct);
        Assert.True(committed.Committed);

        Assert.Equal(0, await subscriber.PollAsync(Into(seen), 500, Ct));

        release.TrySetResult();
        Assert.True((await held).Committed);
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: another transaction on the server may still hold the mark.
        Assert.Equal(2, await subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Equal([Account("A"), Account("B")], seen.Select(e => e.Stream));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task A_subscriber_polling_during_concurrent_writes_sees_every_event_once_streams_in_version_order_and_numbers_in_order(int writers)
    {
        // [SCENARIO] #24 property under concurrency: while writers deposit, transfer and invoice on
        // shared accounts, a subscriber polls. It must see every committed event exactly once, each
        // stream's versions as 1..n in order, invoice numbers in increasing order, and nothing that is
        // not in the log.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(ToyInvoiceSeries());
        foreach (var account in Generators.ToyAccounts)
        {
            await kernel.GivenAsync(new OpenAccount(Id(), account, account), new Deposit(Id(), account, 500m));
        }

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var subscriber = new EventSubscriber(dataSource, kernel.Catalog, "concurrent");
        var seen = new List<RecordedEvent>();
        var commandsPerWriter = 160 / writers;

        var writing = Task.WhenAll(Enumerable.Range(0, writers).Select(w => Task.Run(
            async () =>
            {
                for (var i = 0; i < commandsPerWriter; i++)
                {
                    var a = Generators.ToyAccounts[(w + i) % 3];
                    var b = Generators.ToyAccounts[(w + i + 1) % 3];
                    Command command = (i % 3) switch
                    {
                        0 => new Deposit(Id(), a, 1m + i),
                        1 => new Transfer(Id(), a, b, 1m + w),
                        _ => new IssueInvoice(Id(), a, 1m + i),
                    };
                    await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
                }
            },
            Ct)));

        while (!writing.IsCompleted)
        {
            await subscriber.PollAsync(Into(seen), 25, Ct);
        }

        await writing;
        await subscriber.CatchUpAsync(Into(seen), cancellationToken: Ct);

        var log = await kernel.ReadLogAsync(Ct);
        Assert.Equal(seen.Count, seen.Select(e => (e.Stream, e.Version)).Distinct().Count());
        Assert.Equal(
            log.OrderBy(e => e.Position).Select(e => (e.Position, e.Stream.ToString(), e.Version, e.CommandId)).ToArray(),
            seen.OrderBy(e => e.Position).Select(e => (e.Position, e.Stream.ToString(), e.Version, e.CommandId)).ToArray());
        foreach (var stream in seen.GroupBy(e => e.Stream))
        {
            Assert.Equal(Enumerable.Range(1, stream.Count()).Select(v => (long)v), stream.Select(e => e.Version));
        }

        var numbers = seen.Select(e => e.Event).OfType<InvoiceIssued>().Select(i => long.Parse(i.InvoiceNo["SI-".Length..], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(Enumerable.Range(1, numbers.Length).Select(n => (long)n), numbers);
    }

    [Fact]
    public async Task Async_reactor_dispatch_runs_every_reactor_of_the_event_type_in_order_and_redelivery_is_harmless()
    {
        // [SCENARIO] #24 async reactors: each registered IAsyncReactor<AccountOpened> gets the event and
        // its recorded form, in registration order, and only for its event type. The first reactor's
        // follow-up command has an id derived from the event, so a redelivery (another subscriber
        // replaying from the start) is a duplicate and the welcome deposit is not paid twice.
        var connectionString = await server.CreateDatabaseAsync();
        var probe = new ReactorProbe();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ReactorProbeModule(probe)], null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m), new OpenAccount(Id(), "B", "Bob"));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var dispatch = AsyncReactorDispatch.Handler(kernel.Catalog, kernel);

        var reactors = new EventSubscriber(dataSource, kernel.Catalog, "reactors");
        await reactors.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: another transaction on the server may hold the mark.
        await reactors.PollAsync(dispatch, 500, Ct);

        Assert.Equal(
            [("first", "A"), ("second", "A"), ("first", "B"), ("second", "B")],
            probe.Calls.Select(c => (c.Reactor, c.Event.AccountNo)));
        Assert.All(probe.Calls, c => Assert.Equal(c.Event, c.Recorded.Event));
        Assert.All(probe.Calls, c => Assert.Equal(Account(c.Event.AccountNo), c.Recorded.Stream));
        Assert.Equal(1m + ReactorProbeModule.Welcome, (await kernel.StateAsync<ToyAccount>(Account("A"), Ct))!.Balance);

        var replay = new EventSubscriber(dataSource, kernel.Catalog, "replay");
        await replay.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: the welcome deposits committed during the first poll.
        await replay.PollAsync(dispatch, 500, Ct);

        Assert.Equal(8, probe.Calls.Count);
        Assert.Equal(1m + ReactorProbeModule.Welcome, (await kernel.StateAsync<ToyAccount>(Account("A"), Ct))!.Balance);
        Assert.Equal(ReactorProbeModule.Welcome, (await kernel.StateAsync<ToyAccount>(Account("B"), Ct))!.Balance);
    }
}
