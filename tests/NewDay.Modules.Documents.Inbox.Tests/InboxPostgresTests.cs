using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class InboxPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec "Invariants" under real concurrency on the PostgreSQL kernel: one content becomes one item whatever arrives at
/// once, and the PostgreSQL kernel gives the same event as the in-memory one. Needs Docker.
/// </summary>
public sealed class InboxPostgresTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private async Task<PostgresKernel> NewPostgresAsync() =>
        await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), [new InboxModule()], new PostgresKernelOptions(), Ct);

    [Fact]
    public async Task Concurrent_uploads_of_one_file_commit_one_item()
    {
        // [INVARIANT] Once per content and company under concurrency: eight people and the mailbox drop the same bytes at once.
        await using var pg = await NewPostgresAsync();
        var commands = Enumerable.Range(0, 8)
            .Select(i => (Context: i % 2 == 0 ? Person : Mailbox, Command: i % 2 == 0
                ? Upload(P1, fileName: "p" + i.ToString(CultureInfo.InvariantCulture) + ".pdf")
                : FromMail(P1, fileName: "m" + i.ToString(CultureInfo.InvariantCulture) + ".pdf")))
            .ToArray();

        var results = await Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(c.Context, CommandPlan.Of(c.Command), Ct), Ct)));

        Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == InboxErrors.Duplicate && e.Field == "contentSha256"));
        var events = await pg.ReadStreamAsync(Tenant, StreamOf(P1), Ct);
        Assert.IsType<InboxItemReceived>(Assert.Single(events).Event);
    }

    [Fact]
    public async Task Concurrent_retries_of_one_command_commit_once()
    {
        // [INVARIANT] Idempotent retries: the worker's derived command id sent eight times at once.
        await using var pg = await NewPostgresAsync();
        var command = FromMail(P1, commandId: Guid.NewGuid());

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => pg.ExecuteAsync(Mailbox, CommandPlan.Of(command), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Succeeded, Json(r.Errors)));
        Assert.Single(results, r => r.Committed && !r.Duplicate);
        Assert.Single(await pg.ReadStreamAsync(Tenant, StreamOf(P1), Ct));
    }

    [Fact]
    public async Task Different_files_arriving_at_once_each_become_an_item()
    {
        await using var pg = await NewPostgresAsync();
        byte[][] files = [P1, P2, C1, S1, U1, E1];

        var results = await Task.WhenAll(files.Select(f => Task.Run(() => pg.ExecuteAsync(Person, CommandPlan.Of(Upload(f)), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        foreach (var f in files)
        {
            Assert.Single(await pg.ReadStreamAsync(Tenant, StreamOf(f), Ct));
        }
    }

    [Fact]
    public async Task The_postgres_kernel_gives_the_same_event_and_state_as_in_memory()
    {
        // [INVARIANT] Replay equals state across kernels: the same commands give identical events and item state.
        await using var pg = await NewPostgresAsync();
        var memory = NewKernel();
        Command[] commands = [FromMail(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"), new ReopenInboxItem(Id(), ItemOf(P1), "not spam")];
        foreach (var command in commands)
        {
            var context = command is ReceiveInboundFile ? Mailbox : Person;
            Assert.True((await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct)).Committed);
            Given(memory, context, command);
        }

        var stored = await pg.ReadStreamAsync(Tenant, StreamOf(P1), Ct);
        Assert.Equal(Json(memory.Log.Select(e => e.Event).ToArray()), Json(stored.Select(e => e.Event).ToArray()));
        var state = await pg.GetStateAsync(Tenant, StreamOf(P1), Ct);
        Assert.Equal(Json(memory.State<InboxItemState>(StreamOf(P1))), Json(state?.State));
    }
}
