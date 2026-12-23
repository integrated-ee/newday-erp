using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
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
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.TaxReturns;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;

namespace NewDay.Host.Tests;

public sealed partial class WorkerLeaseLossTests
{
    /// <summary>The names of the leases, which are the names of the subscribers.</summary>
    private static class Workers
    {
        public const string Costing = "inventory.costing";
        public const string Production = "manufacturing.costing";
        public const string SeriesIndex = "number-series.index";
        public const string Render = "documents.render";
        public const string Email = "documents.email";
        public const string BankInbox = "bank.inbox";
        public const string EInvoiceInbox = "e-invoicing.inbox";
        public const string TaxFiling = "tax-returns.filing";

        /// <summary>The workers of #906.</summary>
        public static readonly string[] Names = [Costing, Production, SeriesIndex, Render, Email, BankInbox, EInvoiceInbox, TaxFiling];

        /// <summary>Those and the e-invoicing worker (ES29l), in ordinal order.</summary>
        public static readonly string[] WithLease = [.. Names.Append("e-invoicing.send").Order(StringComparer.Ordinal)];
    }

    /// <summary>A clock the test moves; timers run in real time.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// What the workers of one server did: every call at the outside (PDF renderer, mail server, tax authority), and every command
    /// of a batch as it reaches a validator, before anything is decided or committed.
    /// </summary>
    private sealed class Fakes : IModule, IPdfRenderer, IEmailTransport, ITaxFilingChannel,
        ICommandValidator<AdjustCost>, ICommandValidator<AdjustProductionCost>, ICommandValidator<IndexNumberSeriesPrefixes>,
        ICommandValidator<ReceiveEInvoice>, ICommandValidator<ProposeBankImport>, ICommandValidator<SettleCostCycle>,
        IChainedProvider<CyclePlanRequest, IReadOnlyList<CyclePlan>>
    {
        public const string Cycle = "cycle";

        private readonly ConcurrentQueue<(string Worker, string Unit)> _steps = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _held = new();
        private int _accepted;

        /// <summary>The mail server puts every message off (451).</summary>
        public volatile bool DeferMail;

        /// <summary>There is always one cost cycle to settle.</summary>
        public volatile bool CyclePlans;

        /// <summary>How many messages the mail server took.</summary>
        public int Accepted => Volatile.Read(ref _accepted);

        public string Name => "test-worker-fakes";

        string ITaxFilingChannel.Code => KmdReturn.ChannelCode;

        public int Count(string worker) => _steps.Count(s => s.Worker == worker);

        /// <summary>The units a worker's calls were for, one entry per call.</summary>
        public string[] Units(string worker) => [.. _steps.Where(s => s.Worker == worker).Select(s => s.Unit)];

        /// <summary>From now on this worker's calls get their answer only when the result is set, whatever is cancelled meanwhile: they were made.</summary>
        public TaskCompletionSource Hold(string worker) => _held[worker] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Register(IModuleBuilder builder) => builder
            .Validate<AdjustCost>(this)
            .Validate<AdjustProductionCost>(this)
            .Validate<IndexNumberSeriesPrefixes>(this)
            .Validate<ReceiveEInvoice>(this)
            .Validate<ProposeBankImport>(this)
            .Validate<SettleCostCycle>(this)
            .Provide(InventorySlots.CyclePlans, this);

        public IEnumerable<TypedError> Validate(AdjustCost command, IReadContext reads) => Step(Workers.Costing, command);

        public IEnumerable<TypedError> Validate(AdjustProductionCost command, IReadContext reads) => Step(Workers.Production, command);

        public IEnumerable<TypedError> Validate(IndexNumberSeriesPrefixes command, IReadContext reads) => Step(Workers.SeriesIndex, command);

        public IEnumerable<TypedError> Validate(ReceiveEInvoice command, IReadContext reads) => Step(Workers.EInvoiceInbox, command);

        public IEnumerable<TypedError> Validate(ProposeBankImport command, IReadContext reads) => Step(Workers.BankInbox, command);

        public IEnumerable<TypedError> Validate(SettleCostCycle command, IReadContext reads) => Step(Cycle, command);

        public IReadOnlyList<CyclePlan> Provide(CyclePlanRequest request, IReadOnlyList<CyclePlan> previous, IReadContext reads) =>
            CyclePlans ? [.. previous, new CyclePlan("LEASE-CYCLE", new DateOnly(2026, 11, 1), null, "lease-test", null)] : previous;

        public async Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)));
            await CallAsync(Workers.Render, hash);
            return new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + hash), "fake 1.0");
        }

        public async Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
        {
            await CallAsync(Workers.Email, email.To[0].Address);
            if (DeferMail)
            {
                return new EmailSendResult(EmailSendOutcome.MessageRejected, Code: 451, Detail: "451 4.3.0 Try again later", Permanent: false);
            }

            return new EmailSendResult(EmailSendOutcome.Accepted, "fake-" + Interlocked.Increment(ref _accepted).ToString(CultureInfo.InvariantCulture));
        }

        public async Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            await CallAsync(Workers.TaxFiling, submission.Company.ToString());
            return new TaxFilingReceipt(TaxFilingOutcome.Accepted, "R-" + submission.Company, []);
        }

        /// <summary>Knows no earlier submission, so nothing but the lease and the recorded answer keeps a return from going twice.</summary>
        public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) => Task.FromResult(TaxFilingLookup.Unknown);

        private TypedError[] Step(string worker, Command command)
        {
            _steps.Enqueue((worker, command.CommandId.ToString("D")));
            return [];
        }

        private async Task CallAsync(string worker, string unit)
        {
            _steps.Enqueue((worker, unit));
            if (_held.TryGetValue(worker, out var held))
            {
                await held.Task;
            }
        }
    }

    private sealed record Server(string Name, WebApplication App, PostgresKernel Kernel, Fakes Fakes);

    /// <summary>One database, the servers on it, and the units of work given so far.</summary>
    private sealed class World : IAsyncDisposable
    {
        private const string Filter = "FILTER";
        private const string Resin = "RESIN";
        private const string Table = "TABLE";
        private const string Shop = "SHOP";

        private static readonly Guid VendorV = new("00000000-0000-4000-8000-000000034092");
        private static readonly DateOnly November = new(2026, 11, 1);
        private static readonly TenantId Tenant = new(DevTenant.TenantId);
        private static readonly CompanyId Company = new(Demo);
        private static readonly CommandContext Person = new(Tenant, Company, new Actor("person-1", ActorKind.Person));

        private readonly string _database;
        private readonly string _blobRoot = Path.Combine(Path.GetTempPath(), "newday-worker-lease-" + Guid.NewGuid().ToString("N"));
        private readonly NpgsqlDataSource _source;
        private readonly List<Server> _servers = [];

        /// <summary>For each worker a check per unit: whether it is done.</summary>
        private readonly Dictionary<string, List<Func<Task<bool>>>> _units = Workers.Names.ToDictionary(w => w, _ => new List<Func<Task<bool>>>(), StringComparer.Ordinal);

        private readonly List<Guid> _companies = [];
        private readonly List<string> _invoices = [];
        private readonly List<string> _addresses = [];
        private readonly List<Guid> _eInvoices = [];
        private readonly List<Guid> _statements = [];
        private readonly List<CommandContext> _filings = [];
        private string _order = "";
        private string _token = "";
        private long _receipts;

        private World(string database)
        {
            _database = database;
            _source = NpgsqlDataSource.Create(database);
        }

        public ManualClock Clock { get; } = new();

        /// <summary>The first server: commands and uploads go through it. Its workers are not told; they read the log.</summary>
        private PostgresKernel Kernel => _servers[0].Kernel;

        public static async Task<World> CreateAsync(Postgres postgres) => new(await postgres.CreateDatabaseAsync());

        public async ValueTask DisposeAsync()
        {
            foreach (var server in _servers)
            {
                await server.App.DisposeAsync();
            }

            await _source.DisposeAsync();
            if (Directory.Exists(_blobRoot))
            {
                Directory.Delete(_blobRoot, recursive: true);
            }
        }

        /// <summary>A server with every module and every worker, its name on its connections, and its log in <paramref name="logs"/>.</summary>
        public async Task<Server> StartAsync(string name, ILoggerProvider? logs = null)
        {
            var fakes = new Fakes();
            var connection = new NpgsqlConnectionStringBuilder(_database) { ApplicationName = name }.ConnectionString;
            var builder = NewDayHost.CreateBuilder(
                [
                    "--environment=Testing",
                    $"--ConnectionStrings:{NewDayHost.DatabaseName}={connection}",
                    $"--Storage:BlobRoot={_blobRoot}",
                    $"--{InventoryServer.PollIntervalKey}=00:00:00.100",
                    $"--{InventoryServer.CyclePassIntervalKey}=00:00:00.200",
                    $"--{ManufacturingServer.PollIntervalKey}=00:00:00.100",
                    "--NumberSeries:IndexPollInterval=00:00:00.100",
                    $"--{DocumentsServer.PollIntervalKey}=00:00:00.100",
                    $"--{InboxHandOnService.IntervalKey}=00:00:00.100",
                    "--TaxFiling:PollInterval=00:00:00.100",
                    "--Email:PollInterval=00:00:00.100",
                    "--Email:Smtp:Host=localhost",
                    "--Email:Smtp:Security=None",
                    "--Email:From=invoices@newday.test",
                ],
                [.. global::NewDay.Server.Distribution.Modules(), fakes]);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IPdfRenderer>(fakes);
            builder.Services.AddSingleton<IEmailTransport>(fakes);
            builder.Services.AddSingleton<ITaxFilingChannel>(fakes);
            builder.Services.AddSingleton<TimeProvider>(Clock);
            if (logs is not null)
            {
                builder.Logging.AddProvider(logs);
            }

            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            var server = new Server(name, app, Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>()), fakes);
            _servers.Add(server);
            return server;
        }

        /// <summary>The demo company with what every worker's unit of work needs, every worker done with it, and a person signed in.</summary>
        public async Task SeedAsync(Server server)
        {
            var kernel = server.Kernel;
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(
                kernel,
                Demo,
                Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001"),
                new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
                new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn"), "arved@demo.ee"),
                new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
                new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", "EE367700771000000001", EstonianAccounts.Bank, null, "LHVBEE22"),
                new CreateLocation(Guid.NewGuid(), Shop, "Shop"),
                new CreateItem(Guid.NewGuid(), Filter, "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo));
            await SeedProductionAsync(kernel);
            await AddInvoiceAsync();

            var client = server.App.GetTestClient();
            var request = IdentityTestHost.WebRequest("openid setup.admin inbox.write");
            var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, DevTenant.Admin, consent: null);
            _token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();

            await UntilAsync(() => RenderedAsync("SI-1"), "SI-1 rendered");
            await UntilAsync(() => IndexedAsync(Demo), "the demo company's number series indexed");
            await UntilAsync(ProductionCostedAsync, "the order's release costed");
            _companies.Add(Demo);
        }

        private async Task SeedProductionAsync(PostgresKernel kernel)
        {
            (string No, string Name)[] accounts =
            [
                ("4051", "Hälve 1"), ("4052", "Hälve 2"), ("4053", "Hälve 3"), ("4054", "Hälve 4"), ("4055", "Hälve 5"), ("4056", "Hälve 6"), ("4057", "Hälve 7"),
                ("4058", "Hälve 8"), ("4059", "Kuluvahe"), ("4410", "Tööjõud"), ("4420", "Masinatöö"), ("4440", "Ebatavalised kaod"), ("4450", "Materjal"),
            ];
            await GivenAsync(kernel, Demo, [.. accounts.Select(a => new CreateAccount(Guid.NewGuid(), a.No, a.Name, AccountCategory.Expense))]);
            await GivenAsync(
                kernel,
                Demo,
                new SetManufacturingPostingSetup(Guid.NewGuid(), "GOODS", "1520", "4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4440"),
                new SetManufacturingPostingSetup(Guid.NewGuid(), "PRODUCTS", "1520", "4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4440"),
                new SetManufacturingSettings(Guid.NewGuid(), "4410", "4420", CapitalisationAccount: "4450"),
                new CreateItem(Guid.NewGuid(), Resin, "Resin", "KG", "GOODS", ItemTracking.None, CostingMethod.Fifo),
                new CreateItem(Guid.NewGuid(), Table, "Table", "PCS", "PRODUCTS", ItemTracking.None, CostingMethod.Fifo),
                new SaveBomVersion(Guid.NewGuid(), Table, "V1", new DateOnly(2026, 10, 1), [new BomLine(Resin, 0.5m, 0m)]),
                new CertifyBomVersion(Guid.NewGuid(), Table, "V1"),
                new PostStockReceipt(Guid.NewGuid(), Nov5, Shop, [new StockReceiptLine(Resin, 100m, 8.00m)]));
            var created = await kernel.ExecuteAsync(Seed(Demo), CommandPlan.Of(new CreateProductionOrder(Guid.NewGuid(), Table, Shop, Nov5, 200m)), Ct);
            Assert.True(created.Committed, KernelJson.Canonical(created.Errors));
            _order = Assert.Single(created.Numbers, n => n.Series == ProductionNumberSeries.Order).Value;
            await GivenAsync(kernel, Demo, new ReleaseProductionOrder(Guid.NewGuid(), _order, Nov5));
        }

        // ---- Units of work --------------------------------------------------------------------------------------------

        /// <summary>One more unit of work for every worker of #906.</summary>
        public async Task AddAsync()
        {
            foreach (var worker in Workers.Names)
            {
                await AddAsync(worker);
            }
        }

        /// <summary>One more unit of work for the worker: committed in the log, for it to find.</summary>
        public async Task AddAsync(string worker) => _units[worker].Add(worker switch
        {
            Workers.Costing => await AddReceiptAsync(),
            Workers.Production => await AddConsumptionAsync(),
            Workers.SeriesIndex => await AddCompanyAsync(),
            Workers.Render => await AddInvoiceAsync(),
            Workers.Email => await AddEmailAsync(),
            Workers.BankInbox => await AddStatementAsync(),
            Workers.EInvoiceInbox => await AddEInvoiceAsync(),
            Workers.TaxFiling => await AddFilingAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(worker), worker, "No unit of work."),
        });

        public Task<bool> IsDoneAsync(string worker, int unit) => _units[worker][unit]();

        public async Task UntilDoneAsync()
        {
            foreach (var worker in Workers.Names)
            {
                await UntilDoneAsync(worker);
            }
        }

        public async Task UntilDoneAsync(string worker)
        {
            for (var i = 0; i < _units[worker].Count; i++)
            {
                await UntilAsync(_units[worker][i], $"{worker} done with unit {i + 1} of {_units[worker].Count}");
            }
        }

        private async Task<Func<Task<bool>>> AddReceiptAsync()
        {
            await GivenAsync(Kernel, Demo, new PostStockReceipt(Guid.NewGuid(), Nov5, Shop, [new StockReceiptLine(Filter, 1m, 2.00m)]));
            var version = ++_receipts;
            return async () => (await Kernel.GetStateAsync(Tenant, InventoryStreams.Cost(Company, Filter, Shop), Ct))?.State is CostState state && state.Position >= version;
        }

        private async Task<Func<Task<bool>>> AddConsumptionAsync()
        {
            await GivenAsync(Kernel, Demo, new PostProductionConsumption(Guid.NewGuid(), _order, Nov5, [new ProductionConsumptionLine(1m, ComponentLineNo: 1)]));
            return ProductionCostedAsync;
        }

        private async Task<Func<Task<bool>>> AddCompanyAsync()
        {
            var company = Guid.NewGuid();
            await GivenAsync(Kernel, company, CompanyPlan(company, "Alfa OÜ", (14000100 + _companies.Count).ToString(CultureInfo.InvariantCulture)));
            _companies.Add(company);
            return () => IndexedAsync(company);
        }

        private async Task<Func<Task<bool>>> AddInvoiceAsync()
        {
            await GivenAsync(Kernel, Demo, V1Invoice(SeededReadHost.AcmeId));
            var no = $"SI-{_invoices.Count + 1}";
            _invoices.Add(no);
            return () => RenderedAsync(no);
        }

        private async Task<Func<Task<bool>>> AddEmailAsync()
        {
            var to = $"mail{_addresses.Count + 1}@acme.ee";
            var send = new SendDocumentEmail(Guid.NewGuid(), DocumentTypes.SalesInvoice, "SI-1", to);
            var result = await Kernel.ExecuteAsync(Person, send, Ct);
            Assert.True(result.Committed && result.Succeeded, "email.send must commit: " + KernelJson.Canonical(result.Errors));
            _addresses.Add(to);
            return async () => (await Kernel.GetStateAsync(Tenant, EmailStreams.Message(Company, send.CommandId), Ct))?.State is EmailMessageState { Status: EmailStatus.Sent };
        }

        private async Task<Func<Task<bool>>> AddStatementAsync()
        {
            var item = await UploadAsync(Statement(_statements.Count + 1), "statement.xml");
            _statements.Add(item);
            return () => HandedOnAsync(item);
        }

        private async Task<Func<Task<bool>>> AddEInvoiceAsync()
        {
            var item = await UploadAsync(Invoice(_eInvoices.Count + 1), "invoice.xml");
            _eInvoices.Add(item);
            return () => HandedOnAsync(item);
        }

        /// <summary>A company of its own files KMD for November through the electronic channel.</summary>
        private async Task<Func<Task<bool>>> AddFilingAsync()
        {
            var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person), SignedInAt: Clock.Now);
            foreach (var command in new Command[]
            {
                new CreateCompany(Guid.NewGuid(), context.Company.Value, "Beta OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
                new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
                new FileTaxReturn(Guid.NewGuid(), KmdReturn.Code, November, KmdReturn.ChannelCode),
            })
            {
                var result = await Kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, KernelJson.Canonical(result.Errors));
            }

            _filings.Add(context);
            return async () => (await FilingsAsync(context)).Single().Status == TaxFilingStatus.Accepted;
        }

        // ---- Nothing twice, nothing skipped ---------------------------------------------------------------------------

        public async Task AssertOnceAsync()
        {
            foreach (var worker in Workers.Names)
            {
                await AssertOnceAsync(worker);
            }
        }

        /// <summary>Every unit given to the worker so far was done exactly once, by all servers together.</summary>
        public async Task AssertOnceAsync(string worker)
        {
            Assert.NotEmpty(_units[worker]);
            var called = _servers.SelectMany(s => s.Fakes.Units(worker)).ToArray();
            switch (worker)
            {
                case Workers.Costing:
                    AssertCovered(_receipts, (await EventsAsync<CostApplied>(InventoryStreams.Cost(Company, Filter, Shop))).Select(e => (e.FromVersion, e.ToVersion)));
                    break;
                case Workers.Production:
                    var applied = await EventsAsync<ProductionCostApplied>(new StreamId(ProductionStreamsM2.CostLogCategory, $"{Demo:D}:{_order}"));
                    AssertCovered(await RowsAsync(), applied.Where(e => e.FromNotice is null).Select(e => (e.FromVersion, e.ToVersion)));
                    AssertCovered(applied.Max(e => e.ToNotice) ?? 0, applied.Where(e => e.FromNotice is not null).Select(e => (e.FromNotice!.Value, e.ToNotice!.Value)));
                    break;
                case Workers.SeriesIndex:
                    foreach (var company in _companies)
                    {
                        var series = ((NumberSeriesPrefixesState)(await Kernel.GetStateAsync(Tenant, Numbering.Prefixes(new CompanyId(company)), Ct))!.State).Series;
                        Assert.NotEmpty(series);
                        Assert.Equal(series.Count, series.Distinct().Count());
                    }

                    break;
                case Workers.Render:
                    foreach (var no in _invoices)
                    {
                        Assert.Single(((DocumentRenderState)(await Kernel.GetStateAsync(Tenant, DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, no), Ct))!.State).Versions);
                    }

                    Assert.Equal(_invoices.Count, called.Length);
                    Assert.Equal(_invoices.Count, called.Distinct().Count());
                    break;
                case Workers.Email:
                    Assert.Equal(_addresses.Order(StringComparer.Ordinal), called.Order(StringComparer.Ordinal));
                    break;
                case Workers.BankInbox:
                    await AssertHandedOnOnceAsync(_statements, "bank.import-proposed");
                    break;
                case Workers.EInvoiceInbox:
                    await AssertHandedOnOnceAsync(_eInvoices, "e-invoice.received");
                    break;
                case Workers.TaxFiling:
                    Assert.Equal(_filings.Select(f => f.Company.ToString()).Order(StringComparer.Ordinal), called.Order(StringComparer.Ordinal));
                    foreach (var filing in _filings)
                    {
                        Assert.Equal("R-" + filing.Company, Assert.Single(await FilingsAsync(filing)).Reference);
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(worker), worker, "No check.");
            }
        }

        /// <summary>The batches cover 1 to <paramref name="last"/> without a gap and without covering anything twice.</summary>
        private static void AssertCovered(long last, IEnumerable<(long From, long To)> batches)
        {
            var next = 1L;
            foreach (var (from, to) in batches.OrderBy(b => b.From))
            {
                Assert.Equal(next, from);
                Assert.True(to >= from);
                next = to + 1;
            }

            Assert.Equal(last + 1, next);
        }

        private async Task AssertHandedOnOnceAsync(List<Guid> items, string recordedAs)
        {
            foreach (var item in items)
            {
                Assert.Equal(["inbox.item-received", "inbox.item-completed"], (await Kernel.ReadStreamAsync(Tenant, InboxStreams.Item(Company, item), Ct)).Select(e => e.ContractName));
            }

            Assert.Equal(items.Count, (await Kernel.ReadLogAsync(Ct)).Count(e => e.ContractName == recordedAs));
        }

        private async Task<T[]> EventsAsync<T>(StreamId stream)
            where T : Event => [.. (await Kernel.ReadStreamAsync(Tenant, stream, Ct)).Select(e => e.Event).OfType<T>()];

        private async Task<long> RowsAsync()
        {
            var version = 0L;
            while (await Kernel.GetStateAsync(Tenant, ProductionStreams.Movement(Company, _order, version + 1), Ct) is not null)
            {
                version++;
            }

            Assert.True(version > 0, "Test setup: the order has no movement rows.");
            return version;
        }

        private async Task<bool> ProductionCostedAsync() =>
            (await Kernel.GetStateAsync(Tenant, ProductionStreams.Cost(Company, _order), Ct))?.State is ProductionCostState state && state.Position == await RowsAsync();

        private async Task<bool> IndexedAsync(Guid company) =>
            (await Kernel.GetStateAsync(Tenant, Numbering.Prefixes(new CompanyId(company)), Ct))?.State is NumberSeriesPrefixesState { Indexed: true };

        private async Task<bool> RenderedAsync(string no) =>
            (await Kernel.GetStateAsync(Tenant, DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, no), Ct))?.State is DocumentRenderState { Versions.Count: > 0 };

        private async Task<bool> HandedOnAsync(Guid item) =>
            (await Kernel.GetStateAsync(Tenant, InboxStreams.Item(Company, item), Ct))?.State is InboxItemState { Status: InboxItemStatus.Done };

        private async Task<IReadOnlyList<TaxReturnFiling>> FilingsAsync(CommandContext context) =>
            ((TaxPeriodState)(await Kernel.GetStateAsync(context.Tenant, TaxReturnStreams.Period(context.Company, KmdReturn.Code, November), Ct))!.State).Filings;

        // ---- Files ----------------------------------------------------------------------------------------------------

        private async Task<Guid> UploadAsync(byte[] file, string name)
        {
            using var content = new MultipartFormDataContent();
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
            content.Add(part, "file", name);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/files") { Content = content };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
            using var client = _servers[0].App.GetTestClient();
            using var response = await client.SendAsync(request, Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"{(int)response.StatusCode}: {body}");
            return Guid.Parse((string)JsonNode.Parse(body)!["itemId"]!);
        }

        /// <summary>Invoice A-{1000 + n} of the vendor, as Peppol BIS UBL.</summary>
        private static byte[] Invoice(int n) => new PeppolBisBillingFormat().Serialize(
            new EInvoice(
                EInvoiceKind.Invoice,
                "A-" + (1000 + n).ToString(CultureInfo.InvariantCulture),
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
                [new EInvoiceLine("1", "Paper", 2m, "C62", 150.00m, 300.00m, new EInvoiceVatCategory("S", 24m))],
                [new EInvoiceVatBreakdown("S", 24m, 300.00m, 72.00m, null, null)],
                new EInvoiceTotals(300.00m, 0m, 0m, 300.00m, 72.00m, null, 372.00m, 0m, 0m, 372.00m),
                []),
            new EInvoiceSerializeContext("a" + n.ToString(CultureInfo.InvariantCulture), new DateOnly(2026, 11, 3)));

        /// <summary>Statement LHV-IN-{n} of the bank account, with one fee.</summary>
        private static byte[] Statement(int n) => Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>MSG-IN-{n}</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
                <Stmt>
                  <Id>LHV-IN-{n}</Id>
                  <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
                  <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
                  <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
                  <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
                  <Ntry>
                    <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                    <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>F{n}</AcctSvcrRef>
                  </Ntry>
                </Stmt>
              </BkToCstmrStmt>
            </Document>
            """));

        // ---- The leases in PostgreSQL ---------------------------------------------------------------------------------

        private const string SessionLocks = """
            FROM pg_locks l JOIN pg_stat_activity s USING (pid)
            WHERE l.locktype = 'advisory' AND l.objsubid = 1 AND l.pid <> pg_backend_pid()
            AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """;

        private const string Key = "((l.classid::bigint << 32) | l.objid::bigint)";

        /// <summary>Which server's session holds each known lease. A session is named by its process and its start: numbers are used again.</summary>
        public async Task<Dictionary<string, (string Server, string Session)>> HoldersAsync()
        {
            var names = Workers.WithLease.ToDictionary(SubscriberLease.KeyOf);
            var held = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            await using var command = _source.CreateCommand($"SELECT {Key}, s.application_name, l.pid || ' ' || s.backend_start {SessionLocks} AND l.granted");
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                if (names.TryGetValue(reader.GetInt64(0), out var name))
                {
                    held[name] = (reader.GetString(1), reader.GetString(2));
                }
            }

            return held;
        }

        public async Task<(string Server, string Session)?> HolderAsync(string worker) =>
            (await HoldersAsync()).TryGetValue(worker, out var holder) ? holder : null;

        /// <summary>The keys of the locks that are held in two looks a second apart: a command's locks are gone by then.</summary>
        public async Task<long[]> SessionLocksAsync()
        {
            var first = await LooksAsync();
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            return [.. first.Intersect(await LooksAsync()).Select(l => l.Key)];

            async Task<List<(long Key, int Pid)>> LooksAsync()
            {
                var keys = new List<(long, int)>();
                await using var command = _source.CreateCommand($"SELECT {Key}, l.pid {SessionLocks} AND l.granted");
                await using var reader = await command.ExecuteReaderAsync(Ct);
                while (await reader.ReadAsync(Ct))
                {
                    keys.Add((reader.GetInt64(0), reader.GetInt32(1)));
                }

                return keys;
            }
        }

        /// <summary>Ends the session that holds the lease, as a network fault or a failover does. Nobody tells the holder.</summary>
        public async Task CutAsync(string worker)
        {
            await using var cut = _source.CreateCommand($"SELECT count(pg_terminate_backend(l.pid)) {SessionLocks} AND l.granted AND {Key} = $1");
            cut.Parameters.Add(new() { Value = SubscriberLease.KeyOf(worker) });
            Assert.Equal(1L, await cut.ExecuteScalarAsync(Ct)); // Test setup: exactly one session held it.
        }

        /// <summary>Cuts the worker's lease and takes it, as another server would, until disposed. The test is first in the queue, so the worker cannot be quicker.</summary>
        public async Task<IAsyncDisposable> TakeOverAsync(string worker)
        {
            await UntilAsync(async () => await HolderAsync(worker) is not null, $"{worker} holding its lease");
            var other = await _source.OpenConnectionAsync(Ct);
            await using var take = new NpgsqlCommand("SELECT pg_advisory_lock($1)", other) { Parameters = { new() { Value = SubscriberLease.KeyOf(worker) } }, CommandTimeout = 120 };
            var taken = take.ExecuteScalarAsync(Ct);
            await UntilAsync(
                async () =>
                {
                    await using var waiting = _source.CreateCommand($"SELECT count(*) {SessionLocks} AND NOT l.granted AND {Key} = $1");
                    waiting.Parameters.Add(new() { Value = SubscriberLease.KeyOf(worker) });
                    return (long)(await waiting.ExecuteScalarAsync(Ct))! == 1;
                },
                "this test in the queue for the lease");
            await CutAsync(worker);
            await taken;
            return new Taken(other, SubscriberLease.KeyOf(worker));
        }

        private sealed class Taken(NpgsqlConnection connection, long key) : IAsyncDisposable
        {
            public async ValueTask DisposeAsync()
            {
                await using (var release = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", connection) { Parameters = { new() { Value = key } } })
                {
                    await release.ExecuteScalarAsync(CancellationToken.None);
                }

                await connection.DisposeAsync();
            }
        }
    }
}
