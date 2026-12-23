using System.Globalization;
using System.Text;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec company-time-zone section 7 (#316), e-invoicing part (Z30–Z33): the e-invoice file's date is the send
/// request's commit instant read in the company's zone (<c>CompanyTime.Today</c>), the UTC date for a company without
/// one, and never the worker's clock. The test format writes <c>fileDate</c> into its envelope, so the bytes the channel
/// got show the date the worker chose.
/// </summary>
public sealed class CompanyDateTests
{
    /// <summary>22:30 UTC on 9 Nov 2026: 00:30 on 10 Nov in Tallinn (UTC+2 in winter).</summary>
    private static readonly DateTimeOffset LateEvening = new(2026, 11, 9, 22, 30, 0, TimeSpan.Zero);

    /// <summary>05:30 UTC on 10 Nov 2026: 21:30 on 9 Nov in Los Angeles.</summary>
    private static readonly DateTimeOffset EarlyMorning = new(2026, 11, 10, 5, 30, 0, TimeSpan.Zero);

    private static readonly DateOnly Nov9 = new(2026, 11, 9);

    private static readonly DateOnly Nov10 = new(2026, 11, 10);

    /// <summary>
    /// A rig with the company (<paramref name="company"/>; null for the company as stored before #225, without a zone),
    /// the pack, profile, C, V, e-invoicing set up and SI-1 posted and rendered at <see cref="Start"/>; then the clock
    /// moves to <paramref name="sendAt"/> and SI-1 is sent. Returns the rig and the send request.
    /// </summary>
    private static async Task<(EInvoicingRig Rig, RecordedEvent Request)> RequestedAtAsync(DateTimeOffset sendAt, CreateCompany? company)
    {
        var clock = new TestClock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        if (company is null)
        {
            kernel.Seed(
                FinanceStreams.Company(Company),
                new CompanyCreated(Company.Value, CompanyName, CompanyRegNo, "EUR", 2, "EE", new DateOnly(2026, 1, 1)));
            Given(kernel, Person, new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));
        }
        else
        {
            Given(kernel, Person, company);
        }

        Given(kernel, Person, ApplyPack(), BankLhv(), DocumentProfile(), Profile(), NewCustomer(), NewVendorV(), SetUp(), Si1()); // #282: the seller prints bank account LHV
        var rig = new EInvoicingRig(kernel, clock);
        await rig.RenderFromAsync();

        clock.Now = sendAt;
        RunOk(kernel, Send());
        var request = rig.Logged<EInvoiceSendRequested>();
        Assert.Equal(sendAt, request.CommittedAt);
        return (rig, request);
    }

    /// <summary>The <c>fileDate</c> the test format wrote into the bytes the channel got.</summary>
    private static DateOnly FileDateOf(EInvoiceOutboundMessage message)
    {
        var envelope = JsonElement.Parse(Encoding.UTF8.GetString(message.Content.Span));
        var fileDate = envelope.EnumerateObject().Single(p => string.Equals(p.Name, "fileDate", StringComparison.OrdinalIgnoreCase)).Value.GetString();
        return DateOnly.ParseExact(fileDate!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static async Task<DateOnly> SentFileDateAsync(EInvoicingRig rig, RecordedEvent request)
    {
        var outcome = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Sent, outcome.Kind);
        return FileDateOf(Assert.Single(rig.Channel.Sends));
    }

    [Fact]
    public async Task Z30_an_e_invoice_sent_at_00_30_in_Tallinn_carries_the_Tallinn_date()
    {
        // [SCENARIO] Z30 (#316): the demo company (EE -> Europe/Tallinn) sends at 22:30 UTC on 9 Nov, already 10 Nov in
        // Tallinn. Before #316 the file date was the UTC date of the commit (9 Nov).
        var (rig, request) = await RequestedAtAsync(LateEvening, NewCompany());
        Assert.Equal("Europe/Tallinn", rig.Kernel.State<CompanyState>(FinanceStreams.Company(Company))!.TimeZone);

        var fileDate = await SentFileDateAsync(rig, request);

        Assert.Equal(Nov10, fileDate);
        // The stored and sent bytes are exactly the format's output for that context.
        var expected = new TestJsonFormat().Serialize(Si1Model(), new EInvoiceSerializeContext(EInvoiceOutboundWorker.FileId(Tenant, request), Nov10));
        Assert.Equal(expected, rig.Channel.Sends[0].Content.ToArray());
        Assert.Equal(expected, await rig.Content.ReadAsync(Tenant, Company, Sha256(expected), Ct));
    }

    [Fact]
    public async Task Z30_a_retry_after_a_crash_sends_the_same_bytes_with_the_Tallinn_date()
    {
        // [SCENARIO] Z30 with N25: the first delivery's record fails after the channel took the message; the retry
        // serializes again and must send the same bytes, so the date may not depend on when the worker runs.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1());
        var crashing = new CrashingKernel(kernel);
        var rig = new EInvoicingRig(kernel, clock, crashing);
        await rig.RenderFromAsync();
        clock.Now = LateEvening;
        RunOk(kernel, Send());
        var request = rig.Logged<EInvoiceSendRequested>();

        await Assert.ThrowsAnyAsync<Exception>(() => rig.Outbound.HandleAsync(request, Ct));
        clock.Now = LateEvening.AddHours(3); // 03:30 on 10 Nov in Tallinn, 01:30 UTC on 10 Nov
        var retry = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Sent, retry.Kind);
        Assert.Equal(2, rig.Channel.Sends.Count);
        Assert.Equal(rig.Channel.Sends[0].Content.ToArray(), rig.Channel.Sends[1].Content.ToArray());
        Assert.Equal(Nov10, FileDateOf(rig.Channel.Sends[1]));
    }

    [Fact]
    public async Task Z31_a_company_without_a_zone_keeps_the_UTC_date()
    {
        // [SCENARIO] Z31, open question 4: the company stored before #225 has no zone -> the UTC date, 9 Nov.
        var (rig, request) = await RequestedAtAsync(LateEvening, null);
        Assert.Null(rig.Kernel.State<CompanyState>(FinanceStreams.Company(Company))!.TimeZone);

        Assert.Equal(Nov9, await SentFileDateAsync(rig, request));
    }

    [Fact]
    public async Task Z32_a_company_west_of_UTC_carries_its_own_earlier_date()
    {
        // [SCENARIO] Z32: Los Angeles at 05:30 UTC on 10 Nov is 21:30 on 9 Nov; the UTC date would be 10 Nov.
        var (rig, request) = await RequestedAtAsync(EarlyMorning, NewCompany() with { TimeZone = "America/Los_Angeles" });

        Assert.Equal(Nov9, await SentFileDateAsync(rig, request));
    }

    [Fact]
    public async Task Z32_the_zone_is_the_one_the_company_had_at_the_request()
    {
        // [SCENARIO] Z32, open question 15 (coordinator after review): the request snapshots the zone. A Tallinn company
        // asks at 05:30 UTC on 10 Nov (10 Nov in Tallinn), then moves to Los Angeles (still 9 Nov there) before the
        // worker sends: the file keeps the date of the request in Tallinn.
        var (rig, request) = await RequestedAtAsync(EarlyMorning, NewCompany());
        RunOk(rig.Kernel, new SetCompanyTimeZone(Id(), "America/Los_Angeles"));

        Assert.Equal(Nov10, await SentFileDateAsync(rig, request));
    }

    // --- Z40: the request records the zone ------------------------------------------------------------------------

    [Theory]
    [InlineData("tallinn", "Europe/Tallinn")]
    [InlineData("los-angeles", "America/Los_Angeles")]
    [InlineData("none", "UTC")]
    public async Task Z40_the_send_request_records_the_companys_zone_and_UTC_when_it_has_none(string company, string expected)
    {
        // [SCENARIO] Z40: e-invoice.send reads the company in its plan and snapshots the zone on the event; a company
        // without a zone records UTC, so a recorded null only ever means "requested before #316".
        var (_, request) = await RequestedAtAsync(LateEvening, company switch
        {
            "tallinn" => NewCompany(),
            "los-angeles" => NewCompany() with { TimeZone = "America/Los_Angeles" },
            _ => null,
        });

        Assert.Equal(expected, ((EInvoiceSendRequested)request.Event).TimeZone);
    }

    [Fact]
    public void Z40_the_simulation_shows_the_same_zone_and_writes_nothing()
    {
        // [INVARIANT] Simulate equals execute (design rule 3), the snapshot included.
        var kernel = NewKernel(new TestClock(LateEvening), SetUp(), Si1());
        var log = kernel.Log.Count;
        var send = Send();

        var simulated = kernel.Simulate(Person, CommandPlan.Of(send));

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal("Europe/Tallinn", OneEvent<EInvoiceSendRequested>(simulated).TimeZone);
        var executed = RunOk(kernel, send);
        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
    }

    [Fact]
    public async Task Z40_a_retry_after_a_crash_and_a_zone_change_sends_identical_bytes()
    {
        // [SCENARIO] Z40 with N25: the first delivery crashes after the channel took the message; the company then moves
        // to Los Angeles; the retry must send byte for byte what the channel already has (10 Nov, the Tallinn date).
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1());
        var rig = new EInvoicingRig(kernel, clock, new CrashingKernel(kernel));
        await rig.RenderFromAsync();
        clock.Now = LateEvening;
        RunOk(kernel, Send());
        var request = rig.Logged<EInvoiceSendRequested>();
        await Assert.ThrowsAnyAsync<Exception>(() => rig.Outbound.HandleAsync(request, Ct));

        RunOk(kernel, new SetCompanyTimeZone(Id(), "America/Los_Angeles"));
        var retry = await rig.Outbound.HandleAsync(request, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Sent, retry.Kind);
        Assert.Equal(2, rig.Channel.Sends.Count);
        Assert.Equal(rig.Channel.Sends[0].Content.ToArray(), rig.Channel.Sends[1].Content.ToArray());
        Assert.Equal(Nov10, FileDateOf(rig.Channel.Sends[1]));
    }

    [Fact]
    public async Task Z40_a_request_recorded_before_316_without_a_zone_keeps_the_UTC_date()
    {
        // [SCENARIO] Z40: a request stored before #316 has no zone; it was (and is) serialized with the UTC date, even
        // though the company now has Europe/Tallinn, so its retries send what was sent before.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(), Si1());
        var rig = new EInvoicingRig(kernel, clock);
        await rig.RenderFromAsync();
        clock.Now = LateEvening;
        kernel.Seed(Outbound(), new EInvoiceSendRequested(Si, "SI-1", 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Si1Model(), Environment: EInvoiceEnvironments.Local));
        var request = rig.Logged<EInvoiceSendRequested>();
        Assert.Equal(LateEvening, request.CommittedAt);

        Assert.Equal(Nov9, await SentFileDateAsync(rig, request));
    }

    [Fact]
    public async Task Z33_a_late_delivery_still_carries_the_date_of_the_request_not_the_workers_clock()
    {
        // [SCENARIO] Z33: the worker runs on 11 Nov at 08:00 UTC; the file date is the request's commit date in Tallinn
        // (10 Nov), not "today" at the worker (11 Nov) and not the UTC commit date (9 Nov).
        var (rig, request) = await RequestedAtAsync(LateEvening, NewCompany());
        rig.Clock.Now = new DateTimeOffset(2026, 11, 11, 8, 0, 0, TimeSpan.Zero);

        Assert.Equal(Nov10, await SentFileDateAsync(rig, request));
    }
}

