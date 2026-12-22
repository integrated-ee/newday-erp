using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;
using CreateCustomer = NewDay.Modules.Sales.CreateCustomer;
using PostSalesInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md section 5 (#699) on the real host and the PostgreSQL kernel (needs Docker; each test
/// its own database): the workers that start on their own leave an archived company out (CA42 the e-invoice poll with its
/// delivery-status refresh, the mailbox poll and the inbox address pass; CA43 the inventory cycle pass), start-up indexes
/// still reach it (CA45, the number-series index), and a role can still be given for it (CA32). Company A is archived
/// with <c>company.archive</c> by a person before the worker runs; B is active. The set-ups are those of
/// <c>EInvoiceStatusRefreshHostTests</c>, <c>MailboxAddressTests</c> IN53, <c>CycleSettlementHostTests</c> E61 and
/// <c>NumberingHostTests</c> RDN76.
/// </summary>
public sealed class CompanyArchiveWorkerHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static CommandContext PersonIn(TenantId tenant, CompanyId company, string reason = "Trial copy") =>
        new(tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(reason));

    private static async Task ArchiveAsync(PostgresKernel kernel, TenantId tenant, CompanyId company)
    {
        var result = await kernel.ExecuteAsync(PersonIn(tenant, company), CommandPlan.Of(new ArchiveCompany(Guid.NewGuid())), Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup: company.archive must commit; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>The companies the log entries after <paramref name="from"/> were committed in, by their audit records.</summary>
    private static async Task<(CompanyId Company, Actor Actor, string Command)[]> CommittedAfterAsync(PostgresKernel kernel, TenantId tenant, int from)
    {
        var log = await kernel.ReadLogAsync(Ct);
        var ids = log.Skip(from).Select(e => e.CommandId).Distinct().ToArray();
        var audits = ids.Length == 0 ? [] : await kernel.FindAuditAsync(tenant, ids, Ct);
        return [.. audits.Select(a => (a.Company, a.Actor, a.CommandName))];
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> done)
    {
        var deadline = DateTimeOffset.UtcNow + Patience;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await done())
            {
                return true;
            }

            await Task.Delay(250, Ct);
        }

        return await done();
    }

    // ---- CA42 ---------------------------------------------------------------------------------------------------------

    /// <summary>Sets the company up as <c>EInvoiceStatusRefreshHostTests</c> does: receiving e-invoices, SI-1 sent (msg-{index}).</summary>
    private static async Task ReceivingCompanyAsync(PostgresKernel kernel, CompanyId company, int index)
    {
        // The account e-arve pays to: without one e-invoice.send is refused (e-invoice-channel-seams decision 30, E-ARVE-02).
        const string iban = "EE382200221020145685";
        var person = PersonIn(Tenant, company, "Test setup");
        var system = new CommandContext(Tenant, company, EInvoiceOutboundWorker.Actor);
        var customer = Guid.NewGuid();
        var regNo = (30000000 + index).ToString(CultureInfo.InvariantCulture);
        foreach (var (context, command) in new (CommandContext, Command)[]
        {
            (person, new CreateCompany(Guid.NewGuid(), company.Value, "Company " + index.ToString(CultureInfo.InvariantCulture), regNo, "EUR", "EE", new DateOnly(2026, 1, 1))),
            (person, new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode)),
            (person, new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et)),
            (person with { SignedInAt = DateTimeOffset.UtcNow }, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV Pank", iban, EstonianAccounts.Bank, null, "LHVBEE22")),
            (person with { SignedInAt = DateTimeOffset.UtcNow }, new SetCompanyDetails(Guid.NewGuid(), "Company " + index.ToString(CultureInfo.InvariantCulture), regNo, "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), "arved@demo.ee", "+372 600 0000", "demo.ee", [iban])),
            (person, new CreateCustomer(Guid.NewGuid(), customer, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic)),
            (person, new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false, Receive: true)),
            (person, new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)])),
            (person, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1", null)),
            (system, new RecordEInvoiceSent(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1", 1, new string('b', 64), 10, "SI-1.xml", "msg-" + index.ToString(CultureInfo.InvariantCulture))),
        })
        {
            var given = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }
    }

    [Fact]
    public async Task CA42_the_e_invoice_poll_its_status_refresh_the_mailbox_poll_and_the_address_pass_leave_archived_A_out()
    {
        var database = await postgres.CreateDatabaseAsync();
        var (a, b) = (new CompanyId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()));
        int logBefore;
        await using (var kernel = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct))
        {
            await ReceivingCompanyAsync(kernel, a, 0);
            await ReceivingCompanyAsync(kernel, b, 1);
            await ArchiveAsync(kernel, Tenant, a);
            logBefore = (await kernel.ReadLogAsync(Ct)).Count;
        }

        var channel = new RecordingChannel(EstonianOperator.ChannelCode);
        var mail = new RecordingMailProvider();
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                $"--{EInvoicingServer.PollIntervalKey}=00:00:01",
                $"--{InboxServer.PollIntervalKey}=00:00:05",
                $"--{FinanceServer.CheckIntervalKey}=00:00:00",
            ],
            global::NewDay.Server.Distribution.Modules());
        builder.Services.AddSingleton<IEInvoiceChannel>(channel);
        builder.Services.AddSingleton<IInboundMailProvider>(mail);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var host = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

        var bAddress = (string?)null;
        var reached = await WaitUntilAsync(async () =>
        {
            bAddress ??= (await InboxMailboxes.AllAsync(host, Tenant, Ct)).SingleOrDefault(m => m.Company == b.Value)?.Address;
            return channel.Fetched.ContainsKey(b) && channel.Asked.ContainsKey(b) && bAddress is not null && mail.Asked.ContainsKey(bAddress);
        });
        Assert.True(reached, $"B must be polled, refreshed, given an address and read; polled {channel.Fetched.ContainsKey(b)}, asked {channel.Asked.ContainsKey(b)}, address {bAddress}, read {bAddress is not null && mail.Asked.ContainsKey(bAddress)}.");

        // Another cycle of each loop, so a worker that reached A after B would have done so.
        await Task.Delay(TimeSpan.FromSeconds(7), Ct);

        Assert.False(channel.Fetched.ContainsKey(a), "The e-invoice poll must not ask the operator for archived A's inbox.");
        Assert.False(channel.Asked.ContainsKey(a), "The delivery-status refresh must not ask the operator about archived A's invoices.");
        Assert.DoesNotContain(await InboxMailboxes.AllAsync(host, Tenant, Ct), m => m.Company == a.Value);
        Assert.Equal([bAddress!], mail.Asked.Keys.ToArray());
        Assert.DoesNotContain(await CommittedAfterAsync(host, Tenant, logBefore), c => c.Company == a);
    }

    /// <summary>The operator: records which companies were polled and asked; nothing to receive, every status "delivered".</summary>
    private sealed class RecordingChannel(string code) : IEInvoiceChannel
    {
        public string Code => code;

        public ConcurrentDictionary<CompanyId, int> Asked { get; } = new();

        public ConcurrentDictionary<CompanyId, int> Fetched { get; } = new();

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            Asked.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<EInvoiceDeliveryReport?>(new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null));
        }

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            Fetched.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
        }

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult(EInvoiceSendResult.Ok("unexpected", alreadySent: true));

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>The mailbox: records every address it is asked to read; no mail waits.</summary>
    private sealed class RecordingMailProvider : IInboundMailProvider
    {
        public ConcurrentDictionary<string, int> Asked { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<InboundMail>> FetchAsync(string address, CancellationToken cancellationToken = default)
        {
            Asked.AddOrUpdate(address, 1, (_, n) => n + 1);
            return Task.FromResult<IReadOnlyList<InboundMail>>([]);
        }

        public Task AcknowledgeAsync(string address, string providerId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // ---- CA43, the inventory cycle pass -------------------------------------------------------------------------------

    /// <summary>
    /// The commands the spec lets commit in archived A once the host runs: the costing worker answering A's receipt that was
    /// committed before the archive (CA46, decision 3), and the start-up work that runs in every company (CA45). The check
    /// reads the event log, so it sees only commits that emit events: the costing worker's are seen; the index's emits no
    /// event today, so its entry is there because CA45 allows it, not because the check observes it.
    /// </summary>
    private static readonly (string Actor, string Command)[] AllowedInArchivedA =
    [
        (CostingWorker.Actor.Id, "cost.adjust"),
        (NumberSeriesIndexActor, "number-series.index-prefixes"),
    ];

    [Fact]
    public async Task CA43_the_inventory_cycle_pass_settles_B_and_neither_asks_for_nor_commits_anything_in_archived_A()
    {
        // A, B and C each get a receipt nobody has costed yet; A is archived. All of it before the host starts, so no pass of
        // the host can ever have read A as active (decision 3's race is out of the picture). C is archived later, while the
        // host runs.
        var database = await postgres.CreateDatabaseAsync();
        var tenant = new TenantId(Guid.NewGuid());
        var (a, b, c) = (new CompanyId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()));
        int logBefore;
        await using (var bare = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct))
        {
            foreach (var company in new[] { a, b, c })
            {
                foreach (var command in new Command[]
                {
                    new CreateCompany(Guid.NewGuid(), company.Value, "Company", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1), TimeZone: "Europe/Tallinn"),
                    new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
                    new CreateItem(Guid.NewGuid(), "FILTER", "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Average),
                    new CreateLocation(Guid.NewGuid(), "SHOP", "Shop"),
                    new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 12, 2), "SHOP", [new StockReceiptLine("FILTER", 10m, 2.00m)]),
                })
                {
                    var result = await bare.ExecuteAsync(PersonIn(tenant, company, "Test setup"), CommandPlan.Of(command), Ct);
                    Assert.True(result.Committed, string.Join("; ", result.Errors.Select(e => e.Code)));
                }
            }

            await ArchiveAsync(bare, tenant, a);
            logBefore = (await bare.ReadLogAsync(Ct)).Count;
        }

        var plans = new RecordingCyclePlans { Companies = [a, b, c] };
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                "--Costing:PollInterval=00:00:00.100",
                "--Costing:CyclePassInterval=00:00:00.200",
            ],
            [.. global::NewDay.Server.Distribution.Modules(), plans]);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

        // The pass knows the companies whose movements the costing worker has handled. The worker takes the log in order and
        // may cost a company's receipt before it handles the receipt itself (when it meets the company's period events), so
        // a company's cost.adjust proves only that the companies before it in the log are met. A's receipt comes before B's:
        // once A (CA46) and B are costed, the worker has met A. C comes last, so it gets its own wait further down.
        bool CostedBy((CompanyId Company, Actor Actor, string Command) e, CompanyId company) =>
            e.Company == company && e.Actor == CostingWorker.Actor && e.Command == "cost.adjust";
        var costed = await WaitUntilAsync(async () =>
        {
            var after = await CommittedAfterAsync(kernel, tenant, logBefore);
            return after.Any(e => CostedBy(e, a)) && after.Any(e => CostedBy(e, b));
        });
        Assert.True(costed, "The costing worker must cost the receipts of archived A (CA46) and of B after the host starts.");

        // Each pass asks B exactly once, and passes run one after another. Waits until B has been asked `more` times more.
        async Task PassesAsync(int more, string why)
        {
            var from = plans.Asked.GetValueOrDefault(b);
            Assert.True(
                await WaitUntilAsync(() => Task.FromResult(plans.Asked.GetValueOrDefault(b) >= from + more)),
                $"{why}: B must be asked {more} more times; asked {plans.Asked.GetValueOrDefault(b)} times (from {from}).");
        }

        // The first ask may come from a pass that began before the worker met A; the second from a pass that began with A in
        // its list but may still be busy (A's id may sort after B's); the third from a pass that starts only after that pass
        // has finished.
        await PassesAsync(3, "A whole pass with A in its list");

        Assert.Contains((b, CostingWorker.Actor), plans.Sent);
        Assert.DoesNotContain(a, plans.Asked.Keys);
        Assert.DoesNotContain(plans.Sent, s => s.Company == a);
        var inA = (await CommittedAfterAsync(kernel, tenant, logBefore)).Where(e => e.Company == a).ToArray();
        Assert.DoesNotContain(inA, e => e.Command == "cost.settle-cycle");
        Assert.All(inA, e => Assert.Contains((e.Actor.Id, e.Command), AllowedInArchivedA));

        // C, archived while the host runs: the pass must not have looked at the archive once and kept the answer. Being asked
        // and settled is the proof that the pass has C in its list and has acted on it.
        int SentFor(CompanyId company) => plans.Sent.Count(s => s.Company == company);
        Assert.True(
            await WaitUntilAsync(() => Task.FromResult(plans.Asked.GetValueOrDefault(c) > 0 && SentFor(c) > 0)),
            $"While C is active the pass must ask C and settle it; asked {plans.Asked.GetValueOrDefault(c)}, sent {SentFor(c)}.");
        await ArchiveAsync(kernel, tenant, c);

        // A pass already under way may still ask C once (decision 3). The second ask of B from here comes from a pass that
        // began after the archive, so every pass that began before it has ended.
        await PassesAsync(2, "Passes under way at C's archive drain");
        var (askedForC, sentForC) = (plans.Asked.GetValueOrDefault(c), SentFor(c));

        // The second ask of B from here comes from a pass that starts after the first has finished: one whole pass that began
        // after the baseline, with C archived.
        await PassesAsync(2, "A whole pass after C's archive");
        Assert.Equal((askedForC, sentForC), (plans.Asked.GetValueOrDefault(c), SentFor(c)));
    }

    /// <summary>Answers each listed company's cycle plans with one plan; records each company asked and each settlement sent.</summary>
    private sealed class RecordingCyclePlans : IModule, IChainedProvider<CyclePlanRequest, IReadOnlyList<CyclePlan>>, ICommandValidator<SettleCostCycle>
    {
        private const string Key = "ARCHIVE-CYCLE";

        public required CompanyId[] Companies { get; init; }

        public ConcurrentDictionary<CompanyId, int> Asked { get; } = new();

        public ConcurrentQueue<(CompanyId Company, Actor Actor)> Sent { get; } = new();

        public string Name => "test-archive-cycle-plans";

        public void Register(IModuleBuilder builder) => builder
            .Provide(InventorySlots.CyclePlans, this)
            .Validate<SettleCostCycle>(this);

        public IReadOnlyList<CyclePlan> Provide(CyclePlanRequest request, IReadOnlyList<CyclePlan> previous, IReadContext reads)
        {
            if (!Companies.Contains(request.Company))
            {
                return previous;
            }

            Asked.AddOrUpdate(request.Company, 1, (_, n) => n + 1);
            return [.. previous, new CyclePlan(Key, new DateOnly(2026, 12, 1), null, "archive-test", null)];
        }

        public IEnumerable<TypedError> Validate(SettleCostCycle command, IReadContext reads)
        {
            if (command.CycleKey == Key)
            {
                Sent.Enqueue((reads.Context.Company, reads.Context.Actor));
            }

            return [];
        }
    }

    // ---- CA45, the number-series index at start-up ----------------------------------------------------------------------

    private static StreamId PrefixesOf(Guid company) => StreamId.For("number-series.prefixes", new CompanyId(company).ToString());

    private static async Task<bool> IndexedAsync(PostgresKernel kernel, Guid company)
    {
        var row = await kernel.GetStateAsync(Tenant, PrefixesOf(company), Ct);
        var record = row?.State is { } state ? JsonNode.Parse(KernelJson.Canonical(state)) : null;
        return record?["indexed"]?.GetValue<bool>() == true;
    }

    [Fact]
    public async Task CA45_at_start_up_the_number_series_index_reaches_archived_A_as_it_reaches_B_and_changes_nothing_else_in_A()
    {
        var database = await postgres.CreateDatabaseAsync();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        int logBefore;
        int journalBefore;
        await using (var bare = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct))
        {
            await GivenAsync(bare, a, CompanyPlan(a, "Alfa OÜ", "14000011"));
            await GivenAsync(bare, b, CompanyPlan(b, "Beta OÜ", "14000012"));
            Assert.False(await IndexedAsync(bare, a));
            Assert.False(await IndexedAsync(bare, b));
            await ArchiveAsync(bare, Tenant, new CompanyId(a));
            logBefore = (await bare.ReadLogAsync(Ct)).Count;
            journalBefore = (await bare.ReadJournalAsync(Ct)).Count;
        }

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(database, modules: global::NewDay.Server.Distribution.Modules(), settings: [FinanceServer.CheckIntervalKey + "=00:00:00"]);
        var kernel = KernelOf(host);

        Assert.True(await WaitUntilAsync(async () => await IndexedAsync(kernel, a) && await IndexedAsync(kernel, b)), "Both companies must be indexed at start-up, archived A as well.");
        Assert.Equal(journalBefore, (await kernel.ReadJournalAsync(Ct)).Count);
        Assert.All(
            (await CommittedAfterAsync(kernel, Tenant, logBefore)).Where(c => c.Company == new CompanyId(a)),
            c => Assert.Equal(NumberSeriesIndexActor, c.Actor.Id));
    }

    private const string NumberSeriesIndexActor = "number-series.index";

    // ---- CA32 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CA32_a_role_can_be_given_for_an_archived_company_and_its_holder_finds_it_in_the_list_with_archived_companies()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        var kernel = KernelOf(host);
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        await GivenAsync(kernel, a, CompanyPlan(a, "Alfa OÜ", "14000021"));
        await GivenAsync(kernel, b, CompanyPlan(b, "Beta OÜ", "14000022"));
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin identity.admin")).RequireAccessToken();
        await PostCommandAsync(host, admin, "company.archive", Because(new JsonObject { ["commandId"] = Guid.NewGuid() }, "Trial copy"), a.ToString("D"));

        // The picker of a role's companies is the web's, filled from GET /companies?includeArchived=true (the role field is a
        // list of company ids with no options of its own); what the server decides is that the role may name A.
        var listed = Column(await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", admin), "id");
        Assert.Contains(a.ToString("D"), listed);
        var assigned = await PostCommandAsync(host, admin, "identity.assign-role", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["personId"] = DevTenant.AccountantPersonId,
            ["role"] = "Accountant",
            ["companies"] = new JsonArray(a.ToString("D")),
        });

        Assert.True(assigned.Committed && assigned.Succeeded);
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        var rows = Arr(await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", accountant)).Select(Obj).ToArray();
        var row = Assert.Single(rows);
        Assert.Equal((a.ToString("D"), true), (Str(row["id"]), row["archived"] is JsonValue v && v.TryGetValue<bool>(out var archived) && archived));
    }
}
