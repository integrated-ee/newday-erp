using CsCheck;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md section 5 (PV70-PV78), the kernel's half, on both kernels:
/// <see cref="IKernelHistory.FindActivityAsync"/> lists a company's audit records newest first with who, for whom, why,
/// what it changed and the document it posted; filters; keyset paging bound to its query; nothing of other companies,
/// refusals or simulations; and the same pages on both kernels (property).
/// </summary>
public abstract class ActivityLogScenarios(IKernelFactory factory, PolicyClock clock)
{
    private static readonly Actor Agent = new("agent-1", ActorKind.Agent);

    private static readonly Actor Ann = new("ann", ActorKind.Person);

    private static readonly SourceReference Pdf = new("file", "blob-7f3a", "sha256:9f86d081", "invoice.pdf");

    private static readonly Provenance FromTheEmail = new("From the email", [Pdf]);

    private static CommandContext AgentCtx => Ctx with { Actor = Agent, OnBehalfOf = Ann, Provenance = FromTheEmail };

    /// <summary>The default person without the shared test reason: the log's "has reason" depends on it.</summary>
    private static CommandContext Person => NewDay.Kernel.Testing.TestContexts.WithoutReason();

    private static Guid Id() => Guid.NewGuid();

    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 11, 5, hour, minute, 0, TimeSpan.Zero);

    /// <summary>
    /// 08:00 the person defines the series and opens A1 and B1; 09:00 the agent (for Ann, "From the email", invoice.pdf)
    /// issues SI-1 to A1; 10:00 the agent deposits 100.00 to A1; 11:00 the person deposits 25.00 to A1 without
    /// provenance; 11:30 a refused deposit; 11:45 a simulated deposit.
    /// </summary>
    private sealed record Books(IKernelUnderTest Kernel, Guid[] Givens, Guid Invoice, Guid AgentDeposit, Guid PersonDeposit, Guid Refused, Guid Simulated) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kernel.DisposeAsync();
    }

    private async Task<Books> BooksAsync()
    {
        clock.Now = At(8);
        var kernel = await factory.StartAsync(new ToyModule());
        Command[] givens = [ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Account A1"), new OpenAccount(Id(), "B1", "Account B1")];
        await kernel.GivenAsync(Person, givens);

        clock.Now = At(9);
        var invoice = new IssueInvoice(Id(), "A1", 120.00m);
        await kernel.GivenAsync(AgentCtx, invoice);
        clock.Now = At(10);
        var agentDeposit = new Deposit(Id(), "A1", 100.00m);
        await kernel.GivenAsync(AgentCtx, agentDeposit);
        clock.Now = At(11);
        var personDeposit = new Deposit(Id(), "A1", 25.00m);
        await kernel.GivenAsync(Person, personDeposit);
        clock.Now = At(11, 30);
        var refused = new Deposit(Id(), "NOPE", 1m);
        Assert.False((await kernel.ExecuteAsync(Person, refused)).Committed);
        clock.Now = At(11, 45);
        var simulated = new Deposit(Id(), "A1", 2m);
        await kernel.Kernel.SimulateAsync(Person, CommandPlan.Of(simulated), Ct);

        return new Books(kernel, [.. givens.Select(g => g.CommandId)], invoice.CommandId, agentDeposit.CommandId, personDeposit.CommandId, refused.CommandId, simulated.CommandId);
    }

    private static async Task<IReadOnlyList<ActivityEntry>> AllAsync(IKernelUnderTest kernel, ActivityQuery query, int limit = 3, CompanyId? company = null)
    {
        var entries = new List<ActivityEntry>();
        string? after = null;
        for (var guard = 0; guard < 200; guard++)
        {
            var page = await kernel.History.FindActivityAsync(Ctx.Tenant, company ?? Ctx.Company, query, limit, after, Ct);
            Assert.True(page.Entries.Count <= limit, "A page never holds more than its limit.");
            entries.AddRange(page.Entries);
            if (page.Next is null)
            {
                return entries;
            }

            after = page.Next;
        }

        throw new InvalidOperationException("The activity log did not end within 200 pages.");
    }

    private static Guid[] Ids(IEnumerable<ActivityEntry> entries) => [.. entries.Select(e => e.Audit.CommandId)];

    [Fact]
    public async Task PV70_the_log_lists_committed_commands_newest_first_with_who_for_whom_why_what_and_the_document()
    {
        // [SCENARIO] PV70 (kernel half): refusals and simulations leave no audit record, so they are not listed.
        await using var books = await BooksAsync();

        var page = await books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct);

        Assert.Null(page.Next);
        Assert.Equal([books.PersonDeposit, books.AgentDeposit, books.Invoice, .. books.Givens.Reverse()], Ids(page.Entries));

        var person = page.Entries[0];
        Assert.Equal((new Actor("test-user", ActorKind.Person), (Actor?)null, At(11)), (person.Audit.Actor, person.Audit.OnBehalfOf, person.Audit.CommittedAt));
        Assert.Null(person.Audit.Provenance.Reason);
        Assert.Equal([ToyModule.Account("A1")], person.Streams);
        Assert.Null(person.DocumentNo);

        var agent = page.Entries[1];
        Assert.Equal((Agent, (Actor?)Ann, At(10)), (agent.Audit.Actor, agent.Audit.OnBehalfOf, agent.Audit.CommittedAt));
        Assert.Equal("From the email", agent.Audit.Provenance.Reason);
        Assert.Equal([Pdf], agent.Audit.Provenance.Sources);
        Assert.Equal("toy.deposit", agent.Audit.CommandName);

        var invoice = page.Entries[2];
        Assert.Equal("toy.issue-invoice", invoice.Audit.CommandName);
        Assert.Equal([ToyModule.Invoice("SI-1")], invoice.Streams);
        Assert.Equal("SI-1", invoice.DocumentNo);
        Assert.DoesNotContain(books.Refused, Ids(page.Entries));
        Assert.DoesNotContain(books.Simulated, Ids(page.Entries));
    }

    [Fact]
    public async Task PV72_each_filter_keeps_exactly_the_matching_rows_newest_first()
    {
        // [SCENARIO] PV72 (kernel half), PV73 with instants (the query turns company dates into instants), PV74.
        await using var books = await BooksAsync();
        var k = books.Kernel;
        Guid[] givens = [.. books.Givens.Reverse()];

        var listed0 = Ids(await AllAsync(k, new ActivityQuery { ActorKind = ActorKind.Agent }));
        Assert.Equal([books.AgentDeposit, books.Invoice], listed0);
        var listed1 = Ids(await AllAsync(k, new ActivityQuery { ActorId = "test-user" }));
        Assert.Equal([books.PersonDeposit, .. givens], listed1);
        var listed2 = Ids(await AllAsync(k, new ActivityQuery { OnBehalfOfId = "ann" }));
        Assert.Equal([books.AgentDeposit, books.Invoice], listed2);
        var listed3 = Ids(await AllAsync(k, new ActivityQuery { CommandName = "toy.deposit" }));
        Assert.Equal([books.PersonDeposit, books.AgentDeposit], listed3);
        var listed4 = Ids(await AllAsync(k, new ActivityQuery { HasReason = false }));
        Assert.Equal([books.PersonDeposit, .. givens], listed4);
        var listed5 = Ids(await AllAsync(k, new ActivityQuery { HasReason = true, ActorKind = ActorKind.Agent }));
        Assert.Equal([books.AgentDeposit, books.Invoice], listed5);
        var listed6 = Ids(await AllAsync(k, new ActivityQuery { From = At(9, 30), To = At(10, 30) }));
        Assert.Equal([books.AgentDeposit], listed6);
        var listed7 = Ids(await AllAsync(k, new ActivityQuery { From = At(10), To = At(11) }));
        Assert.Equal([books.AgentDeposit], listed7);
        var listed8 = Ids(await AllAsync(k, new ActivityQuery { Record = ToyModule.Account("A1") }));
        Assert.Equal([books.PersonDeposit, books.AgentDeposit, books.Givens[1]], listed8);
        Assert.Empty(await AllAsync(k, new ActivityQuery { ActorKind = ActorKind.Plugin }));
    }

    [Fact]
    public async Task PV75_paging_lists_every_record_of_the_company_once_and_nothing_of_another_company()
    {
        // [SCENARIO] PV75.
        await using var books = await BooksAsync();
        clock.Now = At(12);
        var other = new OpenAccount(Id(), "Z1", "Another company's account");
        await books.Kernel.GivenAsync(OtherCompany() with { Provenance = null }, other);

        var whole = Ids((await books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct)).Entries);
        var paged = Ids(await AllAsync(books.Kernel, ActivityQuery.All, limit: 2));

        Assert.Equal(6, whole.Length);
        Assert.Equal(whole, paged);
        Assert.DoesNotContain(other.CommandId, paged);
        var theirs = Ids((await books.Kernel.History.FindActivityAsync(Ctx.Tenant, OtherCompany().Company, ActivityQuery.All, 50, null, Ct)).Entries);
        Assert.DoesNotContain(books.PersonDeposit, theirs);
    }

    [Fact]
    public async Task PV76_a_cursor_only_continues_the_query_it_was_made_for_and_limits_are_bounded()
    {
        // [SCENARIO] PV76: a cursor used with another filter would page from a wrong position.
        await using var books = await BooksAsync();
        var first = await books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 2, null, Ct);
        Assert.NotNull(first.Next);

        await Assert.ThrowsAsync<FormatException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { ActorKind = ActorKind.Agent }, 2, first.Next, Ct));
        await Assert.ThrowsAsync<FormatException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, OtherCompany().Company, ActivityQuery.All, 2, first.Next, Ct));
        await Assert.ThrowsAsync<FormatException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 2, "not-a-cursor", Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 0, null, Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, ActivityQuery.MaxLimit + 1, null, Ct));

        var second = await books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 2, first.Next, Ct);
        Assert.Equal([books.Invoice, books.Givens[2]], Ids(second.Entries));
    }

    [Fact]
    public async Task PV96_a_cursor_of_another_company_gets_the_same_answer_as_text_that_is_no_cursor()
    {
        // [SCENARIO] PV96 (review): a cursor carrying another company's command must not tell that the command exists.
        await using var books = await BooksAsync();
        clock.Now = At(12);
        var other = OtherCompany() with { Provenance = null };
        await books.Kernel.GivenAsync(other, new OpenAccount(Id(), "Z1", "Z1"), new OpenAccount(Id(), "Z2", "Z2"));
        var theirs = await books.Kernel.History.FindActivityAsync(Ctx.Tenant, other.Company, ActivityQuery.All, 1, null, Ct);
        Assert.NotNull(theirs.Next);

        var foreign = await Assert.ThrowsAsync<FormatException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 1, theirs.Next, Ct));
        var garbage = await Assert.ThrowsAsync<FormatException>(() => books.Kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 1, "not-a-cursor", Ct));

        Assert.Equal(garbage.Message, foreign.Message);
    }

    [Fact]
    public async Task PV99_a_date_range_reads_its_rows_on_the_first_page_however_many_newer_commands_there_are()
    {
        // [SCENARIO] PV99 (review): 10 commands on 1 Dec, 5 200 on 3 Dec. A date range is a key range of the log, so the
        // first page of 1 Dec holds its 10 rows and no cursor; a filtering scan would stop at the budget of 5 000 newer
        // rows with an empty page.
        clock.Now = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(Person, new OpenAccount(Id(), "A1", "A"));
        clock.Now = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var old = Enumerable.Range(0, 10).Select(_ => new Deposit(Id(), "A1", 1m)).ToArray();
        Assert.True((await kernel.ExecuteAsync(Person, old)).Committed);
        clock.Now = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);
        for (var plan = 0; plan < 52; plan++)
        {
            var result = await kernel.ExecuteAsync(Person, Enumerable.Range(0, 100).Select(_ => (Command)new Deposit(Id(), "A1", 1m)).ToArray());
            Assert.True(result.Committed, Canon.Json(result.Errors));
        }

        var query = new ActivityQuery { From = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), To = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero) };
        var page = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, 10, null, Ct);

        Assert.Equal(old.Select(d => d.CommandId).Reverse(), Ids(page.Entries));
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task PV78_random_histories_page_exactly_the_matching_audit_records_newest_first() =>
        await Check.SampleAsync(
            Gen.Select(
                Gen.Select(Gen.Int[0, 2], Gen.Bool, Gen.OneOf("A1", "B1"), Gen.Int[1, 9_999]).Array[1, 12],
                Gen.Int[0, 9],
                Gen.Int[1, 4]),
            async sample =>
            {
                // [SCENARIO] PV78: persons, agents (refused without a reason) and the system, random reasons; every
                // matching audit record exactly once, newest first, through random page sizes. Extended with hasWarnings
                // (command-warnings.md, "Tests that change").
                var (steps, filter, limit) = sample;
                clock.Now = At(8);
                await using var kernel = await factory.StartAsync(new ToyModule());
                var expected = new List<(Guid Id, ActorKind Kind, bool Reason, string? Account, string Command)>();
                foreach (var given in new Command[] { new OpenAccount(Id(), "A1", "A"), new OpenAccount(Id(), "B1", "B") })
                {
                    await kernel.GivenAsync(Person, given);
                    expected.Add((given.CommandId, ActorKind.Person, false, ((OpenAccount)given).AccountNo, "toy.open-account"));
                }

                var minute = 0;
                foreach (var (who, reason, account, cents) in steps)
                {
                    clock.Now = At(9).AddMinutes(++minute);
                    var kind = who switch { 0 => ActorKind.Person, 1 => ActorKind.Agent, _ => ActorKind.System };
                    var context = Person with { Actor = new Actor("actor-" + who, kind), Provenance = reason ? new Provenance("reason " + cents) : null };
                    var deposit = new Deposit(Id(), account, cents / 100m);
                    var result = await kernel.ExecuteAsync(context, deposit);
                    Assert.Equal(kind != ActorKind.Agent || reason, result.Committed);
                    if (result.Committed)
                    {
                        expected.Add((deposit.CommandId, kind, reason, account, "toy.deposit"));
                    }
                }

                var (query, keep) = filter switch
                {
                    0 => (ActivityQuery.All, (Func<(Guid Id, ActorKind Kind, bool Reason, string? Account, string Command), bool>)(_ => true)),
                    1 => (new ActivityQuery { ActorKind = ActorKind.System }, e => e.Kind == ActorKind.System),
                    2 => (new ActivityQuery { HasReason = true }, e => e.Reason),
                    3 => (new ActivityQuery { HasReason = false }, e => !e.Reason),
                    4 => (new ActivityQuery { CommandName = "toy.open-account" }, e => e.Command == "toy.open-account"),
                    5 => (new ActivityQuery { Record = ToyModule.Account("B1") }, e => e.Account == "B1"),
                    6 => (new ActivityQuery { ActorKind = ActorKind.Agent, HasReason = true }, e => e.Kind == ActorKind.Agent && e.Reason),

                    // command-warnings.md (#324): the toy commands never warn, so hasWarnings=false keeps every row and
                    // true none (the fixture's warned rows: CommandWarningScenarios).
                    8 => (new ActivityQuery { HasWarnings = false, ActorKind = ActorKind.System }, e => e.Kind == ActorKind.System),
                    9 => (new ActivityQuery { HasWarnings = true }, _ => false),
                    _ => (new ActivityQuery { ActorId = "actor-0" }, e => e.Kind == ActorKind.Person && e.Command == "toy.deposit"),
                };

                var listed = Ids(await AllAsync(kernel, query, limit));

                Assert.Equal([.. Enumerable.Reverse(expected).Where(keep).Select(e => e.Id)], listed);
            },
            iter: Iterations,
            threads: 1);

    /// <summary>How many random histories PV78 tries.</summary>
    protected abstract int Iterations { get; }
}

