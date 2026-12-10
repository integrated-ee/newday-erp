using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PartyLedgerModule;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Audit #191 on both kernels: one audit record per committed step, journal line parties, entry
/// queries (totals and pages) and events by command and stream, all through <see cref="IKernelHistory"/>.
/// </summary>
public abstract class HistoryScenarios(IKernelFactory factory)
{
    /// <summary>The kernels' clock: a whole number of microseconds, so PostgreSQL's precision keeps it exactly.</summary>
    public static readonly DateTimeOffset Clock = new DateTimeOffset(2026, 11, 5, 12, 34, 56, TimeSpan.Zero).AddTicks(1_234_560);

    private static Guid Id() => Guid.NewGuid();

    private static Guid[] Ids(ExecutionResult result) => [.. result.Steps.Select(s => s.Command.CommandId)];

    private static async Task<int> AuditCountAsync(IKernelUnderTest kernel, IReadOnlyCollection<Guid> ids) =>
        (await kernel.History.FindAuditAsync(Ctx.Tenant, ids, Ct)).Count;

    /// <summary>An agent acting for a person, with a correlation id, a reason and two sources.</summary>
    private static CommandContext AgentContext() => Ctx with
    {
        Actor = new Actor("agent-7", ActorKind.Agent),
        OnBehalfOf = new Actor("test-user", ActorKind.Person),
        CorrelationId = Guid.NewGuid(),
        Provenance = new Provenance(
            "Order 77 received by email",
            [new SourceReference("email", "<order-77@customer.example>", Label: "Order 77"), new SourceReference("file", "evidence/3f/ab12", "sha256:3fab12", "order-77.pdf")]),
    };

    // ---- 1. audit records ----------------------------------------------------------------------

