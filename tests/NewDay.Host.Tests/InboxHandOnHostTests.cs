using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/slice-4/inbox-hand-on.md IN92 on the real host with the PostgreSQL kernel (needs Docker): with the
/// inbox module installed, the server runs each hand-on worker as an event-log subscriber (<c>e-invoicing.inbox</c>,
/// <c>bank.inbox</c>). An uploaded e-invoice and an uploaded bank statement are handed on by those subscribers, with
/// nobody calling a worker, each exactly once, also when every event is delivered again after a restart.
/// </summary>
/// <remarks>
/// The tests wait for a condition, not for a time: until each subscriber's stored position (<c>subscriber_position</c>)
/// has passed the items' <c>inbox.item-received</c> events. A subscriber stores its position only after its handler
/// returned, so from then on whatever it did with the items is committed.
/// </remarks>
public sealed class InboxHandOnHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string EInvoiceSubscriber = "e-invoicing.inbox";

    private const string BankSubscriber = "bank.inbox";

    private static readonly string[] Subscribers = [EInvoiceSubscriber, BankSubscriber];

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-000000034092");

    private const string LhvIban = "EE367700771000000001";

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static CompanyId Company => new(Demo);

    /// <summary>The e-invoicing spec's D1 (V's invoice A-1001 of 3 Nov, 421.60), as Peppol BIS UBL.</summary>
    private static byte[] D1x => Invoice("A-1001", "d1");

    /// <summary>D1 numbered A-1002: another invoice of V, other bytes (spec IN95, the next item).</summary>
    private static byte[] D2 => Invoice("A-1002", "d2");

    private static byte[] Invoice(string number, string fileId) => new PeppolBisBillingFormat().Serialize(
        new EInvoice(
            EInvoiceKind.Invoice,
            number,
            new DateOnly(2026, 11, 3),
            new DateOnly(2026, 11, 17),
            null,
            "EUR",
            null,
            null,
            "1234561",
            null,
            new EInvoiceParty("Kontoritarbed OÜ", "10000002", "EE100000002", new EInvoiceAddress("Pärnu mnt 10, Tallinn", null, null, "EE"), null),
            new EInvoiceParty("Demo OÜ", "12345678", "EE123456780", new EInvoiceAddress("Narva mnt 5, 10117 Tallinn", null, null, "EE"), null),
            [new EInvoicePaymentAccount("EE471000001020145685", null, null)],
            [
                new EInvoiceLine("1", "Paper", 2m, "C62", 150.00m, 300.00m, new EInvoiceVatCategory("S", 24m)),
                new EInvoiceLine("2", "Courier", 1m, "C62", 40.00m, 40.00m, new EInvoiceVatCategory("S", 24m)),
            ],
            [new EInvoiceVatBreakdown("S", 24m, 340.00m, 81.60m, null, null)],
            new EInvoiceTotals(340.00m, 0m, 0m, 340.00m, 81.60m, null, 421.60m, 0m, 0m, 421.60m),
            []),
        new EInvoiceSerializeContext(fileId, new DateOnly(2026, 11, 3)));

    /// <summary>The inbound-channels spec's S1: statement LHV-IN-1 of LHV, 5 Nov, 100.00 → 97.50, one line −2.50 F1.</summary>
    private static byte[] S1 => Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-IN-1</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>LHV-IN-1</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>F1</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """);

    private static IModule[] Modules(bool inbox = true) =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(),
        new DocumentsModule(), .. inbox ? [new InboxModule()] : Array.Empty<IModule>(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    private sealed record Started(WebApplication App, HttpClient Client, string Token, PostgresKernel Kernel) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    /// <param name="database">The test's own database.</param>
    /// <param name="blobRoot">The local blob folder.</param>
    /// <param name="wrapBlobs">Wraps the server's blob store on that folder (to damage or fail reads, spec IN93-IN95); null for none.</param>
    private static async Task<Started> StartAsync(string database, string blobRoot, Func<IBlobStore, IBlobStore>? wrapBlobs = null)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={blobRoot}",
                $"--{InboxHandOnService.IntervalKey}=00:00:00.100", $"--{InboxHandOnService.RetryDelayKey}=00:00:00.001",
            ],
            Modules());
        if (wrapBlobs is not null)
        {
            builder.Services.AddSingleton(wrapBlobs(new LocalFolderBlobStore(blobRoot)));
        }

        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest("openid setup.admin inbox.write");
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        return new Started(app, client, token, kernel);
    }

    private static async Task<Guid> UploadAsync(Started host, byte[] file, string name, string declared, string? reason = null)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue(declared);
        content.Add(part, "file", name);

        // An agent's upload gives its own reason (#368, spec PV97).
        if (reason is not null)
        {
            content.Add(new StringContent(reason), "reason");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/files") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {body}");
        return Guid.Parse((string)JsonNode.Parse(body)!["itemId"]!);
    }

    /// <summary>
    /// Waits until every named subscriber's stored position has passed the <c>inbox.item-received</c> of every item, at
    /// most 60 s. Fails naming what is missing.
    /// </summary>
    private static async Task WaitUntilDeliveredAsync(NpgsqlDataSource source, string[] subscribers, Guid[] items)
    {
        var keys = items.Select(i => InboxStreams.Item(Company, i).Key).ToArray();
        var until = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            await using var command = source.CreateCommand(
                """
                SELECT count(*) FROM subscriber_position s
                JOIN event e ON (s.tx_id, s.position) >= (e.tx_id, e.position)
                WHERE s.name = ANY($1) AND e.category = $2 AND e.key = ANY($3) AND e.version = 1
                """);
            command.Parameters.Add(new NpgsqlParameter { Value = subscribers });
            command.Parameters.Add(new NpgsqlParameter { Value = InboxStreams.ItemCategory });
            command.Parameters.Add(new NpgsqlParameter { Value = keys });
            var passed = (long)(await command.ExecuteScalarAsync(Ct))!;
            if (passed == subscribers.Length * keys.Length)
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"After 60 s only {passed} of {subscribers.Length * keys.Length} (subscriber, item) deliveries were past.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>The number of events of a contract in the whole log (the database is the test's own).</summary>
    private static async Task<long> CountAsync(NpgsqlDataSource source, string contractName)
    {
        await using var command = source.CreateCommand("SELECT count(*) FROM event WHERE contract_name = $1");
        command.Parameters.Add(new NpgsqlParameter { Value = contractName });
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<InboxItemState> ItemAsync(PostgresKernel kernel, Guid itemId) =>
        Assert.IsType<InboxItemState>((await kernel.GetStateAsync(Tenant, InboxStreams.Item(Company, itemId), Ct))?.State);

    /// <summary>
    /// What the item's stream holds and who completed it: exactly <c>inbox.item-received</c> then <c>inbox.item-completed</c>
    /// naming <paramref name="record"/>, committed by <paramref name="actor"/> with <paramref name="commandId"/> as
    /// <paramref name="commandName"/>.
    /// </summary>
    private static async Task AssertHandedOnOnceAsync(PostgresKernel kernel, Guid itemId, string record, Actor actor, Guid commandId, string commandName)
    {
        var stream = await kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, itemId), Ct);
        Assert.Equal(["inbox.item-received", "inbox.item-completed"], stream.Select(e => e.ContractName));
        Assert.Equal(new InboxItemCompleted(itemId, record), stream[1].Event);
        Assert.Equal(commandId, stream[1].CommandId);
        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [stream[1].CommandId], Ct));
        Assert.Equal((commandName, actor), (audit.CommandName, audit.Actor));
        var item = await ItemAsync(kernel, itemId);
        Assert.Equal((InboxItemStatus.Done, record), (item.Status, item.Record));
    }

    [Fact]
    public async Task IN92_the_server_hands_on_an_uploaded_e_invoice_and_bank_statement_through_its_subscribers_exactly_once()
    {
        // [SCENARIO] IN92
        var database = await postgres.CreateDatabaseAsync();
        var blobRoot = Path.Combine(Path.GetTempPath(), "newday-inbox-hand-on-" + Guid.NewGuid().ToString("N"));
        await using var source = NpgsqlDataSource.Create(database);
        Guid invoiceItem, statementItem;

        await using (var host = await StartAsync(database, blobRoot))
        {
            Assert.Equal(2, host.App.Services.GetServices<IHostedService>().OfType<InboxHandOnService>().Count());
            await GivenAsync(host.Kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(
                host.Kernel,
                Demo,
                new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
                new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));

            // Nobody runs a worker: the upload only records the items.
            invoiceItem = await UploadAsync(host, D1x, "d1.xml", "application/xml");
            statementItem = await UploadAsync(host, S1, "statement.xml", "application/xml");
            Assert.Equal((InboundKinds.EInvoice, InboundKinds.BankStatement), ((await ItemAsync(host.Kernel, invoiceItem)).Kind, (await ItemAsync(host.Kernel, statementItem)).Kind));

            await WaitUntilDeliveredAsync(source, Subscribers, [invoiceItem, statementItem]);

            // The e-invoice: received by e-invoicing as its inbox actor, the item done and linking to it.
            var inboundId = EInvoiceInboxWorker.InboundId(Tenant, Company, invoiceItem);
            var inboundStream = EInvoicingStreams.Inbound(Company, inboundId);
            var received = Assert.IsType<EInvoiceReceived>(Assert.Single(await host.Kernel.ReadStreamAsync(Tenant, inboundStream, Ct)).Event);
            Assert.Equal((invoiceItem, EInvoiceInboxWorker.ChannelCode, invoiceItem.ToString("D"), "A-1001", 421.60m, (Guid?)VendorV), (received.InboxItemId, received.Channel, received.MessageId, received.Invoice?.Number, received.Invoice?.Totals.Payable, received.VendorId));
            await AssertHandedOnOnceAsync(host.Kernel, invoiceItem, inboundStream.ToString(), EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, invoiceItem), "e-invoice.receive");

            // The statement: a pending proposal by the bank's inbox actor, nothing in the bank books.
            var proposalStream = BankStreams.ImportProposal(Company, statementItem);
            var proposal = Assert.IsType<BankImportProposalState>((await host.Kernel.GetStateAsync(Tenant, proposalStream, Ct))?.State);
            Assert.Equal((statementItem, BankImportStatus.Pending, "LHV", "LHV-IN-1", LhvIban), (proposal.InboxItemId, proposal.Status, Assert.Single(proposal.Statements).BankAccount, proposal.Statements[0].StatementId, proposal.Statements[0].Iban));
            await AssertHandedOnOnceAsync(host.Kernel, statementItem, proposalStream.ToString(), BankInboxWorker.Actor, BankInboxWorker.ProposeCommandId(Tenant, Company, statementItem), "bank-import.propose");

            // Each subscriber handed on only its own kind, once.
            Assert.Equal((1L, 1L, 2L, 0L), (await CountAsync(source, "e-invoice.received"), await CountAsync(source, "bank.import-proposed"), await CountAsync(source, "inbox.item-completed"), await CountAsync(source, "bank.statement-imported")));
        }

        // Every event is delivered again (as after a crash before the positions were stored): a new server on the same
        // database, with both subscribers' positions gone, so they start at the beginning of the log.
        await using (var forget = source.CreateCommand("DELETE FROM subscriber_position WHERE name = ANY($1)"))
        {
            forget.Parameters.Add(new NpgsqlParameter { Value = Subscribers });
            Assert.Equal(2, await forget.ExecuteNonQueryAsync(Ct));
        }

        await using (var again = await StartAsync(database, blobRoot))
        {
            await WaitUntilDeliveredAsync(source, Subscribers, [invoiceItem, statementItem]);

            Assert.Equal((1L, 1L, 2L, 0L), (await CountAsync(source, "e-invoice.received"), await CountAsync(source, "bank.import-proposed"), await CountAsync(source, "inbox.item-completed"), await CountAsync(source, "bank.statement-imported")));
            Assert.Equal(2, (await again.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, invoiceItem), Ct)).Count);
            Assert.Equal(2, (await again.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, statementItem), Ct)).Count);
        }
    }

    [Fact]
    public async Task IN92_without_the_inbox_module_no_hand_on_subscriber_runs_and_with_it_one_per_target_module()
    {
        // [SCENARIO] IN92, the condition: the subscribers come with the inbox module. Built against a database nobody
        // listens on and never started, so no Docker is needed for this part.
        const string noDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2";

        async Task<int> HandOnServicesAsync(bool inbox)
        {
            var builder = NewDayHost.CreateBuilder(
                ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={noDatabase}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-hand-on-hook-" + Guid.NewGuid().ToString("N"))}"],
                Modules(inbox));
            await using var app = builder.Build();
            return app.Services.GetServices<IHostedService>().OfType<InboxHandOnService>().Count();
        }

        Assert.Equal(0, await HandOnServicesAsync(inbox: false));
        Assert.Equal(2, await HandOnServicesAsync(inbox: true));
    }

    // ---- Spec §4 (review of #334): failures on the server's subscriber ---------------------------------------------

    private static async Task SeedVendorAndBankAsync(Started host)
    {
        await GivenAsync(host.Kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            host.Kernel,
            Demo,
            new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
            new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));
    }

    private static string NewBlobRoot() => Path.Combine(Path.GetTempPath(), "newday-inbox-hand-on-" + Guid.NewGuid().ToString("N"));

    private static string Sha(byte[] content) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));

    private static string InboundRecord(Guid itemId) => EInvoicingStreams.Inbound(Company, EInvoiceInboxWorker.InboundId(Tenant, Company, itemId)).ToString();

    /// <summary>The item's refusal: exactly <c>inbox.item-received</c> then <c>inbox.hand-on-refused</c> by the e-invoice worker with its derived id.</summary>
    private static async Task<InboxHandOnRefused> AssertRefusedOnceAsync(PostgresKernel kernel, Guid itemId)
    {
        var stream = await kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, itemId), Ct);
        Assert.Equal(["inbox.item-received", "inbox.hand-on-refused"], stream.Select(e => e.ContractName));
        Assert.Equal(InboxIds.HandOnRefusalCommandId(Tenant, Company, itemId), stream[1].CommandId);
        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [stream[1].CommandId], Ct));
        Assert.Equal(("inbox.record-hand-on-refusal", EInvoiceInboxWorker.Actor), (audit.CommandName, audit.Actor));
        var refused = Assert.IsType<InboxHandOnRefused>(stream[1].Event);
        Assert.Equal((itemId, "e-invoice.receive"), (refused.ItemId, refused.Target));
        var item = await ItemAsync(kernel, itemId);
        Assert.Equal(InboxItemStatus.New, item.Status);
        Assert.NotNull(item.HandOnRefusal);
        return refused;
    }

    [Fact]
    public async Task IN93_the_subscriber_records_damaged_content_as_a_refusal_on_the_first_attempt()
    {
        // [SCENARIO] IN93 on the server: the stored bytes come back changed; no retry.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        UnreliableBlobStore? store = null;
        await using var host = await StartAsync(database, NewBlobRoot(), inner => store = new UnreliableBlobStore(inner, Sha(D1x), failures: 0, damage: true));
        await SeedVendorAndBankAsync(host);

        var item = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [item]);

        var refused = await AssertRefusedOnceAsync(host.Kernel, item);
        Assert.Equal(("inbox.content-damaged", "contentSha256"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));
        Assert.Equal(1, store!.Reads);
        Assert.Equal(0L, await CountAsync(source, "e-invoice.received"));
    }

    [Fact]
    public async Task IN94_the_subscriber_retries_a_content_store_that_fails_three_times_and_hands_the_item_on_once()
    {
        // [SCENARIO] IN94 on the server: three failed reads, then the bytes.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        UnreliableBlobStore? store = null;
        await using var host = await StartAsync(database, NewBlobRoot(), inner => store = new UnreliableBlobStore(inner, Sha(D1x), failures: 3));
        await SeedVendorAndBankAsync(host);

        var item = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [item]);

        await AssertHandedOnOnceAsync(host.Kernel, item, InboundRecord(item), EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, item), "e-invoice.receive");
        Assert.Equal(4, store!.Reads);
        Assert.Equal((1L, 0L), (await CountAsync(source, "e-invoice.received"), await CountAsync(source, "inbox.hand-on-refused")));
    }

    [Fact]
    public async Task IN95_after_ten_failed_attempts_the_subscriber_records_hand_on_failed_on_the_item_and_moves_on()
    {
        // [SCENARIO] IN95: every read of D1x fails; A-1002, uploaded after it, is handed on once the subscriber moved on.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        UnreliableBlobStore? store = null;
        await using var host = await StartAsync(database, NewBlobRoot(), inner => store = new UnreliableBlobStore(inner, Sha(D1x), failures: int.MaxValue));
        await SeedVendorAndBankAsync(host);

        var failing = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        var next = await UploadAsync(host, D2, "d2.xml", "application/xml");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [failing, next]);

        var refused = await AssertRefusedOnceAsync(host.Kernel, failing);
        var error = Assert.Single(refused.Errors);
        Assert.Equal(("inbox.hand-on-failed", (string?)null), (error.Code, error.Field));
        Assert.Equal(InboxHandOnService.MaxAttempts, store!.Reads);
        Assert.Equal("inbox.hand-on-failed", (await ItemAsync(host.Kernel, failing)).HandOnRefusal!.Errors.Single().Code);
        await AssertHandedOnOnceAsync(host.Kernel, next, InboundRecord(next), EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, next), "e-invoice.receive");
        Assert.Equal(1L, await CountAsync(source, "e-invoice.received"));
    }

    [Fact]
    public async Task IN95_when_recording_the_failure_is_refused_too_the_subscriber_only_logs_and_moves_on()
    {
        // [SCENARIO] IN95, the last sentence: a person dismisses D1x while its last attempt is failing, so recording
        // hand-on-failed is refused (the item is no longer new); the subscriber still moves on to A-1002.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        UnreliableBlobStore? store = null;
        await using var host = await StartAsync(
            database,
            NewBlobRoot(),
            inner => store = new UnreliableBlobStore(inner, Sha(D1x), failures: int.MaxValue, holdAt: InboxHandOnService.MaxAttempts));
        await SeedVendorAndBankAsync(host);

        var failing = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        await store!.Held.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var person = new CommandContext(Tenant, Company, new Actor("test-user", ActorKind.Person), SignedInAt: DateTimeOffset.UtcNow);
        var dismissed = await host.Kernel.ExecuteAsync(person, CommandPlan.Of(new DismissInboxItem(Guid.NewGuid(), failing, "entered by hand")), Ct);
        Assert.True(dismissed.Committed, KernelJson.Canonical(dismissed.Errors));
        store.Release.SetResult();
        var next = await UploadAsync(host, D2, "d2.xml", "application/xml");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [failing, next]);

        var stream = await host.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, failing), Ct);
        Assert.Equal(["inbox.item-received", "inbox.item-dismissed"], stream.Select(e => e.ContractName));
        Assert.Equal(InboxHandOnService.MaxAttempts, store.Reads);
        await AssertHandedOnOnceAsync(host.Kernel, next, InboundRecord(next), EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, next), "e-invoice.receive");
    }

    // ---- IN106, IN107 (orchestrator decisions, review of #334) -----------------------------------------------------

    [Fact]
    public async Task IN106_a_person_completing_and_reopening_an_item_while_the_subscriber_reads_it_gets_nothing_handed_on()
    {
        // [SCENARIO] IN106 on the server: the subscriber's worker has read the item (new, never completed) and holds in
        // its first read of the bytes; a person completes the item by hand and reopens it; the worker's
        // e-invoice.receive is refused inbox.item-not-new by its handler and nothing is recorded. A-1002, uploaded
        // after the person acted, shows the subscriber has passed the item's later events too.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        UnreliableBlobStore? store = null;
        await using var host = await StartAsync(database, NewBlobRoot(), inner => store = new UnreliableBlobStore(inner, Sha(D1x), failures: 0, holdAt: 1));
        await SeedVendorAndBankAsync(host);

        var item = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        await store!.Held.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        var person = new CommandContext(Tenant, Company, new Actor("test-user", ActorKind.Person), SignedInAt: DateTimeOffset.UtcNow);
        foreach (Command command in new Command[] { new CompleteInboxItem(Guid.NewGuid(), item), new ReopenInboxItem(Guid.NewGuid(), item, "entering it by hand") })
        {
            var result = await host.Kernel.ExecuteAsync(person, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        store.Release.SetResult();
        var next = await UploadAsync(host, D2, "d2.xml", "application/xml");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [item, next]);

        var stream = await host.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, item), Ct);
        Assert.Equal(["inbox.item-received", "inbox.item-completed", "inbox.item-reopened"], stream.Select(e => e.ContractName));
        var state = await ItemAsync(host.Kernel, item);
        Assert.Equal((InboxItemStatus.New, (string?)null, (InboxHandOnRefusal?)null), (state.Status, state.Record, state.HandOnRefusal));
        Assert.Empty(await host.Kernel.ReadStreamAsync(Tenant, EInvoicingStreams.Inbound(Company, EInvoiceInboxWorker.InboundId(Tenant, Company, item)), Ct));
        Assert.Equal(1, store.Reads);
        await AssertHandedOnOnceAsync(host.Kernel, next, InboundRecord(next), EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommandId(Tenant, Company, next), "e-invoice.receive");
        Assert.Equal((1L, 0L), (await CountAsync(source, "e-invoice.received"), await CountAsync(source, "inbox.hand-on-refused")));
    }

    [Fact]
    public async Task IN107_an_e_invoice_uploaded_by_an_agent_is_received_without_a_vendor_and_one_uploaded_by_a_person_with_one()
    {
        // [SCENARIO] IN107 on the server: POST /files runs inbox.receive as the caller, so the item records the caller's
        // kind; only the person's upload counts as an authenticated sender.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using var host = await StartAsync(database, NewBlobRoot());
        await SeedVendorAndBankAsync(host);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.McpRequest("openid inbox.write");
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: "accept");
        var agentToken = (await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();

        var byPerson = await UploadAsync(host, D1x, "d1.xml", "application/xml");
        var byAgent = await UploadAsync(host with { Token = agentToken }, D2, "d2.xml", "application/xml", reason: "E-invoice the supplier sent to the accountant");
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [byPerson, byAgent]);

        var personItem = await ItemAsync(host.Kernel, byPerson);
        var agentItem = await ItemAsync(host.Kernel, byAgent);
        Assert.Equal((ActorKind?)ActorKind.Person, personItem.Provenance.ReceivedByKind);
        Assert.Equal((ActorKind?)ActorKind.Agent, agentItem.Provenance.ReceivedByKind);

        var fromPerson = await ReceivedAsync(host.Kernel, byPerson);
        Assert.Equal((Guid?)VendorV, fromPerson.VendorId);
        Assert.Empty(fromPerson.Problems);

        var fromAgent = await ReceivedAsync(host.Kernel, byAgent);
        Assert.Null(fromAgent.VendorId);
        Assert.Equal("e-invoice.sender-not-authenticated", Assert.Single(fromAgent.Problems).Code);
        Assert.Equal((InboxItemStatus.Done, InboxItemStatus.Done), ((await ItemAsync(host.Kernel, byPerson)).Status, (await ItemAsync(host.Kernel, byAgent)).Status));
    }

    [Fact]
    public async Task MP33_an_agents_upload_inbox_file_is_received_as_IN107_and_the_same_bytes_again_are_the_routes_duplicate_answer()
    {
        // [SCENARIO] docs/specs/mcp-parity.md MP33 (#578 increment 3): the tool runs POST /files's own handler, so the
        // item records the agent's kind and, as IN107, gets no vendor and the sender-not-authenticated problem. The file is
        // D2 (an e-invoice of vendor V), so IN107's effect shows. The second call is the route's 200 duplicate answer.
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using var host = await StartAsync(database, NewBlobRoot());
        await SeedVendorAndBankAsync(host);
        var browser = new TestBrowser(host.Client);
        var request = IdentityTestHost.McpRequest("openid inbox.write");
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: "accept");
        var agentToken = (await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        await using var mcp = await McpUploadKit.ConnectAsync(host.App, agentToken, DemoId);
        var file = D2;
        var arguments = new JsonObject { ["fileName"] = "d2.xml", ["content"] = Convert.ToBase64String(file), ["reason"] = "E-invoice the supplier sent to the accountant" };

        var first = McpUploadKit.Answered(await McpUploadKit.CallAsync(mcp, "upload_inbox_file", arguments), "upload_inbox_file");

        Assert.Equal((Sha(file), (long?)file.Length, (bool?)false), ((string?)first["contentSha256"], (long?)first["length"], (bool?)first["duplicate"]));
        var itemId = Guid.Parse((string)first["itemId"]!);
        await WaitUntilDeliveredAsync(source, [EInvoiceSubscriber], [itemId]);
        var item = await ItemAsync(host.Kernel, itemId);
        Assert.Equal((InboundChannel.Upload, (ActorKind?)ActorKind.Agent), (item.Provenance.Channel, item.Provenance.ReceivedByKind));
        var received = await ReceivedAsync(host.Kernel, itemId);
        Assert.Null(received.VendorId);
        Assert.Equal("e-invoice.sender-not-authenticated", Assert.Single(received.Problems).Code);

        var again = McpUploadKit.Answered(await McpUploadKit.CallAsync(mcp, "upload_inbox_file", arguments), "upload_inbox_file again");

        Assert.Equal((itemId.ToString("D"), (bool?)true), ((string?)again["itemId"], (bool?)again["duplicate"]));
        Assert.Single(await host.Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, itemId), Ct), e => e.ContractName == "inbox.item-received");
    }

    private static async Task<EInvoiceReceived> ReceivedAsync(PostgresKernel kernel, Guid itemId) =>
        Assert.IsType<EInvoiceReceived>(Assert.Single(await kernel.ReadStreamAsync(Tenant, EInvoicingStreams.Inbound(Company, EInvoiceInboxWorker.InboundId(Tenant, Company, itemId)), Ct)).Event);

    /// <summary>
    /// The server's blob store with one content made unreliable (spec IN93-IN95): the first <c>failures</c> reads of it
    /// throw an I/O error (the store is unavailable), and with <c>damage</c> the reads after them give its bytes changed.
    /// The read numbered <c>holdAt</c> signals <see cref="Held"/> and waits for <see cref="Release"/> before going on.
    /// Counts the reads of that content.
    /// </summary>
    private sealed class UnreliableBlobStore(IBlobStore inner, string sha256, int failures, bool damage = false, int holdAt = 0) : IBlobStore
    {
        private int _reads;

        public int Reads => _reads;

        public TaskCompletionSource Held { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

        public async Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
        {
            if (await inner.OpenReadAsync(key, cancellationToken) is not { } stream)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            await using (stream)
            {
                await stream.CopyToAsync(buffer, cancellationToken);
            }

            var bytes = buffer.ToArray();
            if (Sha(bytes) != sha256)
            {
                return new MemoryStream(bytes);
            }

            var read = Interlocked.Increment(ref _reads);
            if (read == holdAt)
            {
                Held.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
            }

            if (read <= failures)
            {
                throw new IOException("The content store is unavailable.");
            }

            if (damage)
            {
                bytes[0] ^= 0x20;
            }

            return new MemoryStream(bytes);
        }

        public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

        public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
    }
}
