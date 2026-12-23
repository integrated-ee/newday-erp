using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, scenarios 1 (ES1–ES3, ES6, ES7) and decisions 1–3: the environment a channel
/// talks to, the live guard, and how ids of a test service are kept apart from live ones. ES4 and ES5 start a server and
/// are in the host tests; ES8 is in LocalOperatorRegistrationTests.
/// </summary>
public sealed class ChannelEnvironmentTests
{
    private const string AllowLive = "EInvoicing:AllowLive";

    [Fact]
    public void ES1_a_channel_written_before_this_change_is_local_reports_status_and_gives_no_document_id()
    {
        // [SCENARIO] ES1: FakeChannel implements none of the new members, as every channel written before this change.
        IEInvoiceChannel channel = new FakeChannel();

        Assert.Equal("local", channel.Environment);
        Assert.True(channel.ReportsStatus);
        Assert.Null(channel.DocumentId(new EInvoiceDocumentIdRequest(new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, CompanyVatNo), EInvoiceKind.Invoice, Si, "SI-1", 1)));
    }

    [Fact]
    public void The_environments_are_local_test_and_live() =>
        Assert.Equal(("local", "test", "live"), (EInvoiceEnvironments.Local, EInvoiceEnvironments.Test, EInvoiceEnvironments.Live));

    [Theory]
    [InlineData(false, "Staging", false)]
    [InlineData(false, "Production", false)]
    [InlineData(true, "Development", true)]
    [InlineData(true, "Testing", true)]
    [InlineData(true, "development", true)] // host environment names have no case in .NET
    public void ES2_a_live_channel_is_refused_without_the_setting_and_always_in_development_and_testing(bool allowLive, string host, bool namesTheHost)
    {
        // [SCENARIO] ES2: the error names the setting; when the setting would allow it, it also names the host environment.
        var error = Assert.Throws<InvalidOperationException>(() => EInvoiceLiveGuard.Check("live", allowLive, host));

        Assert.Contains(AllowLive, error.Message, StringComparison.Ordinal);
        if (namesTheHost)
        {
            Assert.Contains(host, error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("live", true, "Staging")]
    [InlineData("live", true, "Production")]
    [InlineData("test", false, "Staging")]
    [InlineData("test", false, "Production")]
    [InlineData("test", false, "Development")]
    [InlineData("test", false, "Testing")]
    [InlineData("local", false, "Staging")]
    [InlineData("local", false, "Production")]
    [InlineData("local", false, "Development")]
    [InlineData("local", false, "Testing")]
    public void ES3_an_allowed_live_channel_and_every_other_channel_pass(string channelEnvironment, bool allowLive, string host) =>
        Assert.Null(Record.Exception(() => EInvoiceLiveGuard.Check(channelEnvironment, allowLive, host)));

    // ---- ES6: received messages ----------------------------------------------------------------------------------

    private static EInvoiceInboundWorker Inbound(InMemoryKernel kernel, TestClock clock, SeamChannel channel) =>
        new(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, clock);

    [Fact]
    public async Task ES6_a_test_message_never_hides_a_live_one_with_the_same_id()
    {
        // [SCENARIO] ES6: message 7 from the test service, then the server is started with the live service, which offers
        // another invoice as 7.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp());
        var test = new SeamChannel(clock, "test");
        test.Inbox.Add(new EInvoiceInboundMessage("7", Bytes(D1("A-1001"), "test-7"), null));
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await Inbound(kernel, clock, test).PollAsync(Company, Ct)).Kind);

        clock.Advance(TimeSpan.FromMinutes(10));
        var live = new SeamChannel(clock, "live");
        live.Inbox.Add(new EInvoiceInboundMessage("7", Bytes(D1("B-2002"), "live-7"), null));
        Assert.Equal(EInvoiceOutcomeKind.Received, Assert.Single(await Inbound(kernel, clock, live).PollAsync(Company, Ct)).Kind);

        var received = Logged<EInvoiceReceived>(kernel);
        Assert.Equal([("test:7", "A-1001"), ("7", "B-2002")], received.Select(r => (r.MessageId, r.Invoice!.Number)).ToArray());
        Assert.NotEqual(received[0].InboundId, received[1].InboundId);
        Assert.Equal(EInvoiceInboundWorker.InboundId(Tenant, Company, FakeChannel.ChannelCode, "7"), received[1].InboundId);
    }

    [Theory]
    [InlineData("test", "test:7")]
    [InlineData("live", "7")]
    [InlineData("local", "7")]
    public async Task ES6_a_message_that_is_listed_again_is_known_by_the_id_it_was_stored_under(string environment, string storedAs)
    {
        // [SCENARIO] ES6 with N38: a channel without "mark as read" lists the message again; it is recorded once.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp());
        var channel = new SeamChannel(clock, environment);
        channel.Inbox.Add(new EInvoiceInboundMessage("7", Bytes(D1("A-1001"), "f-7"), null));
        var inbound = Inbound(kernel, clock, channel);

        await inbound.PollAsync(Company, Ct);
        clock.Advance(TimeSpan.FromMinutes(10));
        var again = await inbound.PollAsync(Company, Ct);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyReceived, Assert.Single(again).Kind);
        Assert.Equal(storedAs, Assert.Single(Logged<EInvoiceReceived>(kernel)).MessageId);
    }

    // ---- ES7: sent messages --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("test")]
    [InlineData("live")]
    public async Task ES7_a_sent_message_keeps_the_channels_id_and_the_attempt_shows_the_environment(string environment)
    {
        // [SCENARIO] ES7: the record outbound-e-invoice, which screens and agents read.
        var clock = new TestClock(Start);
        var kernel = NewCompanyKernelIn(environment, clock, SetUp(), Customer(Buyer1, "Beta AS", "10000001", country: Home), InvoiceTo(Buyer1), Send());
        var rig = new SendRig(kernel, clock, new SeamChannel(clock, environment) { MessageId = _ => "abc" });

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(kernel), Ct)).Kind);

        var sent = Assert.Single(Logged<EInvoiceSent>(kernel));
        Assert.Equal(("abc", environment), (sent.MessageId, sent.Environment));
        var attempt = Assert.Single((await ViewAsync(kernel)).Attempts);
        Assert.Equal(("abc", environment, "sent"), (attempt.MessageId, attempt.Environment, attempt.Status));
    }

    [Fact]
    public async Task ES7_an_attempt_recorded_before_the_environment_was_kept_shows_none()
    {
        // [SCENARIO] "Existing data": stored events read with null for the new members; New Day does not guess.
        var kernel = NewKernel(new TestClock(Start), SetUp(), Si1(), Send(), SetupAndSendTests.Sent(1));

        var attempt = Assert.Single((await ViewAsync(kernel)).Attempts);

        Assert.Equal(("msg-1", (string?)null, "sent"), (attempt.MessageId, attempt.Environment, attempt.Status));
    }

    [Fact]
    public void ES7_the_command_that_records_a_send_keeps_the_environment()
    {
        // [SCENARIO] ES7 at the command level; the DSL also checks that simulate says the same.
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(SetupAndSendTests.Sent(1) with { Environment = "test" });

        result.ThenEventsIn(Outbound(), new EInvoiceSent(Si, "SI-1", 1, new string('a', 64), 120, "SI-1.json", "msg-1", false, "test"));
        Assert.Equal("test", Assert.Single(OutboundState(result.Kernel)!.Attempts).Environment);
    }
}