    [Fact]
    public async Task Every_committed_step_including_follow_ups_gets_exactly_the_audit_record_AuditTrail_builds()
    {
        // [SCENARIO] #191: the audit trail answers who did what, for whom, when, why and on which data.
        // Each committed step (the sync reactor's bonus deposit too) gets one record, written with the
        // commit; its fields are those AuditTrail.Build gives for the same steps: actor, on-behalf-of,
        // correlation, provenance, reads (version, value and number reads) and numbers, and the commit
        // time from the kernel's clock (microseconds kept).
        await using var kernel = await factory.StartAsync(new ToyModule(), new WelcomeBonusModule());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "B", "Bob"), new SetFee(Id(), 0.50m));
        var context = AgentContext();
        var transfer = new Transfer(Id(), "B", "A", 1m);
        var invoice = new IssueInvoice(Id(), "A", 10m);
        var plan = new CommandPlan(Id(), [new OpenAccount(Id(), "A", "Alice"), transfer, invoice]);

        var result = await kernel.Kernel.ExecuteAsync(context, plan, Ct);

        Assert.True(result.Committed);
        Assert.Equal(4, result.Steps.Count);
        var expected = AuditTrail.Build(context, plan.PlanId, result.Steps, Clock, kernel.Catalog);
        var audit = await kernel.History.FindAuditAsync(context.Tenant, Ids(result), Ct);

        Assert.Equal(Canon.Json(expected), Canon.Json(audit));
        Assert.Equal([0, 1, 2, 3], audit.Select(a => a.Step));
        Assert.Contains(audit, a => a.CommandId == WelcomeBonusModule.BonusId("A") && a.CommandName == "toy.deposit");
        Assert.All(audit, a =>
        {
            Assert.Equal(plan.PlanId, a.PlanId);
            Assert.Equal(Clock, a.CommittedAt);
            Assert.Equal(TimeSpan.Zero, a.CommittedAt.Offset);
            Assert.Equal(context.Actor, a.Actor);
            Assert.Equal(context.OnBehalfOf, a.OnBehalfOf);
            Assert.Equal(context.CorrelationId, a.CorrelationId);
            Assert.Equal("Order 77 received by email", a.Provenance.Reason);
            Assert.Equal(context.Provenance!.Sources, a.Provenance.Sources);
        });
        Assert.Contains(audit.Single(a => a.CommandId == transfer.CommandId).Reads, r => r.Kind == AuditReadKind.Value && r.Stream == Settings);
        var invoiced = audit.Single(a => a.CommandId == invoice.CommandId);
        Assert.Contains(invoiced.Reads, r => r.Kind == AuditReadKind.Number);
        Assert.Equal([new DrawnNumber(InvoiceSeries, 1, "SI-1")], invoiced.Numbers);
    }

    [Fact]
    public async Task Simulations_refusals_and_duplicate_retries_add_no_audit_records()
    {
        // [SCENARIO] #191: the audit trail records what committed, once. A simulation or a refusal
        // committed nothing; a retry of a committed plan or command returns the stored result and must
        // not add a second record (the command id is unique in the trail).
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));

        var simulated = await kernel.SimulateAsync(new Deposit(Id(), "A", 1m), new Deposit(Id(), "A", 2m));
        Command[] refusedCommands = [new Deposit(Id(), "A", 1m), new Deposit(Id(), "MISSING", 1m)];
        var refused = await kernel.ExecuteAsync(refusedCommands);
        var plan = new CommandPlan(Id(), [new Deposit(Id(), "A", 3m), new Deposit(Id(), "A", 4m)]);
        var committed = await kernel.ExecuteAsync(plan);
        var againPlan = await kernel.ExecuteAsync(plan);
        var againCommand = await kernel.ExecuteAsync(plan.Commands[1]);

        Assert.True(againPlan.Duplicate && againCommand.Duplicate, "The retries must be duplicates for this test to mean anything.");
        Assert.False(refused.Committed);
        Assert.Equal(0, await AuditCountAsync(kernel, Ids(simulated)));
        Assert.Equal(0, await AuditCountAsync(kernel, [.. refusedCommands.Select(c => c.CommandId)]));
        Assert.Equal(2, await AuditCountAsync(kernel, Ids(committed)));
    }

    // ---- 3. journal line parties -----------------------------------------------------------------

    [Fact]
    public async Task A_journal_line_party_round_trips_and_a_missing_party_stays_null()
    {
        // [SCENARIO] #191: the party on a receivables line is what lets a customer's balance be totalled
        // and explained from the ledger, so it must come back from the store exactly; lines without a
        // party must not get one.
        await using var kernel = await factory.StartAsync(new PartyLedgerModule());
        var withParty = new PostSale(Id(), "S1", "C", new DateOnly(2026, 11, 1), 100m);
        var withoutParty = new PostSale(Id(), "S2", null, new DateOnly(2026, 11, 2), 10m);
        await kernel.GivenAsync(withParty, withoutParty);

        var journal = await kernel.JournalAsync();
        Assert.Equal([Customer("C"), null], journal[0].Entry.Lines.Select(l => l.Party));
        Assert.Equal([null, null], journal[1].Entry.Lines.Select(l => l.Party));
        Assert.Equal(Canon.Json(EntryOf(withParty)), Canon.Json(journal[0].Entry));

        var found = await kernel.History.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(DocumentNo: "S1"), 10, null, Ct);
        Assert.Equal(Canon.Json(EntryOf(withParty)), Canon.Json(Assert.Single(found).Entry));
    }

    // ---- 4. entry queries ------------------------------------------------------------------------

    /// <summary>
    /// S1 C 100 on 1 Nov; S2 D 50 on 10 Nov; S3 C 30 on 20 Nov with ledger X lines for party E; S5 no
    /// party 10 on 25 Nov; and S4 C 70 on 15 Nov in another company.
    /// </summary>
    internal static async Task<CommandContext> PostSalesAsync(IKernelUnderTest kernel, CommandContext otherCompany, Guid[] ids)
    {
        await kernel.GivenAsync(
            new PostSale(ids[0], "S1", "C", new DateOnly(2026, 11, 1), 100m),
            new PostSale(ids[1], "S2", "D", new DateOnly(2026, 11, 10), 50m),
            new PostSale(ids[2], "S3", "C", new DateOnly(2026, 11, 20), 30m, ParallelParty: "E"),
            new PostSale(ids[3], "S5", null, new DateOnly(2026, 11, 25), 10m));
        await kernel.GivenAsync(otherCompany, new PostSale(ids[4], "S4", "C", new DateOnly(2026, 11, 15), 70m));
        return otherCompany;
    }

    /// <summary>The queries both the scenario and the parity test ask.</summary>
    internal static IReadOnlyList<EntryQuery> Queries(long s3Sequence) =>
    [
        new(Account: "1200"),
        new(Account: "3000"),
        new(Party: Customer("C")),
        new(Account: "1200", Party: Customer("C")),
        new(Account: "1200", From: new DateOnly(2026, 11, 10), To: new DateOnly(2026, 11, 20)),
        new(DocumentNo: "S2"),
        new(Sequence: s3Sequence),
        new(Party: Customer("E")),
        new(Party: Customer("NOBODY")),
        new(),
    ];

    [Fact]
    public async Task Entry_totals_filter_by_account_party_dates_document_and_sequence_count_only_the_primary_ledger_and_only_the_company_asked()
    {
        // [SCENARIO] #191: explain and reports total balances from these queries, so each filter must
        // select exactly: S4 is another company's and never counts; ledger X lines (party E, 999) never
        // count, so party E has no entries at all; a document or sequence query sums its whole primary
        // ledger, which balances to zero.
        await using var kernel = await factory.StartAsync(new PartyLedgerModule());
        var other = await PostSalesAsync(kernel, OtherCompany(), [Id(), Id(), Id(), Id(), Id()]);
        var sequences = (await kernel.PostedEntriesAsync()).ToDictionary(p => p.Entry.DocumentNo!, p => p.Sequence, StringComparer.Ordinal);
        var queries = Queries(sequences["S3"]);
        EntryTotals[] expected =
        [
            new(4, 190m, "EUR"),
            new(4, -190m, "EUR"),
            new(2, 130m, "EUR"),
            new(2, 130m, "EUR"),
            new(2, 80m, "EUR"),
            new(1, 0m, "EUR"),
            new(1, 0m, "EUR"),
            EntryTotals.None,
            EntryTotals.None,
            new(4, 0m, "EUR"),
        ];

        for (var i = 0; i < queries.Count; i++)
        {
            var totals = await kernel.History.SummarizeEntriesAsync(Ctx.Tenant, Ctx.Company, queries[i], Ct);
            Assert.True(expected[i] == totals, $"Query {Canon.Json(queries[i])} must total {expected[i]}, but got {totals}.");
        }

        Assert.Equal(new EntryTotals(1, 70m, "EUR"), await kernel.History.SummarizeEntriesAsync(Ctx.Tenant, other.Company, new EntryQuery(Account: "1200"), Ct));
        Assert.Equal(EntryTotals.None, await kernel.History.SummarizeEntriesAsync(Ctx.Tenant, new CompanyId(Guid.NewGuid()), new EntryQuery(), Ct));
    }

    [Fact]
    public async Task FindEntries_pages_by_after_and_limit_in_sequence_order_with_whole_entries()
    {
        // [SCENARIO] #191: explain lists entries in bounded pages (keyset by sequence) so a database
        // never loads a whole account; an entry comes with all its lines, the ledger X ones included,
        // even when only one line matched.
        await using var kernel = await factory.StartAsync(new PartyLedgerModule());
        await PostSalesAsync(kernel, OtherCompany(), [Id(), Id(), Id(), Id(), Id()]);
        var query = new EntryQuery(Account: "1200");

        var first = await kernel.History.FindEntriesAsync(Ctx.Tenant, Ctx.Company, query, 2, null, Ct);
        var second = await kernel.History.FindEntriesAsync(Ctx.Tenant, Ctx.Company, query, 2, first[^1].Sequence, Ct);
        var third = await kernel.History.FindEntriesAsync(Ctx.Tenant, Ctx.Company, query, 2, second[^1].Sequence, Ct);

        Assert.Equal(["S1", "S2"], first.Select(e => e.Entry.DocumentNo));
        Assert.Equal(["S3", "S5"], second.Select(e => e.Entry.DocumentNo));
        Assert.Empty(third);
        var all = first.Concat(second).ToArray();
        Assert.Equal(all.Select(e => e.Sequence).Order(), all.Select(e => e.Sequence));
        Assert.Equal(4, all[2].Entry.Lines.Count);

        var posted = await kernel.PostedEntriesAsync();
        Assert.All(all, e => Assert.Equal(Canon.Json(posted.Single(p => p.Sequence == e.Sequence)), Canon.Json(e)));
    }

    // ---- 5. events by command and by stream ------------------------------------------------------

    [Fact]
    public async Task FindEvents_returns_the_commands_events_in_log_order_and_ReadStream_a_streams_events_in_version_order()
    {
        // [SCENARIO] #191: explain shows the events a command appended, and record history walks a
        // stream; both must be complete and ordered, whatever order the ids are asked in.
        await using var kernel = await factory.StartAsync(new ToyModule(), new ToyPolicyModule());
        var open = new OpenAccount(Id(), "A", "Alice");
        var big = new Deposit(Id(), "A", 20_000m);
        var openB = new OpenAccount(Id(), "B", "Bob");
        var small = new Deposit(Id(), "A", 1m);
        await kernel.GivenAsync(open, big, openB, small);
        var log = await kernel.LogAsync();

        var events = await kernel.History.FindEventsAsync(Ctx.Tenant, [small.CommandId, open.CommandId, big.CommandId], Ct);
        var stream = await kernel.History.ReadStreamAsync(Ctx.Tenant, Account("A"), Ct);
        var unknown = await kernel.History.ReadStreamAsync(Ctx.Tenant, Account("NONE"), Ct);

        Assert.Equal(Canon.Log(log.Where(e => e.CommandId != openB.CommandId)), Canon.Log(events));
        Assert.Equal(4, events.Count);
        Assert.Equal(Canon.Log(log.Where(e => e.Stream == Account("A"))), Canon.Log(stream));
        Assert.Equal([1L, 2L, 3L], stream.Select(e => e.Version));
        Assert.Empty(unknown);
    }
}

public sealed class InMemoryHistoryScenarios() : HistoryScenarios(new InMemoryKernelFactory(new FixedTime(Clock)));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresHistoryScenarios(PostgresServer server)
    : HistoryScenarios(new PostgresKernelFactory(server, new PostgresKernelOptions { Time = new FixedTime(Clock) }));