/// <summary>Z30 on the PostgreSQL kernel (Testcontainers; needs Docker): auto-send after a posting at 22:30 UTC.</summary>
public sealed class CompanyDatePostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Z30_on_postgres_an_auto_sent_e_invoice_at_00_30_in_Tallinn_carries_the_Tallinn_date()
    {
        // [SCENARIO] Z30 on PostgreSQL: the worker learns the zone from committed state on the real kernel.
        var at = new DateTimeOffset(2026, 11, 9, 22, 30, 0, TimeSpan.Zero);
        await using var pg = await NewDay.Kernel.Postgres.PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), AllModules(), new NewDay.Kernel.Postgres.PostgresKernelOptions { Time = new FixedClock(at) }, Ct);
        var si1 = Si1();
        foreach (var command in Basics(SetUp(autoSend: true), si1))
        {
            // #282: bank account and seller changes need a recent sign-in.
            var given = await pg.ExecuteAsync(Person with { SignedInAt = at }, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var channel = new FakeChannel();
        var worker = new EInvoiceOutboundWorker(pg, pg, new ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, new EInvoiceWorkerOptions(AttachPdf: false));
        var posting = Assert.Single(await pg.FindEventsAsync(Tenant, [si1.CommandId], Ct), e => e.Event is NewDay.Modules.Sales.SalesInvoicePosted);
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await worker.HandleAsync(posting, Ct)).Kind);
        var request = Assert.Single(await pg.ReadStreamAsync(Tenant, Outbound(), Ct), e => e.Event is EInvoiceSendRequested);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await worker.HandleAsync(request, Ct)).Kind);

        var envelope = JsonElement.Parse(Encoding.UTF8.GetString(Assert.Single(channel.Sends).Content.Span));
        var fileDate = envelope.EnumerateObject().Single(p => string.Equals(p.Name, "fileDate", StringComparison.OrdinalIgnoreCase)).Value.GetString();
        Assert.Equal("2026-11-10", fileDate);
    }
}
