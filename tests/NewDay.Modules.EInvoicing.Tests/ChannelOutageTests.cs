using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 11 as the orchestrator read it on 22 Dec 2026: an outage ends a round for
/// its own channel only, and an event the log delivers again leaves its waiting row as it is. Two channels are connected, one
/// company sends through both or two companies through one each.
/// </summary>
public sealed class ChannelOutageTests
{
    private const string Second = "second";

    private static readonly DateTimeOffset T = Start;

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-4000-8000-000000084cb2"));

    private static readonly CommandContext PersonB = Person with { Company = CompanyB };

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>A second channel beside <c>fake</c>, for the same format.</summary>
    private sealed class SecondChannel : IModule, IEInvoiceProviderSource
    {
        public string Name => "test.second-e-invoice-channel";

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [new(Second, [TestJsonFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Local }];
    }

    private static InMemoryKernel TwoChannelKernel(TestClock clock) => new(ModuleCatalog.Build([.. AllModules(), new SecondChannel()]), clock);

    private static SetUpEInvoicing Through(string channel, bool autoSend = false) => SetUp(autoSend) with { Channel = channel };

    private static CreateCustomer Buyer() => Customer(Buyer1, "Acme", "10000001", country: Home);

    /// <summary>The newest event of a kind that is about a company's document.</summary>
    private static RecordedEvent EventOf<T>(InMemoryKernel kernel, CompanyId company, Func<T, bool>? where = null)
        where T : Event =>
        kernel.Log.Last(e => e.Event is T t && e.Stream.Key.StartsWith(company.Value.ToString("D"), StringComparison.Ordinal) && (where?.Invoke(t) ?? true));

