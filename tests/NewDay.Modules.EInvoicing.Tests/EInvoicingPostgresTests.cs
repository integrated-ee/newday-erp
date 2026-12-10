using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class EInvoicingPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The duplicate rules under real concurrency, and the main flow on the PostgreSQL kernel giving the same events as in
/// memory (spec invariants "exactly once per file and per number" and "replay"). Needs Docker.
/// </summary>
public sealed class EInvoicingPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<PostgresKernel> NewPostgresAsync(params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = new FixedClock(At) }, Ct);
        foreach (var command in Basics([SetUp(), .. more]))
        {
            // Signed in at the kernel's clock: the setup creates a bank account and sets the seller (step-up, #282 SM8a/SM9).
            var given = await pg.ExecuteAsync(Person with { SignedInAt = At }, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        return pg;
    }

    [Fact]
    public async Task Concurrent_receives_of_one_sellers_number_commit_once()
    {
        // [INVARIANT] Exactly once per number under concurrency: six pollers record A-1001 from six different files at
        // the same time; one commits, the others are refused as duplicate numbers.
        await using var pg = await NewPostgresAsync();
        var commands = Enumerable.Range(0, 6).Select(i => Receive(D1(), messageId: "m-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        Assert.Equal(6, commands.Select(c => c.ContentSha256).Distinct(StringComparer.Ordinal).Count());

        var results = await Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(Person, CommandPlan.Of(c), Ct), Ct)));

        Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == EInvoiceErrors.DuplicateNumber));
    }

    [Fact]
    public async Task Concurrent_receives_of_one_file_commit_once()
    {
        // [INVARIANT] Exactly once per file under concurrency: the same bytes under six message ids.
        await using var pg = await NewPostgresAsync();
        var first = Receive(D1());
        var commands = Enumerable.Range(0, 6).Select(i => first with { CommandId = Id(), InboundId = Id(), MessageId = "m-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToArray();

        var results = await Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(Person, CommandPlan.Of(c), Ct), Ct)));

        Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code is EInvoiceErrors.DuplicateFile or EInvoiceErrors.DuplicateNumber));
    }

    [Fact]
    public async Task Concurrent_sends_of_one_invoice_request_one_attempt()
    {
        // [INVARIANT] Never two pending attempts: four people press "Send e-invoice" at once.
        await using var pg = await NewPostgresAsync(Si1());

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => pg.ExecuteAsync(Person, CommandPlan.Of(Send()), Ct), Ct)));

        Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == EInvoiceErrors.SendPending));
    }

    [Fact]
    public async Task N25a_two_tenants_with_the_same_company_id_in_their_own_databases_both_send_and_are_delivered()
    {
        // [SCENARIO] N25a on PostgreSQL: two tenants, each in its own tenant database, both with company id `Company`
        // and the same stream versions, and one channel shared by both (as the host has). Each tenant's auto-send and
        // record commit under its own ids, the channel gets two messages with different keys and file ids, and
        // neither is "already sent".
        var tenantB = TenantWorkerIdsTests.TenantB;
        var channel = new FakeChannel();
        var content = new ContentStore(new MemoryBlobStore());
        var providers = EInvoiceProviders.Of(AllModules());
        var options = new EInvoiceWorkerOptions(AttachPdf: false);
        var sent = new Dictionary<TenantId, (RecordedEvent Request, RecordedEvent Sent)>();
        foreach (var person in new[] { Person, TenantWorkerIdsTests.PersonB })
        {
            var tenant = person.Tenant;
            await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = new FixedClock(At) }, Ct);
            var si1 = Si1();
            foreach (var command in Basics(SetUp(autoSend: true), si1))
            {
                var given = await pg.ExecuteAsync(person with { SignedInAt = At }, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
            }

            var worker = new EInvoiceOutboundWorker(pg, pg, content, providers, [channel], tenant, options);
            var posting = Assert.Single(await pg.FindEventsAsync(tenant, [si1.CommandId], Ct), e => e.Event is SalesInvoicePosted);

            Assert.Equal(EInvoiceOutcomeKind.Requested, (await worker.HandleAsync(posting, Ct)).Kind);
            var request = Assert.Single(await pg.ReadStreamAsync(tenant, Outbound(), Ct), e => e.Event is EInvoiceSendRequested);
            Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(tenant, posting), request.CommandId);
            Assert.Equal(EInvoiceOutcomeKind.Sent, (await worker.HandleAsync(request, Ct)).Kind);
            var record = Assert.Single(await pg.ReadStreamAsync(tenant, Outbound(), Ct), e => e.Event is EInvoiceSent);
            Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(tenant, request), record.CommandId);
            sent[tenant] = (request, record);
        }

        var (a, b) = (sent[Tenant], sent[tenantB]);
        Assert.Equal((a.Request.Stream, a.Request.Version), (b.Request.Stream, b.Request.Version));
        Assert.NotEqual(a.Request.CommandId, b.Request.CommandId);
        Assert.NotEqual(a.Sent.CommandId, b.Sent.CommandId);
        Assert.Equal(
            [(Tenant, a.Sent.CommandId, EInvoiceOutboundWorker.FileId(Tenant, a.Request)), (tenantB, b.Sent.CommandId, EInvoiceOutboundWorker.FileId(tenantB, b.Request))],
            channel.Sends.Select(m => (m.Account.Tenant, m.MessageKey, m.FileId)).ToArray());
        Assert.NotEqual(channel.Sends[0].FileId, channel.Sends[1].FileId);
        Assert.Equal(("msg-1", false), (((EInvoiceSent)a.Sent.Event).MessageId, ((EInvoiceSent)a.Sent.Event).AlreadySent));
        Assert.Equal(("msg-2", false), (((EInvoiceSent)b.Sent.Event).MessageId, ((EInvoiceSent)b.Sent.Event).AlreadySent));
    }

    [Fact]
    public async Task Send_record_receive_and_convert_give_the_same_events_on_postgres_and_in_memory()
    {
        // [INVARIANT] Replay / parity: the same commands give the same events and states on both kernels.
        Command[] flow =
        [
            Si1(),
            Send(),
            SetupAndSendTests.Sent(1),
            Receive(D1(), D1Id, VendorV),
            BookD1(D1Id),
            new DiscardInboundEInvoice(Id(), Guid.NewGuid(), "unknown"),
        ];
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), new FixedClock(At));
        Given(memory, Person, Basics(SetUp()));
        await using var pg = await NewPostgresAsync();

        var inMemory = flow.Select(c => Json(memory.Execute(Person, CommandPlan.Of(c)).Steps.Select(s => new { s.Events, s.Errors }))).ToArray();
        var onPostgres = new List<string>();
        foreach (var command in flow)
        {
            onPostgres.Add(Json((await pg.ExecuteAsync(Person, CommandPlan.Of(command), Ct)).Steps.Select(s => new { s.Events, s.Errors })));
        }

        Assert.Equal(inMemory, onPostgres);
        Assert.Single(Logged<InboundEInvoiceConverted>(memory));
        Assert.Contains(EInvoiceErrors.InboundNotFound, inMemory[^1], StringComparison.Ordinal);
        Assert.Equal(
            Json(memory.State<InboundEInvoiceState>(Inbound(D1Id))),
            Json((await pg.GetStateAsync(Tenant, Inbound(D1Id), Ct))?.State));
    }

    [Fact]
    public async Task IL13c_on_postgresql_person_item_name_of_send_requested_is_sealed_at_rest()
    {
        // [SCENARIO] IL13c / ILE19 (sealing at rest): e-invoice.send-requested carries the line's description as the
        // plaintext itemName and the person text in personItemName as a pd1:d: value; no table holds the name.
        var resource = new Guid("00000000-0000-4000-8000-0000000000a1");
        const string role = "2026-11-02 Analüütik: Requirements workshop";
        const string name = "2026-11-02 Mari Maasikas: Requirements workshop";
        IModule[] modules =
        [
            new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(), new ProjectsModule(),
            new EInvoicingModule(), new TestProvidersModule(new TestJsonFormat()), new NewDay.Localization.EU.EuLocalizationModule(), new EstonianLocalizationModule(),
        ];
        var db = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(db, modules, new PostgresKernelOptions { Time = new FixedClock(At) }, Ct);
        Command[] given =
        [
            .. Basics(
                SetUp(),
                new CreateCalendar(Id(), "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode),
                new CreateResource(Id(), resource, "Mari Maasikas", 30.00m, 80.00m, "STANDARD"),
                new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(2m, 80.00m, role) with { PersonText = new LinePersonText("resource", resource, name) }, Line(1m, 18.40m, "Taxi")])),
            Send(),
        ];
        foreach (var command in given)
        {
            var result = await pg.ExecuteAsync(Person with { SignedInAt = At }, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        await using var connection = new NpgsqlConnection(db);
        await connection.OpenAsync(Ct);
        await using (var select = new NpgsqlCommand("select data::text from event where contract_name = 'e-invoice.send-requested'", connection))
        {
            var stored = JsonNode.Parse((string)(await select.ExecuteScalarAsync(Ct))!)!;
            var line = stored["invoice"]!["lines"]![0]!;
            Assert.Equal(role, (string)line["itemName"]!);
            Assert.StartsWith("pd1:d:", (string)line["personItemName"]!["text"]!, StringComparison.Ordinal);
        }

        await using var count = new NpgsqlCommand("select count(*) from event e where strpos(lower(e::text), 'maasikas') > 0", connection);
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync(Ct))!);
    }
}
