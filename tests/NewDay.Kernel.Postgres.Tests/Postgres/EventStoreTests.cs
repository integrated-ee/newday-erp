using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A clock that always says the same instant.</summary>
/// <param name="now">The instant.</param>
public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>#24 the event store: the log, projections and stored idempotency survive the kernel instance.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class EventStoreTests(PostgresServer server)
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);

    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task The_log_holds_every_committed_event_in_position_order_with_stream_version_command_contract_and_commit_time()
    {
        // [SCENARIO] #24: subscribers, async reactors and audits read the log, so each event carries its
        // stream, its version within the stream (1, 2, ...), the command that produced it, its contract
        // name and the commit time from the kernel's clock (never the handler's).
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], new PostgresKernelOptions { Time = new FixedTime(Noon) }, Ct);
        var openA = new OpenAccount(Id(), "A", "Alice");
        var depositA = new Deposit(Id(), "A", 10m);
        var openB = new OpenAccount(Id(), "B", "Bob");
        var depositB = new Deposit(Id(), "B", 5m);
        await kernel.GivenAsync(openA, depositA);
        await kernel.ExecuteAsync(Ctx, new CommandPlan(Id(), [openB, depositB]), Ct);

        var log = await kernel.ReadLogAsync(Ct);

        Assert.Equal(
            [
                (Account("A"), 1L, openA.CommandId, "toy.account-opened", (Event)new AccountOpened("A", "Alice")),
                (Account("A"), 2L, depositA.CommandId, "toy.deposited", new Deposited("A", 10m)),
                (Account("B"), 1L, openB.CommandId, "toy.account-opened", new AccountOpened("B", "Bob")),
                (Account("B"), 2L, depositB.CommandId, "toy.deposited", new Deposited("B", 5m)),
            ],
            log.Select(e => (e.Stream, e.Version, e.CommandId, e.ContractName, e.Event)));
        Assert.All(log, e => Assert.Equal(Noon, e.CommittedAt));
        Assert.Equal(log.Select(e => e.Position).Order(), log.Select(e => e.Position));
        Assert.Equal(log.Count, log.Select(e => e.Position).Distinct().Count());
    }

    [Fact]
    public async Task Projections_are_kept_in_the_stream_table_and_replay_reads_without_writing()
    {
        // [SCENARIO] K10 on PostgreSQL: the projection row has the state and version, and folding the log
        // from scratch gives the same, without touching the database.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 2.50m));

        var snapshot = await kernel.LoadAsync(Account("A"), Ct);
        var before = Canon.Streams(await kernel.StreamsAsync(Ct));
        var replayed = Canon.Streams(await kernel.ReplayAsync(Ct));

        Assert.Equal(3, snapshot.Version);
        Assert.Equal(new ToyAccount("A", "Alice", 12.50m), snapshot.State);
        Assert.Equal(before, replayed);
        Assert.Equal(before, Canon.Streams(await kernel.StreamsAsync(Ct)));
        Assert.Equal(StreamSnapshot.Empty, await kernel.LoadAsync(Account("NONE"), Ct));
    }

    [Fact]
    public async Task A_committed_plan_retried_on_a_new_kernel_instance_is_still_a_duplicate()
    {
        // [SCENARIO] K2 on PostgreSQL: idempotency is stored, not cached; after a restart (or on another
        // app server) the retry returns the stored result with the same invoice number and writes nothing.
        var connectionString = await server.CreateDatabaseAsync();
        var plan = new CommandPlan(Id(), [new Deposit(Id(), "A", 5m), new IssueInvoice(Id(), "A", 7m)]);
        ExecutionResult first;
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct))
        {
            await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"));
            first = await kernel.ExecuteAsync(Ctx, plan, Ct);
            Assert.True(first.Committed);
        }

        await using var restarted = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        var logBefore = (await restarted.ReadLogAsync(Ct)).Count;

        var again = await restarted.ExecuteAsync(Ctx, plan, Ct);

        Assert.True(again.Duplicate);
        Assert.True(again.Committed);
        Assert.Equal(Canon.Steps(first), Canon.Steps(again));
        Assert.Equal(logBefore, (await restarted.ReadLogAsync(Ct)).Count);
        Assert.Single(await restarted.ReadJournalAsync(Ct), j => j.Entry.DocumentNo is not null);
        Assert.Equal(1, await restarted.LastSequenceAsync(Ctx.Company, InvoiceSeries, Ct));
    }

    [Fact]
    public async Task The_journal_records_the_company_and_command_of_each_entry()
    {
        // [SCENARIO] #26 universal journal: books are per company, so each posted entry records which
        // company's books it is in and which command posted it.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new LedgerModule()], null, Ct);
        var other = OtherCompany();
        var mine = new PostDocument(Id(), "D1", new DateOnly(2026, 11, 5), 10m);
        var theirs = new PostDocument(Id(), "D2", new DateOnly(2026, 11, 5), 20m);
        await kernel.GivenAsync(mine);
        await kernel.ExecuteAsync(other, CommandPlan.Of(theirs), Ct);

        var journal = await kernel.ReadJournalAsync(Ct);

        Assert.Equal([(mine.CommandId, Ctx.Company), (theirs.CommandId, other.Company)], journal.Select(j => (j.CommandId, j.Company)));
        Assert.Equal(journal.Select(j => j.EntryId).Order(), journal.Select(j => j.EntryId));
    }
}