    [Fact]
    public async Task An_outage_of_one_channel_does_not_hold_up_the_documents_of_another()
    {
        // [SCENARIO] ES26a, "the round ends for that channel": the odd invoices go through "fake", the even ones through
        // "second", and all four wait. In the next round "fake" is still out and "second" is not: SI-1 is the only call to
        // "fake", SI-3 is not tried, and SI-2 and SI-4, which come after that failure, go out.
        var clock = new TestClock(T);
        var kernel = TwoChannelKernel(clock);
        Given(
            kernel,
            Person,
            Company0(
                Buyer(),
                Through(FakeChannel.ChannelCode), InvoiceTo(Buyer1), Send("SI-1"),
                Through(Second), InvoiceTo(Buyer1), Send("SI-2"),
                Through(FakeChannel.ChannelCode), InvoiceTo(Buyer1), Send("SI-3"),
                Through(Second), InvoiceTo(Buyer1), Send("SI-4")));
        var fake = new SeamChannel(clock);
        var second = new SeamChannel(clock, code: Second);
        var rig = new SendRig(kernel, clock, fake);
        rig.Restart([fake, second]);
        fake.GoDown();
        second.GoDown("timeout after 120 s");
        foreach (var number in new[] { "SI-1", "SI-2", "SI-3", "SI-4" })
        {
            Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(kernel, number))).Kind);
        }

        // Each channel was called once and is paused on its own.
        Assert.Equal((1, 1), (fake.Calls.Count, second.Calls.Count));
        second.ComeUp();
        clock.Advance(Minutes(1));

        var round = await rig.RoundAsync();

        Assert.Equal(
            [("SI-1", EInvoiceOutcomeKind.Waiting), ("SI-2", EInvoiceOutcomeKind.Sent), ("SI-4", EInvoiceOutcomeKind.Sent)],
            round.Select(o => (o.DocumentNo, o.Kind)).Order());
        Assert.Equal(["SI-1", "SI-1"], fake.SentNumbers);
        Assert.Equal(["SI-2", "SI-2", "SI-4"], second.SentNumbers);

        // The one that was tried moved on; the one the round did not get to is as it was and is tried in the next round.
        Assert.Equal((2, T + Minutes(3)), await FailuresAndNextAsync("SI-1"));
        Assert.Equal((1, T + Minutes(1)), await FailuresAndNextAsync("SI-3"));
        Assert.Equal(2, (await rig.RowsAsync()).Count);

        fake.ComeUp();
        await rig.RoundsUntilAsync(T + Minutes(5));
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(["SI-1", "SI-2", "SI-3", "SI-4"], Logged<EInvoiceSent>(kernel).Select(s => s.DocumentNo).Order(StringComparer.Ordinal));

        async Task<(int Failures, DateTimeOffset NextAt)> FailuresAndNextAsync(string number)
        {
            var row = await rig.RowAsync(Request(kernel, number));
            Assert.NotNull(row);
            return (row.Failures, row.NextAt);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_outage_of_one_channel_gives_up_only_its_own_documents_after_24_hours(bool automatic)
    {
        // [SCENARIO] ES26a, "rows that have waited 24 hours": both rows have waited 24 hours. The one whose channel is still out
        // is given up on its document; the other goes out in the same round, although it comes second.
        var clock = new TestClock(T);
        var kernel = TwoChannelKernel(clock);
        GivenCompanyB(kernel, Through(Second, automatic));
        Given(kernel, Person, Company0(Buyer(), Through(FakeChannel.ChannelCode, automatic), InvoiceTo(Buyer1)));
        Given(kernel, PersonB, InvoiceTo(Buyer1));
        if (!automatic)
        {
            Given(kernel, Person, Send());
            Given(kernel, PersonB, Send());
        }

        var fake = new SeamChannel(clock);
        var second = new SeamChannel(clock, code: Second);
        var rig = new SendRig(kernel, clock, fake);
        rig.Restart([fake, second]);
        var (a, b) = automatic
            ? (EventOf<SalesInvoicePosted>(kernel, Company), EventOf<SalesInvoicePosted>(kernel, CompanyB))
            : (EventOf<EInvoiceSendRequested>(kernel, Company), EventOf<EInvoiceSendRequested>(kernel, CompanyB));
        await rig.GivenRowAsync(a, T, T + TimeSpan.FromHours(24), failures: 90);
        await rig.GivenRowAsync(b, T.AddSeconds(1), T + TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1), failures: 90);
        fake.GoDown();
        clock.Now = T + TimeSpan.FromHours(24) + Minutes(1);

        var round = await rig.RoundAsync();

        Assert.Equal(
            automatic ? [EInvoiceOutcomeKind.AutoSendRefused, EInvoiceOutcomeKind.Requested] : [EInvoiceOutcomeKind.Failed, EInvoiceOutcomeKind.Sent],
            round.Select(o => o.Kind));
        Assert.Equal((1, 1), (fake.Calls.Count, second.Calls.Count));
        Assert.Empty(await rig.RowsAsync());

        // Each ending is in its own company, under the same document number.
        Assert.Equal(automatic ? OutboundEInvoiceStatus.Refused : OutboundEInvoiceStatus.Failed, StatusOf(kernel, Company));
        Assert.Equal(automatic ? OutboundEInvoiceStatus.Requested : OutboundEInvoiceStatus.Sent, StatusOf(kernel, CompanyB));
    }

    [Fact]
    public async Task The_same_document_number_of_two_companies_waits_and_is_sent_apart()
    {
        // [SCENARIO] ES29i. [INVARIANT] Company isolation: two companies of one tenant each request their own SI-1 through the
        // same channel. The rows are two, and each company's file goes out once, from its own account and under its own key.
        var clock = new TestClock(T);
        var kernel = TwoChannelKernel(clock);
        Given(kernel, Person, Company0(Buyer(), Through(FakeChannel.ChannelCode), InvoiceTo(Buyer1), Send()));
        GivenCompanyB(kernel, Through(FakeChannel.ChannelCode), InvoiceTo(Buyer1), Send());
        var (a, b) = (EventOf<EInvoiceSendRequested>(kernel, Company), EventOf<EInvoiceSendRequested>(kernel, CompanyB));
        var channel = new SeamChannel(clock);
        var rig = new SendRig(kernel, clock, channel);
        channel.GoDown();
        await rig.DeliverAsync(a);
        await rig.DeliverAsync(b);
        Assert.Equal(new HashSet<StreamId> { a.Stream, b.Stream }, (await rig.RowsAsync()).Select(r => r.Stream).ToHashSet());

        // At first only one of the two gets through: the other one's row stays.
        var tries = 0;
        channel.SendFault = _ => tries++ == 0 ? null : new EInvoiceChannelUnavailableException("connection refused");
        clock.Advance(Minutes(1));
        Assert.Equal([EInvoiceOutcomeKind.Sent, EInvoiceOutcomeKind.Waiting], (await rig.RoundAsync()).Select(o => o.Kind));
        Assert.Single(await rig.RowsAsync());
        channel.ComeUp();
        await rig.RoundsUntilAsync(T + Minutes(5));

        Assert.Empty(await rig.RowsAsync());
        Assert.Equal((OutboundEInvoiceStatus.Sent, OutboundEInvoiceStatus.Sent), (StatusOf(kernel, Company), StatusOf(kernel, CompanyB)));
        var messages = channel.Sends.Select(s => s.Message).GroupBy(m => m.Account.Company).ToDictionary(g => g.Key, g => g.ToArray());
        Assert.Equal(2, messages.Count);
        Assert.Equal((CompanyRegNo, "87654321"), (messages[Company][0].Account.RegistrationNumber, messages[CompanyB][0].Account.RegistrationNumber));
        Assert.All(messages.Values, m => Assert.Single(m.Select(x => x.MessageKey).Distinct()));
        Assert.NotEqual(messages[Company][0].MessageKey, messages[CompanyB][0].MessageKey);
        Assert.Equal(2, Logged<EInvoiceSent>(kernel).Count);
    }

    [Fact]
    public async Task An_event_that_is_delivered_again_leaves_its_row_as_it_is()
    {
        // [SCENARIO] ES29, decided 22 Dec 2026: the log delivers SI-1's request again after a crash. That is no try of its own:
        // the failures, the next try and the cause stay, however often it happens and whatever the channel says then.
        var rig = SendRig.Create(new TestClock(T), SetUp(), Buyer(), InvoiceTo(Buyer1), Send());
        var request = Request(rig.Kernel);
        rig.Channel.GoDown("connection refused");
        await rig.DeliverAsync(request);
        rig.Clock.Advance(Minutes(1));
        rig.Channel.GoDown("timeout after 120 s");
        await rig.RoundAsync();
        var row = await rig.RowAsync(request);
        Assert.Equal(new EInvoiceWaiting(Tenant, request.Stream, request.Version, T, T + Minutes(3), 2, "timeout after 120 s"), row);

        // After a restart nobody knows of the pause, so the first one calls the channel, which fails for another reason; the
        // second one comes while the pause lasts that this started.
        rig.Restart();
        rig.Channel.GoDown("bad gateway");
        foreach (var (at, calls) in new[] { (T + Minutes(1.5), 3), (T + Minutes(2), 3) })
        {
            rig.Clock.Now = at;
            Assert.Equal((EInvoiceOutcomeKind.Waiting, "SI-1"), await DeliveredAsync());
            Assert.Equal(calls, rig.Channel.Calls.Count);
            Assert.Equal(row, await rig.RowAsync(request));
        }

        // Delivered again when the channel works, it is sent, its row is gone, and no round sends it a second time.
        rig.Restart();
        rig.Channel.ComeUp();
        Assert.Equal((EInvoiceOutcomeKind.Sent, "SI-1"), await DeliveredAsync());
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(await rig.RoundsUntilAsync(T + Minutes(20)));
        Assert.Equal((EInvoiceOutcomeKind.AlreadyRecorded, "SI-1"), await DeliveredAsync());
        Assert.Equal(4, rig.Channel.Calls.Count);
        Assert.Single(Logged<EInvoiceSent>(rig.Kernel));

        async Task<(EInvoiceOutcomeKind Kind, string? DocumentNo)> DeliveredAsync()
        {
            var outcome = await rig.DeliverAsync(request);
            return (outcome.Kind, outcome.DocumentNo);
        }
    }

    [Fact]
    public async Task An_automatic_send_whose_format_is_no_longer_installed_is_refused_on_the_document()
    {
        // [SCENARIO] ES29j, "never dropped without a trace": SI-1 is marked and waits while the channel is out. The server
        // starts again without the module that has the format. The channel says that the buyer receives, the e-invoice cannot be
        // made any more, and the document says so instead of staying silent.
        var before = SendRig.Create(new TestClock(T), SetUp(autoSend: true), Buyer(), InvoiceTo(Buyer1));
        before.Channel.GoDown();
        await before.DeliverAsync(Posting(before.Kernel));
        IModule[] left = [.. AllModules().Where(m => m is not TestProvidersModule)];
        var kernel = before.Kernel.Replay(ModuleCatalog.Build(left));
        var rig = new SendRig(kernel, before.Clock, before.Channel, providers: EInvoiceProviders.Of(left), waiting: before.Waiting);
        rig.Channel.ComeUp();
        rig.Clock.Advance(Minutes(1));

        var round = await rig.RoundAsync();

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, Assert.Single(round).Kind);
        Assert.Equal(EInvoiceErrors.FormatUnknown, Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel)).Problems).Code);
        Assert.Equal(OutboundEInvoiceStatus.Refused, StatusOf(kernel, Company));
        Assert.Empty(rig.Channel.Sends);
        Assert.Empty(await rig.RowsAsync());
    }

    private static void GivenCompanyB(InMemoryKernel kernel, params Command[] more) => Given(
        kernel,
        PersonB,
        [
            new CreateCompany(Id(), CompanyB.Value, "Beeta OÜ", "87654321", "EUR", Home, new DateOnly(2026, 1, 1)),
            ApplyPack(),
            DocumentProfile(),
            new SetCompanyDetails(Id(), "Beeta OÜ", "87654321", "EE876543212", new PostalAddress("Harbour street 9", PostalCode: "10117", City: "Tallinn")),
            Buyer(),
            .. more,
        ]);

    private static OutboundEInvoiceStatus? StatusOf(InMemoryKernel kernel, CompanyId company) =>
        kernel.State<OutboundEInvoiceState>(EInvoicingStreams.Outbound(company, Si, "SI-1"))?.Status;
}
