using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;
using CreateCustomer = NewDay.Modules.Sales.CreateCustomer;
using PostSalesInvoice = NewDay.Modules.Sales.PostSalesInvoice;
using SalesInvoicePosted = NewDay.Modules.Sales.SalesInvoicePosted;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md on the real host and PostgreSQL (needs Docker; each test its own database): the
/// start with a live channel (ES4) or two connections for one channel (ES5), the hosted sync of the receiver register
/// (ES13a, ES15, ES16), and the hosted send subscriber that sets a send aside and goes on (ES22, ES25, ES26, ES29d). The
/// host's clock is a fake one that the test moves; timers stay real, so what waits a minute by a timer passes too, only
/// slower. A poll cycle runs at every start, so "the next cycle" is the next start of the server.
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Fake = "fake";
    private const string Other = "other";
    private const string FormatCode = "test-json";
    private const string AllowLive = "EInvoicing:AllowLive";
    private const string AppPassword = "test-only-app-pw-84e1";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] Modules(string environment) =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new DocumentsModule(),
        new EInvoicingModule(), new TestProviders(environment), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    // ---- ES4, ES5: the start ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Staging", EInvoiceEnvironments.Live, null, false)]
    [InlineData("Testing", EInvoiceEnvironments.Live, "true", false)]
    [InlineData("Staging", EInvoiceEnvironments.Live, "true", true)]
    [InlineData("Staging", EInvoiceEnvironments.Test, null, true)]
    public async Task ES4_a_server_with_a_live_channel_starts_only_where_it_may(string host, string channelEnvironment, string? allowLive, bool starts)
    {
        // [SCENARIO] ES4 with ES2 and ES3. SI-1 is requested before the start, so a server whose workers run before the
        // check would send it. Where the server may start, SI-1 is sent.
        var server = await ServerAsync() with { Environment = channelEnvironment };
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake, channelEnvironment);
        await using var app = Build(server, host, [channel], allowLive is null ? [] : [$"--{AllowLive}={allowLive}"]);

        var failure = await StartAsync(app);

        if (starts)
        {
            Assert.Null(failure);
            await UntilAsync(() => Task.FromResult(channel.Answered("SI-1")), "SI-1 sent", server);
            return;
        }

        var error = Causes(failure).OfType<InvalidOperationException>().FirstOrDefault(e => e.Message.Contains(AllowLive, StringComparison.Ordinal));
        Assert.True(error is not null, $"The start must fail and name {AllowLive}, but {failure?.ToString() ?? "the server started"}.");
        if (host == "Testing")
        {
            Assert.Contains(host, error.Message, StringComparison.Ordinal);
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Ct); // what is running already would call the channel now
        Assert.Equal(0, channel.Calls);
    }

    [Fact]
    public async Task ES5_two_connections_for_one_channel_stop_the_start()
    {
        // [SCENARIO] ES5: which of the two would send is anybody's guess. Two channels with their own codes are fine: the
        // servers of the tests below have them.
        var server = await ServerAsync();
        await using var app = Build(server, "Testing", [new Operator(Fake), new Operator(Other), new Operator(Fake)]);

        var failure = await StartAsync(app);

        Assert.True(Causes(failure).Any(e => e.Message.Contains(Fake, StringComparison.Ordinal)), $"The start must fail and name {Fake}, but {failure?.ToString() ?? "the server started"}.");
    }

    // ---- ES13a, ES15, ES16: the hosted sync ----------------------------------------------------------------------------------

    [Fact]
    public async Task ES15_the_poll_cycle_syncs_a_channel_that_a_company_uses_until_it_worked_once()
    {
        // [SCENARIO] ES15 with ES17 and decision 8. The daily time is half a day away. The company that uses the channel
        // only sends: receiving has nothing to do with the receiver list. An archived company uses nothing: work that starts
        // on its own asks no outside service on its behalf (company-archive.md section 5).
        var server = await ServerAsync();
        var start = server.Clock.Now;
        var register = new RegisterOperator(Fake) { Listed = ["10000001", "10000002"] };
        var far = $"--EInvoicing:RegisterSyncAt={start.AddHours(12).ToString("HH:mm", CultureInfo.InvariantCulture)}";

        // No company uses the channel; one did, and is archived.
        var archived = await CompanyAsync(server, Fake);
        await GivenAsync(server, archived, new ArchiveCompany(Guid.NewGuid()));
        await CycleAsync(server, start, register, syncs: false, far);
        Assert.Equal(0, register.Lists);

        // A company does; the list cannot be read.
        await CompanyAsync(server, Fake, autoSend: true, receive: false);
        register.ListOut = true;
        await CycleAsync(server, start.AddMinutes(10), register, syncs: true, far);
        Assert.Equal(1, register.Lists);
        var failed = await CopyAsync(server, register);
        Assert.Equal((null, 0, EInvoiceErrors.ChannelUnavailable), (failed.LastSuccessAt, failed.Count, failed.ErrorCode));

        // Never synced yet, so the next cycle tries again; then the copy is kept until the daily time.
        register.ListOut = false;
        await CycleAsync(server, start.AddMinutes(20), register, syncs: true, far);
        var synced = await CopyAsync(server, register);
        Assert.Equal((start.AddMinutes(20), 2, null), (synced.LastSuccessAt, synced.Count, synced.ErrorCode));
        await CycleAsync(server, start.AddMinutes(30), register, syncs: false, far);
        Assert.Equal(2, register.Lists);
        Assert.Equal(synced, await CopyAsync(server, register));
    }

    [Fact]
    public async Task ES13a_ES16_the_servers_settings_decide_when_a_sync_runs_and_which_list_it_takes()
    {
        // [SCENARIO] ES16 and ES13a through the settings: EInvoicing:RegisterSyncAt 13:00 and EInvoicing:SmallestRegister
        // 400. The copy of 1,000 numbers is from yesterday 13:30; the list has 499 now. The channel's environment is part
        // of the copy's key.
        var server = await ServerAsync() with { Environment = EInvoiceEnvironments.Test };
        var noon = new DateTimeOffset(server.Clock.Now.UtcDateTime.Date.AddDays(1).AddHours(12), TimeSpan.Zero);
        await CompanyAsync(server, Fake);
        var register = new RegisterOperator(Fake, EInvoiceEnvironments.Test) { Listed = Numbers(499) };
        await using (var source = NpgsqlDataSource.Create(server.Database))
        {
            await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);
            await new PostgresEInvoiceReceiverStore(source).ReplaceAsync(Fake, EInvoiceEnvironments.Test, Numbers(1_000), noon.AddHours(-22.5), Ct);
        }

        string[] settings = ["--EInvoicing:RegisterSyncAt=13:00", "--EInvoicing:SmallestRegister=400"];
        await CycleAsync(server, noon, register, syncs: false, settings);
        Assert.Equal(0, register.Lists);

        await CycleAsync(server, noon.AddHours(1), register, syncs: true, settings);

        Assert.Equal(1, register.Lists);
        Assert.Equal(new EInvoiceRegisterStatus(noon.AddHours(1), noon.AddHours(1), 499, null, null), await CopyAsync(server, register));
    }

    // ---- ES22, ES25, ES26, ES29d: the hosted send subscriber ---------------------------------------------------------------------

    [Fact]
    public async Task ES22_a_posting_waits_in_the_database_for_the_first_list_and_is_sent_once_after_a_restart()
    {
        // [SCENARIO] ES20 and ES22: SI-1 is posted with auto-send on, before any list was read.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake, autoSend: true);
        await InvoiceAsync(server, company, send: false);
        var register = new RegisterOperator(Fake) { Listed = ["10000001"], ListOut = true };
        await using (var app = await StartedAsync(server, [register]))
        {
            await UntilAsync(async () => (await RowsAsync(server)).Count == 1, "SI-1 waiting in e_invoicing.send_wait", server);
            Assert.Equal(SalesStreams.Invoice(company, "SI-1"), Assert.Single(await RowsAsync(server)).Stream);
            Assert.Null(await OutboundAsync(server, company, "SI-1"));
        }

        register.ListOut = false;
        await using (var app = await StartedAsync(server, [register]))
        {
            await UntilAsync(async () => (await OutboundAsync(server, company, "SI-1"))?.Status == OutboundEInvoiceStatus.Sent, "SI-1 sent", server, tick: true);
        }

        Assert.Equal(["SI-1"], register.Tried);
        Assert.Equal(0, register.Checks); // the copy was asked, not the operator
        Assert.Empty(await RowsAsync(server));
    }

    [Fact]
    public async Task ES25_the_subscriber_goes_on_past_a_send_that_waits_and_rounds_never_run_beside_it()
    {
        // [SCENARIO] ES25 and ES27: SI-1 and SI-2 are requested; the operator cannot be reached for SI-1.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        channel.Out["SI-1"] = true;
        await using var app = await StartedAsync(server, [channel]);

        await UntilAsync(async () => (await OutboundAsync(server, company, "SI-2"))?.Status == OutboundEInvoiceStatus.Sent, "SI-2 sent while SI-1 waits", server, tick: true);
        Assert.Equal(OutboundEInvoiceStatus.Requested, (await OutboundAsync(server, company, "SI-1"))!.Status);
        Assert.Equal(EInvoicingStreams.Outbound(company, EInvoiceDocumentTypes.SalesInvoice, "SI-1"), Assert.Single(await RowsAsync(server)).Stream);

        // "Never at the same time as an event from the log" (decision 11): a round is sending SI-1 and the operator has not
        // answered yet, when a person requests SI-3.
        var answer = channel.Hold("SI-1");
        channel.Out.Clear();
        await UntilAsync(() => Task.FromResult(channel.Holding), "a round sending SI-1", server, tick: true);
        await InvoiceAsync(server, company, send: true);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        Assert.DoesNotContain("SI-3", channel.Tried);
        answer.SetResult();

        await UntilAsync(async () => (await OutboundAsync(server, company, "SI-1"))!.Status == OutboundEInvoiceStatus.Sent, "SI-1 sent", server, tick: true);
        await UntilAsync(async () => (await OutboundAsync(server, company, "SI-3"))?.Status == OutboundEInvoiceStatus.Sent, "SI-3 sent", server, tick: true);
        Assert.Empty(await RowsAsync(server));
        Assert.Single(channel.KeysOf("SI-1").Distinct());
        Assert.True(channel.KeysOf("SI-1").Count >= 2, "SI-1 was tried before and after.");
    }

    [Fact]
    public async Task ES26_two_instances_try_a_waiting_send_once_between_them()
    {
        // [SCENARIO] Decision 11: "the instance that holds the send subscriber's lease goes through the due rows". Two
        // servers run on one database; the operator answers slowly, so two rounds at one time would both call it. SI-1 is
        // requested once its PDF is there: a try that finds no PDF yet counts as a failure without a call (decision 14a as
        // changed on 23 Dec 2026).
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: false);
        await RenderedAsync(server, company, "SI-1");
        await GivenAsync(server, company, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"));
        Operator[] channels = [new(Fake) { Takes = TimeSpan.FromMilliseconds(400) }, new(Fake) { Takes = TimeSpan.FromMilliseconds(400) }];
        foreach (var channel in channels)
        {
            channel.Out["SI-1"] = true;
        }

        await using var first = await StartedAsync(server, [channels[0]]);
        await using var second = await StartedAsync(server, [channels[1]]);
        await UntilAsync(async () => (await RowsAsync(server)) is [{ Failures: >= 3 }], "SI-1 tried three times", server, tick: true);

        await Task.Delay(TimeSpan.FromSeconds(2), Ct); // the clock stands still: a call under way ends, no new one starts
        Assert.Equal(Assert.Single(await RowsAsync(server)).Failures, channels.Sum(c => c.Tried.Count));
    }

    [Fact]
    public async Task ES29d_a_server_that_is_started_again_without_the_connection_ends_what_waits()
    {
        // [SCENARIO] ES29d with waiting rows and with new events: SI-1 is posted with auto-send on, SI-2 is requested; both
        // wait for the operator. Then the server starts without any connection, and SI-3 is requested.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake, autoSend: true);
        await InvoiceAsync(server, company, send: false);
        await SetUpAsync(server, company, Fake, autoSend: false);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        channel.Out["SI-1"] = true;
        channel.Out["SI-2"] = true;
        channel.ChecksOut = true;
        await using (var app = await StartedAsync(server, [channel]))
        {
            await UntilAsync(async () => (await RowsAsync(server)).Count == 2, "SI-1 and SI-2 waiting", server);
        }

        await InvoiceAsync(server, company, send: true);
        await using (var app = await StartedAsync(server, []))
        {
            await UntilAsync(async () => (await RowsAsync(server)).Count == 0 && (await OutboundAsync(server, company, "SI-3"))!.Status != OutboundEInvoiceStatus.Requested, "nothing waiting", server, tick: true);
        }

        var refused = await OutboundAsync(server, company, "SI-1");
        Assert.Equal((OutboundEInvoiceStatus.Refused, EInvoiceErrors.ChannelUnavailable), (refused!.Status, Assert.Single(refused.Refusal).Code));
        foreach (var number in new[] { "SI-2", "SI-3" })
        {
            var failed = await OutboundAsync(server, company, number);
            Assert.Equal((OutboundEInvoiceStatus.Failed, EInvoiceErrors.ChannelUnavailable), (failed!.Status, Assert.Single(failed.Attempts).Error?.Code));
        }
    }

    // ---- "Existing data": the application role --------------------------------------------------------------------------------

    [Fact]
    public async Task The_app_role_keeps_the_copies_and_the_waiting_sends_and_owns_no_table()
    {
        // [SCENARIO] "The application role gets the schema's usual grants": the server runs as the app role (no DDL) on a
        // database the deployment job migrated.
        var role = OwnedDatabase.NewAppRoleName();
        var db = await OwnedDatabase.CreateAsync(postgres);
        await using var owner = db.OwnerSource();
        await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword, pooling: true));
        var at = new DateTimeOffset(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

        var waiting = new PostgresEInvoiceWaitStore(app);
        var row = new EInvoiceWaiting(Tenant, StreamId.For("test", "SI-1"), 1, at, at.AddMinutes(1), 1, "connection refused");
        await waiting.SaveAsync(row, Ct);
        await waiting.SaveAsync(row with { Failures = 2 }, Ct);
        Assert.Equal([row with { Failures = 2 }], await waiting.ListAsync(Tenant, Ct));
        await waiting.RemoveAsync(Tenant, row.Stream, row.Version, Ct);
        Assert.Empty(await waiting.ListAsync(Tenant, Ct));

        var register = new PostgresEInvoiceReceiverStore(app);
        await using (var held = await register.TryLockAsync(Fake, EInvoiceEnvironments.Test, Ct))
        {
            Assert.NotNull(held);
            await register.ReplaceAsync(Fake, EInvoiceEnvironments.Test, ["10000001", "10000002"], at, Ct);
            await register.ReplaceAsync(Fake, EInvoiceEnvironments.Test, ["10000002"], at, Ct);
            await register.RecordFailureAsync(Fake, EInvoiceEnvironments.Test, new EInvoiceProblem("fake.closed", "Closed."), at.AddHours(1), Ct);
        }

        Assert.Equal(new EInvoiceRegisterStatus(at, at.AddHours(1), 1, "fake.closed", "Closed."), await register.StatusAsync(Fake, EInvoiceEnvironments.Test, Ct));
        Assert.Equal(
            "receiver,receiver_sync,send_wait",
            await OwnedDatabase.ScalarAsync(owner, "SELECT string_agg(tablename::text, ',' ORDER BY tablename) FROM pg_tables WHERE schemaname = 'e_invoicing' AND tableowner = $1 AND tablename IN ('receiver', 'receiver_sync', 'send_wait')", db.Owner));
    }

    // ---- The server ------------------------------------------------------------------------------------------------------------

    /// <summary>What outlives a start of the server: its database, its files and the time.</summary>
    private sealed record Server(string Database, string Blobs, ManualClock Clock)
    {
        /// <summary>The environment the module of the channel <see cref="Fake"/> names.</summary>
        public string Environment { get; init; } = EInvoiceEnvironments.Local;

        /// <summary>Everything the server logs, when a test wants to read it.</summary>
        public EverythingLogged? Logs { get; init; }
    }

    private async Task<Server> ServerAsync() =>
        new(await postgres.CreateDatabaseAsync(), Path.Combine(Path.GetTempPath(), "newday-e-invoice-seams-" + Guid.NewGuid().ToString("N")), new ManualClock(DateTimeOffset.UtcNow));

    /// <summary>The server as the composition root builds it, with these channel connections; not started.</summary>
    private static WebApplication Build(Server server, string environment, IReadOnlyList<IEInvoiceChannel> channels, params string[] settings)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                $"--environment={environment}",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={server.Database}",
                $"--{EInvoicingServer.PollIntervalKey}=00:00:01",
                $"--{EInvoicingServer.SubscriberIntervalKey}=00:00:00.200",
                "--Documents:PollInterval=00:00:00.200",
                $"--Storage:BlobRoot={server.Blobs}",
                .. environment == "Staging" ? [.. TestKeys.A.ToArgs(), "--Identity:SeedDevTenant=true"] : Array.Empty<string>(),
                .. settings,
            ],
            Modules(server.Environment));
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<TimeProvider>(server.Clock);
        builder.Services.AddSingleton<IPdfRenderer>(new FakePdf());
        if (server.Logs is { } logs)
        {
            builder.Logging.AddProvider(logs);
        }

        foreach (var channel in channels)
        {
            builder.Services.AddSingleton(channel);
        }

        return builder.Build();
    }

    /// <summary>Starts the server; what stopped the start, or null.</summary>
    private static async Task<Exception?> StartAsync(WebApplication app) =>
        await Record.ExceptionAsync(async () =>
        {
            app.MapNewDay();
            await app.StartAsync(Ct);
        });

    private static async Task<WebApplication> StartedAsync(Server server, IReadOnlyList<IEInvoiceChannel> channels, params string[] settings)
    {
        var app = Build(server, "Testing", channels, settings);
        var failure = await StartAsync(app);
        if (failure is not null)
        {
            await app.DisposeAsync();
            Assert.Fail("Test setup: the server must start, but " + failure);
        }

        return app;
    }

    /// <summary>
    /// Starts the server at a time and runs it for its first poll cycle: a new company on the channel <see cref="Other"/> is
    /// polled in it. With <paramref name="syncs"/> the register is synced in it as well; without, the rest of the cycle gets
    /// a few seconds in which that could happen.
    /// </summary>
    private static async Task CycleAsync(Server server, DateTimeOffset at, RegisterOperator register, bool syncs, params string[] settings)
    {
        server.Clock.Now = at;
        var polled = await CompanyAsync(server, Other);
        var other = new Operator(Other);
        await using var app = await StartedAsync(server, [register, other], settings);
        await UntilAsync(() => Task.FromResult(other.Fetched.ContainsKey(polled)), "a poll cycle", server);
        if (syncs)
        {
            await UntilAsync(async () => (await CopyAsync(server, register)).LastAttemptAt == at, "a sync of the register", server);
        }
        else
        {
            await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        }
    }

    private static IEnumerable<Exception> Causes(Exception? failure) => failure switch
    {
        null => [],
        AggregateException several => [several, .. several.InnerExceptions.SelectMany(Causes)],
        _ => [failure, .. Causes(failure.InnerException)],
    };

    /// <summary>Waits; with <paramref name="tick"/> ten seconds go by on the server's clock at every look. A round may wait a real minute.</summary>
    private static async Task UntilAsync(Func<Task<bool>> done, string what, Server server, bool tick = false)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(tick ? 240 : 60);
        while (!await done())
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not in time: {what}.");
            if (tick)
            {
                server.Clock.Now += TimeSpan.FromSeconds(10);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }

    // ---- What is in the database ---------------------------------------------------------------------------------------------------

    private static readonly Guid Customer = new("00000000-0000-4000-8000-0000000084a1");

    private static CommandContext Person(CompanyId company) =>
        new(Tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(TestContexts.Reason), SignedInAt: DateTimeOffset.UtcNow);

    private static async Task GivenAsync(Server server, CompanyId company, params Command[] commands)
    {
        await using var kernel = await PostgresKernel.CreateAsync(server.Database, Modules(server.Environment), new PostgresKernelOptions(), Ct);
        foreach (var command in commands)
        {
            var given = await kernel.ExecuteAsync(Person(company), CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }
    }

    /// <summary>A company with a customer 10000001 in its own country, set up for the channel.</summary>
    private static async Task<CompanyId> CompanyAsync(Server server, string channel, bool autoSend = false, bool receive = true)
    {
        var company = new CompanyId(Guid.NewGuid());
        await GivenAsync(
            server,
            company,
            new CreateCompany(Guid.NewGuid(), company.Value, "Demo", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo", "12345678", "EE123456780", new PostalAddress("Harbour street 1", PostalCode: "10117", City: "Tallinn")),
            new CreateCustomer(Guid.NewGuid(), Customer, "Acme", EstonianPostingGroups.Domestic, 14, "10000001", Address: "Harbour street 2", VatTreatment: PartyVatTreatment.Domestic, CountryCode: "EE"));
        await SetUpAsync(server, company, channel, autoSend, receive);
        return company;
    }

    private static Task SetUpAsync(Server server, CompanyId company, string channel, bool autoSend, bool receive = true) =>
        GivenAsync(server, company, new SetUpEInvoicing(Guid.NewGuid(), channel, FormatCode, autoSend, receive));

    /// <summary>Posts the company's next invoice (SI-1, SI-2, …) and, with <paramref name="send"/>, a person sends it.</summary>
    private static async Task InvoiceAsync(Server server, CompanyId company, bool send)
    {
        await using var kernel = await PostgresKernel.CreateAsync(server.Database, Modules(server.Environment), new PostgresKernelOptions(), Ct);
        var posted = await kernel.ExecuteAsync(
            Person(company),
            CommandPlan.Of(new PostSalesInvoice(Guid.NewGuid(), Customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)])),
            Ct);
        Assert.True(posted.Committed, "Test setup: the invoice must be posted, but got " + KernelJson.Canonical(posted.Errors));
        if (send)
        {
            var number = posted.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().Single().No;
            await GivenAsync(server, company, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, number));
        }
    }

    private static async Task<OutboundEInvoiceState?> OutboundAsync(Server server, CompanyId company, string number)
    {
        await using var kernel = await PostgresKernel.CreateAsync(server.Database, Modules(server.Environment), new PostgresKernelOptions(), Ct);
        return (await kernel.GetStateAsync(Tenant, EInvoicingStreams.Outbound(company, EInvoiceDocumentTypes.SalesInvoice, number), Ct))?.State as OutboundEInvoiceState;
    }

    private static async Task<IReadOnlyList<EInvoiceWaiting>> RowsAsync(Server server)
    {
        await using var source = NpgsqlDataSource.Create(server.Database);
        return await new PostgresEInvoiceWaitStore(source).ListAsync(Tenant, Ct);
    }

    private static async Task<EInvoiceRegisterStatus> CopyAsync(Server server, Operator channel)
    {
        await using var source = NpgsqlDataSource.Create(server.Database);
        return await new PostgresEInvoiceReceiverStore(source).StatusAsync(channel.Code, channel.Environment, Ct);
    }

    private static string[] Numbers(int count) => [.. Enumerable.Range(10_000_000, count).Select(n => n.ToString(CultureInfo.InvariantCulture))];

    // ---- Fakes ---------------------------------------------------------------------------------------------------------------------

    /// <summary>A clock the test moves, to whole microseconds as PostgreSQL keeps them; timers stay real.</summary>
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks / 10 * 10;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks / 10 * 10);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The channels <c>fake</c> and <c>other</c> and the format <c>test-json</c>, which only writes.</summary>
    private sealed class TestProviders(string environment) : IModule, IEInvoiceProviderSource
    {
        public string Name => "test.e-invoice-seams";

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [new JsonFormat()];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [new(Fake, [FormatCode], Sends: true, Receives: true) { Environment = environment }, new(Other, [FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Local }];
    }

    private sealed class JsonFormat : IEInvoiceFormat
    {
        public string Code => FormatCode;

        public string MediaType => "application/json";

        public string FileExtension => ".json";

        public bool Recognizes(ReadOnlySpan<byte> content) => false;

        public IReadOnlyList<TypedError> Validate(EInvoice invoice) => [];

        public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context) => Encoding.UTF8.GetBytes(context.FileId + KernelJson.Canonical(invoice));

        public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content) => new(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, "This format only writes.")]);
    }

    private sealed class FakePdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
    }

    /// <summary>
    /// An operator that notes every call before it answers. It can be out for single documents and for receiver checks, take
    /// its time, and hold its answer about one document.
    /// </summary>
    private class Operator(string code, string environment = EInvoiceEnvironments.Local) : IEInvoiceChannel
    {
        private readonly ConcurrentQueue<(string DocumentNo, Guid Key)> _tried = new();
        private readonly ConcurrentDictionary<string, bool> _answered = new(StringComparer.Ordinal);
        private (string DocumentNo, TaskCompletionSource Answer)? _hold;
        private int _calls;
        private int _checks;

        public string Code => code;

        public string Environment => environment;

        /// <summary>The documents a send of which cannot reach the operator.</summary>
        public ConcurrentDictionary<string, bool> Out { get; } = new(StringComparer.Ordinal);

        public bool ChecksOut { get; set; }

        /// <summary>What every send throws; null when it gets through.</summary>
        public Func<Exception>? Fault { get; set; }

        /// <summary>How long a send takes.</summary>
        public TimeSpan Takes { get; init; }

        /// <summary>A held send has arrived.</summary>
        public bool Holding { get; private set; }

        /// <summary>Every call, whatever it was about.</summary>
        public int Calls => _calls;

        public int Checks => _checks;

        /// <summary>The documents a send was tried of, in order.</summary>
        public IReadOnlyList<string> Tried => [.. _tried.Select(t => t.DocumentNo)];

        public ConcurrentDictionary<CompanyId, int> Fetched { get; } = new();

        public IReadOnlyList<Guid> KeysOf(string number) => [.. _tried.Where(t => t.DocumentNo == number).Select(t => t.Key)];

        public bool Answered(string number) => _answered.ContainsKey(number);

        /// <summary>From now on a send of the document waits until the returned source is completed.</summary>
        public TaskCompletionSource Hold(string number)
        {
            var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hold = (number, answer);
            return answer;
        }

        public async Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(message);
            Called();
            _tried.Enqueue((message.DocumentNo, message.MessageKey));
            await Task.Delay(Takes, cancellationToken);
            if (Fault is { } fault)
            {
                throw fault();
            }

            if (Out.ContainsKey(message.DocumentNo))
            {
                throw new EInvoiceChannelUnavailableException("connection refused");
            }

            if (_hold is { } hold && hold.DocumentNo == message.DocumentNo)
            {
                Holding = true;
                await hold.Answer.Task.WaitAsync(cancellationToken);
            }

            _answered[message.DocumentNo] = true;
            return EInvoiceSendResult.Ok("msg-" + message.DocumentNo);
        }

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
        {
            Called();
            return Task.FromResult<EInvoiceDeliveryReport?>(null);
        }

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default)
        {
            Called();
            Interlocked.Increment(ref _checks);
            return ChecksOut ? throw new EInvoiceChannelUnavailableException("connection refused") : Task.FromResult(true);
        }

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(account);
            Called();
            Fetched.AddOrUpdate(account.Company, 1, (_, n) => n + 1);
            return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
        }

        protected void Called() => Interlocked.Increment(ref _calls);
    }

    /// <summary>An operator with a receiver register of the companies of its own country.</summary>
    private sealed class RegisterOperator(string code, string environment = EInvoiceEnvironments.Local) : Operator(code, environment), IEInvoiceReceiverRegister
    {
        private int _lists;

        public IReadOnlyList<string> Listed { get; init; } = [];

        /// <summary>The list cannot be read.</summary>
        public bool ListOut { get; set; }

        /// <summary>What a listing throws; null when it gets through.</summary>
        public Func<Exception>? ListFault { get; set; }

        public int Lists => _lists;

        public Task<IReadOnlyList<string>> ListReceiversAsync(CancellationToken cancellationToken = default)
        {
            Called();
            Interlocked.Increment(ref _lists);
            if (ListFault is { } fault)
            {
                throw fault();
            }

            return ListOut ? throw new EInvoiceChannelUnavailableException("connection refused") : Task.FromResult(Listed);
        }

        public string? NumberOf(EInvoiceParty buyer)
        {
            ArgumentNullException.ThrowIfNull(buyer);
            return buyer.Address?.CountryCode == "EE" ? buyer.RegistrationNumber : null;
        }
    }
}
