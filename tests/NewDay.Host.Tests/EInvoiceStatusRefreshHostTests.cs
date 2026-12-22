using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec e-invoicing N119 (#307, open question 46): the hosted worker refreshes delivery statuses company by company; a
/// refresh that fails for one company stops neither the other companies' refreshes nor that company's own inbound poll.
/// N121-N123: the hosted worker passes its refresh interval (half the poll interval) and its logger to the refresh.
/// Needs Docker.
/// </summary>
public sealed class EInvoiceStatusRefreshHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] HostModules() =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(),
        new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    [Fact]
    public async Task N119_one_companys_failing_refresh_stops_neither_the_others_nor_its_own_poll()
    {
        // [SCENARIO] N119: two companies of the dev tenant, each with SI-1 sent through the operator. The operator's status
        // endpoint fails for whichever company it is asked about first, every time. The other company must still be asked,
        // and the failing one still polled for received e-invoices.
        var (database, companies) = await TwoCompaniesWithSentInvoicesAsync();
        var channel = new FailingStatusChannel(EstonianOperator.ChannelCode, failFetch: false);
        await using var app = await StartHostAsync(database, channel);
        await channel.WaitAsync(companies);

        var failing = Assert.IsType<CompanyId>(channel.Failing);
        var other = Assert.Single(companies, c => c != failing);
        Assert.True(channel.Asked.ContainsKey(other), "The other company's statuses must be refreshed although the first company's refresh failed.");
        Assert.True(channel.Fetched.ContainsKey(failing), "The failing company must still be polled for received e-invoices.");
        Assert.True(channel.Fetched.ContainsKey(other));
    }

    [Fact]
    public async Task N119_one_companys_failing_poll_stops_neither_its_own_refresh_nor_the_others()
    {
        // [SCENARIO] N119 the other way round: the operator's inbox fails for whichever company is polled first, every
        // time. That company's delivery statuses must still be asked (a refresh behind the poll in one try block would
        // never run for it), and the other company is polled and asked too.
        var (database, companies) = await TwoCompaniesWithSentInvoicesAsync();
        var channel = new FailingStatusChannel(EstonianOperator.ChannelCode, failFetch: true);
        await using var app = await StartHostAsync(database, channel);
        await channel.WaitAsync(companies);

        var failing = Assert.IsType<CompanyId>(channel.Failing);
        var other = Assert.Single(companies, c => c != failing);
        Assert.True(channel.Asked.ContainsKey(failing), "The company whose poll fails must still have its delivery statuses refreshed.");
        Assert.True(channel.Fetched.ContainsKey(other), "The other company must still be polled.");
        Assert.True(channel.Asked.ContainsKey(other));
    }

    [Fact]
    public async Task N121_the_hosted_worker_throttles_status_refreshes_to_half_its_poll_interval()
    {
        // [SCENARIO] N121 through the host: EInvoicing:PollInterval = 10 min, so the hosted worker's refresh interval must be
        // 5 minutes. Before the host starts, another instance refreshed company "recent" 3.5 minutes ago and company "old"
        // 6 minutes ago (database time, through the store's clock seam). The hosted worker's first cycle must skip "recent"
        // (a worker that drops StatusRefreshInterval falls back to 2 minutes and asks) and ask "old" (the poll interval
        // less a few seconds, 9:55, would throttle it).
        var (database, companies) = await TwoCompaniesWithSentInvoicesAsync();
        var (recent, old) = (companies[0], companies[1]);
        var tenant = new TenantId(DevTenant.TenantId);
        await using (var source = NpgsqlDataSource.Create(database))
        {
            await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);
            var now = await DatabaseNowAsync(source);
            await RefreshedEarlierAsync(source, tenant, recent, now - TimeSpan.FromMinutes(3.5));
            await RefreshedEarlierAsync(source, tenant, old, now - TimeSpan.FromMinutes(6));
        }

        var channel = new RecordingChannel(EstonianOperator.ChannelCode);
        await using var app = await StartHostAsync(database, channel, TimeSpan.FromMinutes(10));
        var reached = await RecordingChannel.WaitUntilAsync(() => channel.Asked.ContainsKey(old) && channel.Fetched.ContainsKey(recent) && channel.Fetched.ContainsKey(old), TimeSpan.FromSeconds(60));
        Assert.True(reached, $"The hosted worker must poll both companies and ask about the company refreshed 6 min ago (interval 5 min); asked: {channel.Asked.Count}, polled: {channel.Fetched.Count}.");

        // The refresh of "recent" runs in the same cycle; give it time to (wrongly) reach the operator.
        await Task.Delay(TimeSpan.FromSeconds(5), Ct);
        Assert.False(channel.Asked.ContainsKey(recent), "The company refreshed 3.5 minutes ago is within the hosted worker's 5-minute refresh interval: it must be throttled.");
        Assert.Equal(1, channel.Asked[old]);
    }

    [Fact]
    public async Task N122_a_lost_lease_in_the_hosted_worker_is_logged_as_a_warning_naming_the_company()
    {
        // [SCENARIO] N122 / N123 through the host: the hosted worker passes its logger to the refresh. The company has SI-1
        // and SI-2 sent; the operator holds the hosted worker's first status call while another instance takes the company
        // over (the store's clock seam at database time + 6 min, past the 5-minute lease). Once released, the hosted
        // worker has lost its lease and must log one warning with the company in the log state.
        var database = await postgres.CreateDatabaseAsync();
        var tenant = new TenantId(DevTenant.TenantId);
        var company = new CompanyId(Guid.NewGuid());
        await using (var kernel = await PostgresKernel.CreateAsync(database, HostModules(), new PostgresKernelOptions(), Ct))
        {
            await SendSi1Async(kernel, tenant, company, 0, invoices: 2);
        }

        var logs = new CapturingLoggerProvider();
        var channel = new RecordingChannel(EstonianOperator.ChannelCode, holdFirstStatus: true);
        await using var app = await StartHostAsync(database, channel, TimeSpan.FromMinutes(10), logs);
        await channel.FirstStatusEntered.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        await using (var source = NpgsqlDataSource.Create(database))
        {
            var now = await DatabaseNowAsync(source);
            var other = new PostgresEInvoicePollLeases(source, new FixedClock(now + TimeSpan.FromMinutes(6)));
            var takeover = await other.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "other-instance", now, EInvoiceWorkerOptions.DefaultStatusRefreshInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
            Assert.Equal(EInvoicePollDecision.Granted, takeover.Decision);
        }

        channel.ReleaseFirstStatus();
        var logged = await RecordingChannel.WaitUntilAsync(() => LostLeaseWarnings(logs, company).Count > 0, TimeSpan.FromSeconds(30));
        Assert.True(logged, "The hosted worker lost its delivery-status lease: it must log a warning naming the company (EInvoiceWorkerOptions.Logger).");
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.Single(LostLeaseWarnings(logs, company));
    }

    private static List<CapturingLoggerProvider.Entry> LostLeaseWarnings(CapturingLoggerProvider logs, CompanyId company) =>
        logs.Entries.Where(e => e.Level == LogLevel.Warning && e.State.Any(kv => kv.Key == "Company" && (kv.Value?.ToString() == company.ToString() || kv.Value?.ToString() == company.Value.ToString()))).ToList();

    /// <summary>The database's clock.</summary>
    private static async Task<DateTimeOffset> DatabaseNowAsync(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand("select clock_timestamp()");
        var value = await command.ExecuteScalarAsync(Ct);
        return value switch
        {
            DateTimeOffset at => at.ToUniversalTime(),
            DateTime at => new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)),
            _ => throw new InvalidOperationException("Test setup: clock_timestamp() returned " + value),
        };
    }

    /// <summary>Another instance refreshed the company's delivery statuses at database time <paramref name="at"/> (begun and ended).</summary>
    private static async Task RefreshedEarlierAsync(NpgsqlDataSource source, TenantId tenant, CompanyId company, DateTimeOffset at)
    {
        var earlier = new PostgresEInvoicePollLeases(source, new FixedClock(at));
        var grant = await earlier.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, tenant, company, "earlier-instance", at, EInvoiceWorkerOptions.DefaultStatusRefreshInterval, EInvoiceInboundWorker.PollLeaseDuration, Ct);
        Assert.True(grant.Decision == EInvoicePollDecision.Granted, $"Test setup: the earlier refresh must be granted, but was {grant.Decision}");
        await earlier.EndAsync(grant.Lease!, Ct);
    }

    /// <summary>A database with two companies of the dev tenant, each with SI-1 sent through the operator (msg-0, msg-1).</summary>
    private async Task<(string Database, CompanyId[] Companies)> TwoCompaniesWithSentInvoicesAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var tenant = new TenantId(DevTenant.TenantId);
        var companies = new[] { new CompanyId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()) };
        await using var kernel = await PostgresKernel.CreateAsync(database, HostModules(), new PostgresKernelOptions(), Ct);
        for (var i = 0; i < companies.Length; i++)
        {
            await SendSi1Async(kernel, tenant, companies[i], i);
        }

        return (database, companies);
    }

    /// <summary>Sets the company up and sends SI-1 (msg-{index}); with <paramref name="invoices"/> 2 also SI-2 (msg-{index}-2).</summary>
    private static async Task SendSi1Async(PostgresKernel kernel, TenantId tenant, CompanyId company, int index, int invoices = 1)
    {
        // The account e-arve pays to: without one e-invoice.send is refused (e-invoice-channel-seams decision 30, E-ARVE-02).
        const string iban = "EE382200221020145685";
        var person = new CommandContext(tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(TestContexts.Reason));
        var system = new CommandContext(tenant, company, EInvoiceOutboundWorker.Actor);
        var customer = Guid.NewGuid();
        var regNo = (30000000 + index).ToString(CultureInfo.InvariantCulture);
        foreach (var (context, command) in new (CommandContext, Command)[]
        {
            (person, new CreateCompany(Guid.NewGuid(), company.Value, "Company " + index.ToString(CultureInfo.InvariantCulture), regNo, "EUR", "EE", new DateOnly(2026, 1, 1))),
            (person, new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode)),
            (person, new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et)),
            // The seller is set in the company details since #282; company.set-details and bank-account.create are step-up commands: the person signed in just now.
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

        for (var n = 2; n <= invoices; n++)
        {
            var number = "SI-" + n.ToString(CultureInfo.InvariantCulture);
            var messageId = "msg-" + index.ToString(CultureInfo.InvariantCulture) + "-" + n.ToString(CultureInfo.InvariantCulture);
            foreach (var (context, command) in new (CommandContext, Command)[]
            {
                (person, new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)])),
                (person, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, number, null)),
                (system, new RecordEInvoiceSent(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, number, 1, new string('c', 64), 10, number + ".xml", messageId)),
            })
            {
                var given = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} for {number} must commit, but got {KernelJson.Canonical(given.Errors)}");
            }
        }
    }

    private static async Task<WebApplication> StartHostAsync(string database, IEInvoiceChannel channel, TimeSpan? pollInterval = null, ILoggerProvider? logs = null)
    {
        var interval = (pollInterval ?? TimeSpan.FromSeconds(1)).ToString("c", CultureInfo.InvariantCulture);
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                $"--{EInvoicingServer.PollIntervalKey}={interval}",
            ],
            HostModules());
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.Services.AddSingleton(channel);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>
    /// The operator: its status endpoint (or, with <c>failFetch</c>, its inbox) fails for the first company it is asked
    /// about, every time; it records which companies were asked and polled successfully. Sends are not expected (both
    /// invoices are recorded as sent).
    /// </summary>
    private sealed class FailingStatusChannel(string code, bool failFetch) : IEInvoiceChannel
    {
        private readonly Lock _gate = new();

        public string Code => code;

        public CompanyId? Failing { get; private set; }

        public ConcurrentDictionary<CompanyId, int> Asked { get; } = new();

        public ConcurrentDictionary<CompanyId, int> Fetched { get; } = new();

        /// <summary>Waits (up to a minute) until the other company was asked and polled and the failing one went through its other step.</summary>
        public async Task WaitAsync(IReadOnlyCollection<CompanyId> companies)
        {
            var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTimeOffset.UtcNow < deadline && !Seen(companies))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
            }
        }

        private bool Seen(IReadOnlyCollection<CompanyId> companies) =>
            Failing is { } failing
            && companies.Where(c => c != failing).All(c => Asked.ContainsKey(c) && Fetched.ContainsKey(c))
            && (failFetch ? Asked : Fetched).ContainsKey(failing);

        private bool Fails(CompanyId company, bool fetching)
        {
            if (fetching != failFetch)
            {
                return false;
            }

            lock (_gate)
            {
                Failing ??= company;
                return company == Failing;
            }
        }

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            if (Fails(account.Company, fetching: false))
            {
                throw new EInvoiceChannelUnavailableException("The operator's status service is down for this company.");
            }

            Asked.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<EInvoiceDeliveryReport?>(null);
        }

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            if (Fails(account.Company, fetching: true))
            {
                throw new EInvoiceChannelUnavailableException("The operator's inbox is down for this company.");
            }

            Fetched.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
        }

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult(EInvoiceSendResult.Ok("unexpected", alreadySent: true));

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>
    /// The operator for N121-N123: records which companies were asked and polled; with <c>holdFirstStatus</c> it holds
    /// the first status call until released. Every status answer is "delivered". Sends are not expected.
    /// </summary>
    private sealed class RecordingChannel(string code, bool holdFirstStatus = false) : IEInvoiceChannel
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _statusCalls;

        public string Code => code;

        public ConcurrentDictionary<CompanyId, int> Asked { get; } = new();

        public ConcurrentDictionary<CompanyId, int> Fetched { get; } = new();

        public Task FirstStatusEntered => _entered.Task;

        public void ReleaseFirstStatus() => _released.TrySetResult();

        public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTimeOffset.UtcNow + timeout;
            while (!condition())
            {
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
            }

            return true;
        }

        public async Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            Asked.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            if (holdFirstStatus && Interlocked.Increment(ref _statusCalls) == 1)
            {
                _entered.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }

            return new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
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

    /// <summary>A clock that stands still: the lease store's test seam for the database's clock.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Keeps every log entry of the host with its category, level and structured state.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<Entry> _entries = new();

        public IReadOnlyList<Entry> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        public sealed record Entry(string Category, LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object?>> State);

        private sealed class Logger(CapturingLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                IReadOnlyList<KeyValuePair<string, object?>> values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                provider._entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), [.. values]));
            }
        }
    }
}
