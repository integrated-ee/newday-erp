using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec docs/specs/slice-4/inbox-hand-on.md IN62, IN78 and "Invariants" on the PostgreSQL kernel (needs Docker): workers
/// handing on the same item at the same moment commit once.
/// </summary>
public sealed class HandOnPostgresTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private const int Workers = 4;

    private async Task<(PostgresKernel Kernel, ContentStore Content)> NewPostgresAsync()
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), HandOnModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Basics())
        {
            // Bank accounts need a recent sign-in since #282 (integration/2026-12-02); the kernel's clock is the system's.
            var result = await pg.ExecuteAsync(Person with { SignedInAt = DateTimeOffset.UtcNow }, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Json(result.Errors));
        }

        return (pg, new ContentStore(new MemoryBlobStore()));
    }

    private static async Task<RecordedEvent> MailAsync(PostgresKernel pg, ContentStore content, byte[] file)
    {
        await content.PutAsync(Tenant, Company, file, Ct);
        var kind = InboxClassifiers.Of(HandOnModules()).Classify(file);
        var result = await pg.ExecuteAsync(Mailbox, CommandPlan.Of(FromMail(file, fileName: "file.xml", mediaType: InboundMediaTypes.Xml, kind: kind.Kind, format: kind.Format)), Ct);
        Assert.True(result.Committed, Json(result.Errors));
        return Assert.Single(await pg.ReadStreamAsync(Tenant, StreamOf(file), Ct));
    }

    [Fact]
    public async Task IN62_workers_handing_on_one_e_invoice_item_at_once_commit_once()
    {
        // [INVARIANT] Each item handed on at most once, under real concurrency.
        var (pg, content) = await NewPostgresAsync();
        await using var _ = pg;
        var recorded = await MailAsync(pg, content, D1x);
        var providers = EInvoiceProviders.Of(HandOnModules());

        var outcomes = await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ =>
            Task.Run(() => new EInvoiceInboxWorker(pg, pg, content, providers, Tenant).HandleAsync(recorded, Ct), Ct)));

        Assert.Single(outcomes, o => o.Kind == InboxHandOnOutcomeKind.HandedOn);
        Assert.All(outcomes.Where(o => o.Kind != InboxHandOnOutcomeKind.HandedOn), o => Assert.Contains(o.Kind, new[] { InboxHandOnOutcomeKind.NotNew, InboxHandOnOutcomeKind.AlreadyHandedOn }));
        var item = ItemOf(D1x);
        var itemEvents = await pg.ReadStreamAsync(Tenant, StreamOf(D1x), Ct);
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxItemCompleted)], itemEvents.Select(e => e.Event.GetType()).ToArray());
        var inbound = Assert.Single(await pg.ReadStreamAsync(Tenant, InboundStream(InboundOf(item)), Ct));
        Assert.Equal(item, Assert.IsType<EInvoiceReceived>(inbound.Event).InboxItemId);
        Assert.Equal(inbound.CommandId, itemEvents[1].CommandId);
    }

    [Fact]
    public async Task IN63_workers_refusing_one_item_at_once_record_the_refusal_once()
    {
        var (pg, content) = await NewPostgresAsync();
        await using var _ = pg;
        var providers = EInvoiceProviders.Of(HandOnModules());
        Assert.Equal(InboxHandOnOutcomeKind.HandedOn, (await new EInvoiceInboxWorker(pg, pg, content, providers, Tenant).HandleAsync(await MailAsync(pg, content, D1x), Ct)).Kind);
        var d2 = await MailAsync(pg, content, D2x);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ =>
            Task.Run(() => new EInvoiceInboxWorker(pg, pg, content, providers, Tenant).HandleAsync(d2, Ct), Ct)));

        Assert.Contains(outcomes, o => o.Kind == InboxHandOnOutcomeKind.Refused);
        Assert.All(outcomes, o => Assert.Contains(o.Kind, new[] { InboxHandOnOutcomeKind.Refused, InboxHandOnOutcomeKind.AlreadyRefused }));
        var itemEvents = await pg.ReadStreamAsync(Tenant, StreamOf(D2x), Ct);
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxHandOnRefused)], itemEvents.Select(e => e.Event.GetType()).ToArray());
        var state = (await pg.GetStateAsync(Tenant, StreamOf(D2x), Ct))?.State as InboxItemState;
        Assert.Equal(InboxItemStatus.New, state?.Status);
    }

    [Fact]
    public async Task IN78_workers_handing_on_one_statement_item_at_once_make_one_proposal()
    {
        // [INVARIANT] Each item handed on at most once, under real concurrency; nothing imported.
        var (pg, content) = await NewPostgresAsync();
        await using var _ = pg;
        var recorded = await MailAsync(pg, content, S1);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ =>
            Task.Run(() => new BankInboxWorker(pg, pg, content, [new Camt053Format()], Tenant).HandleAsync(recorded, Ct), Ct)));

        Assert.Single(outcomes, o => o.Kind == InboxHandOnOutcomeKind.Proposed);
        var item = ItemOf(S1);
        var proposal = Assert.Single(await pg.ReadStreamAsync(Tenant, BankStreams.ImportProposal(Company, item), Ct));
        Assert.IsType<BankImportProposed>(proposal.Event);
        var itemEvents = await pg.ReadStreamAsync(Tenant, StreamOf(S1), Ct);
        Assert.Equal([typeof(InboxItemReceived), typeof(InboxItemCompleted)], itemEvents.Select(e => e.Event.GetType()).ToArray());
        Assert.Empty(await pg.ReadStreamAsync(Tenant, BankStreams.Statement(Company, Lhv, S1Id), Ct));
    }

    [Fact]
    public async Task IN104_people_confirming_one_proposal_at_once_import_it_once()
    {
        // [SCENARIO] IN104: four people confirm at the same moment, each with its own command id.
        var (pg, content) = await NewPostgresAsync();
        await using var _ = pg;
        var recorded = await MailAsync(pg, content, S1);
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await new BankInboxWorker(pg, pg, content, [new Camt053Format()], Tenant).HandleAsync(recorded, Ct)).Kind);
        var item = ItemOf(S1);

        var attempts = await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => Task.Run(
            async () =>
            {
                try
                {
                    return (Result: (ExecutionResult?)await pg.ExecuteAsync(SignedInPerson, CommandPlan.Of(new ConfirmBankImport(Id(), item)), Ct), Conflict: false);
                }
                catch (KernelConflictException)
                {
                    return (Result: null, Conflict: true);
                }
            },
            Ct)));

        Assert.Single(attempts, a => a.Result is { Committed: true });
        Assert.All(
            attempts.Where(a => a.Result is not { Committed: true }),
            a => Assert.True(
                a.Conflict || a.Result!.Errors.Any(e => e.Code == BankErrors.ImportNotPending && e.Field == "proposalId"),
                "A second confirmation must be refused as not pending or conflict, got " + Json(a.Result?.Errors)));
        var proposal = await pg.ReadStreamAsync(Tenant, BankStreams.ImportProposal(Company, item), Ct);
        Assert.Equal(["bank.import-proposed", "bank.import-confirmed"], proposal.Select(e => e.ContractName));
        var statement = await pg.ReadStreamAsync(Tenant, BankStreams.Statement(Company, Lhv, S1Id), Ct);
        Assert.Equal(proposal[1].CommandId, Assert.Single(statement, e => e.Event is BankStatementImported).CommandId);
    }

    [Fact]
    public async Task IN71_a_confirmation_on_postgres_gives_the_same_events_as_in_memory()
    {
        // [INVARIANT] Replay equals state across kernels: the hand-on and confirmation give the same events on both.
        var (pg, content) = await NewPostgresAsync();
        await using var _ = pg;
        var recorded = await MailAsync(pg, content, S1);
        await new BankInboxWorker(pg, pg, content, [new Camt053Format()], Tenant).HandleAsync(recorded, Ct);
        var confirm = new ConfirmBankImport(Id(), ItemOf(S1));
        var onPostgres = await pg.ExecuteAsync(SignedInPerson, CommandPlan.Of(confirm), Ct);

        var rig = new HandOnRig();
        await rig.BankAsync(await rig.MailAsync(S1, "file.xml"));
        var inMemory = rig.Kernel.Execute(SignedInPerson, CommandPlan.Of(confirm));

        Assert.True(onPostgres.Committed, Json(onPostgres.Errors));
        Assert.Equal(
            Json(inMemory.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray()),
            Json(onPostgres.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray()));
    }
}