public sealed class InMemoryActivityLogScenarios() : ActivityLogScenarios(Build(out var clock), clock)
{
    protected override int Iterations => 60;

    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }

    [Fact]
    public async Task PV77_a_filtering_scan_examines_at_most_the_budget_per_page_and_ends_early_with_a_cursor()
    {
        // [SCENARIO] PV77: 5 200 deposits without a reason after one with a reason. The first page of hasReason=true
        // examines 5 000 audit records, finds nothing and ends with a cursor (never an error, never a read of the whole
        // history); following the cursors finds the one row.
        var kernel = await new InMemoryKernelFactory().StartAsync(new ToyModule());
        var person = NewDay.Kernel.Testing.TestContexts.WithoutReason();
        await kernel.GivenAsync(person, new OpenAccount(Guid.NewGuid(), "A1", "A"));
        var reasoned = new Deposit(Guid.NewGuid(), "A1", 1m);
        await kernel.GivenAsync(person with { Provenance = new Provenance("The one with a reason") }, reasoned);
        for (var plan = 0; plan < 52; plan++)
        {
            var result = await kernel.ExecuteAsync(person, Enumerable.Range(0, 100).Select(_ => (Command)new Deposit(Guid.NewGuid(), "A1", 1m)).ToArray());
            Assert.True(result.Committed, Canon.Json(result.Errors));
        }

        var query = new ActivityQuery { HasReason = true };
        var first = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, 10, null, Ct);

        Assert.Empty(first.Entries);
        Assert.NotNull(first.Next);
        var found = new List<Guid>();
        var after = first.Next;
        for (var guard = 0; after is not null && guard < 10; guard++)
        {
            var page = await kernel.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, 10, after, Ct);
            found.AddRange(page.Entries.Select(e => e.Audit.CommandId));
            after = page.Next;
        }

        Assert.Null(after);
        Assert.Equal([reasoned.CommandId], found);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresActivityLogScenarios(PostgresServer server) : ActivityLogScenarios(Build(server, out var clock), clock)
{
    protected override int Iterations => 4;

    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
