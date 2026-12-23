using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 2 and 11 to 13 as decided on 22 Dec 2026 from the review of #899 (ES29k to
/// ES29n, ES29p to ES29s): a row belongs to the environment it was made for, an accepted document is never called unsent, and
/// neither a hanging call nor a lost event nor a clock that was set back keeps a document for ever. ES29l is in NewDay.Host.Tests.
/// </summary>
public sealed class SendReviewTests
{
    private const string ChannelUnavailable = EInvoiceErrors.ChannelUnavailable;

    private static readonly DateTimeOffset T = Start;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    private static Command Buyer() => Customer(Buyer1, "Acme", "10000001", country: Home);

    /// <summary>SI-1, SI-2, … posted without auto-send and requested by a person.</summary>
    private static Command[] RequestedInvoices(int count) =>
        [SetUp(), Buyer(), .. Enumerable.Range(1, count).SelectMany(i => new Command[] { InvoiceTo(Buyer1), Send(Number(i)) })];

    private static string Number(int number) => "SI-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ---- ES29k: a row and its environment ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("test", "live", false)]
    [InlineData("test", "live", true)]
    [InlineData("live", "test", false)]
    [InlineData("live", "test", true)]
    public async Task ES29k_a_row_made_for_another_environment_ends_without_a_call(string before, string after, bool deliveredAgain)
    {
        // [SCENARIO] ES29k: SI-1 is an automatic send, SI-2 a request; both wait. The server starts again with the other
        // service. A test invoice must not go to a buyer, and a real one must not vanish into a test service. After a crash
        // before the cursor moved the log hands both over again, before any round.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernelIn(before, clock, SetUp(autoSend: true), Buyer(), InvoiceTo(Buyer1), SetUp(), InvoiceTo(Buyer1), Send("SI-2"));
        var old = new SeamChannel(clock, before);
        old.GoDown();
        var rig = new SendRig(kernel, clock, old);
        await rig.DeliverAsync(Posting(kernel, "SI-1"));
        await rig.DeliverAsync(Request(kernel, "SI-2"));
        Assert.Equal([before, before], (await rig.RowsAsync()).Select(r => r.Environment));
        var calls = old.Calls.Count;

        var now = new SeamChannel(clock, after);
        rig.Restart([now]);
        clock.Advance(Minutes(2));
        if (deliveredAgain)
        {
            await rig.DeliverAsync(Posting(kernel, "SI-1"));
            await rig.DeliverAsync(Request(kernel, "SI-2"));
            Assert.Empty(now.Calls);
        }

        await rig.RoundsUntilAsync(clock.Now + Minutes(20));

        Assert.Empty(now.Calls);
        Assert.Equal(calls, old.Calls.Count);
        Assert.Empty(await rig.RowsAsync());
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel));
        var problem = Assert.Single(refused.Problems);
        Assert.Equal(("SI-1", ChannelUnavailable), (refused.DocumentNo, problem.Code));
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(kernel));
        Assert.Equal(("SI-2", ChannelUnavailable), (failed.DocumentNo, failed.Code));
        Assert.All([problem.Message, failed.Message], text =>
        {
            Assert.Matches(@"\btest\b", text);
            Assert.Matches(@"\blive\b", text);
        });
        Assert.Contains("arrived", failed.Message, StringComparison.OrdinalIgnoreCase); // the first try may have got through
        Assert.Equal(("refused", "failed"), ((await ViewAsync(kernel, "SI-1")).Status, (await ViewAsync(kernel, "SI-2")).Status));
    }

    [Fact]
    public async Task ES29k_a_posting_that_waited_for_a_test_list_is_not_sent_by_the_live_one()
    {
        // [SCENARIO] ES29k on a channel with a register: the posting waits for the first list of the test service; the live
        // service's list is there already and has the buyer.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Buyer(), InvoiceTo(Buyer1));
        var rig = new SendRig(kernel, clock, new RegisterChannel(clock, "test"));
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(kernel))).Kind);

        var live = new RegisterChannel(clock, "live");
        await rig.Receivers.ReplaceAsync(live.Code, "live", ["10000001"], clock.Now, Ct);
        rig.Restart([live]);
        await rig.RoundsUntilAsync(T + Minutes(5));

        Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
        Assert.Equal(ChannelUnavailable, Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel)).Problems).Code);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29k_a_finished_attempt_is_not_failed_because_the_environment_changed()
    {
        // [SCENARIO] ES29k, "the checks before the call still come first".
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, [.. RequestedInvoices(1), SetupAndSendTests.Sent(1)]);
        var rig = new SendRig(kernel, clock, new SeamChannel(clock, "live"));
        var row = await rig.GivenRowAsync(Request(kernel), T - Minutes(60), T - Minutes(1));
        await rig.Waiting.RemoveAsync(Tenant, row.Stream, row.Version, Ct);
        await rig.Waiting.AddAsync(row with { Environment = "test" }, Ct);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, Assert.Single(await rig.RoundAsync()).Kind);

        Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);
    }

    [Theory]
    [InlineData("local", new[] { "msg-local", "msg-none" })]
    [InlineData("test", new[] { "msg-test" })]
    [InlineData("live", new[] { "msg-live" })]
    public async Task ES29k1_only_attempts_of_the_channels_own_environment_are_asked_about(string environment, string[] asked)
    {
        // [SCENARIO] ES29k1: the operator would answer about whatever has that id in its own environment.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(
            clock,
            [
                .. RequestedInvoices(4),
                Sent("SI-1", "local"), Sent("SI-2", "test"), Sent("SI-3", "live"), Sent("SI-4", null),
            ]);
        var channel = new SeamChannel(clock, environment) { Report = _ => new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null) };
        var rig = new SendRig(kernel, clock, channel);

        await rig.Worker.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(asked, channel.AskedAbout.Order(StringComparer.Ordinal));
        Assert.Equal(asked.Length, Logged<EInvoiceDeliveryStatusRecorded>(kernel).Count);

        static RecordEInvoiceSent Sent(string number, string? of) =>
            SetupAndSendTests.Sent(1) with { DocumentNo = number, MessageId = "msg-" + (of ?? "none"), Environment = of };
    }

    // ---- ES29m: a lost answer ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29m_a_document_whose_answer_was_lost_is_delivered_once()
    {
        // [SCENARIO] ES29m
        var rig = SendRig.Create(new TestClock(T), RequestedInvoices(1));
        rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout after 120 s");
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        Assert.Single(rig.Channel.Delivered); // Test setup: the operator has it, and we do not know.
        rig.Channel.LoseAnswer = null;

        var rounds = await rig.RoundsUntilAsync(T + Minutes(5));

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(rounds).Outcome.Kind);
        Assert.Single(rig.Channel.Delivered);
        Assert.Single(rig.Channel.Sends.Select(s => s.Message.MessageKey).Distinct());
        Assert.Equal(2, rig.Channel.Sends.Count);
        var sent = Assert.Single(Logged<EInvoiceSent>(rig.Kernel));
        Assert.Equal(("msg-1", true, 1), (sent.MessageId, sent.AlreadySent, sent.Attempt));
        Assert.Empty(await rig.RowsAsync());
    }

    // ---- ES29n: a refusal nobody foresaw -----------------------------------------------------------------------------------------

    /// <summary>Another module that refuses every <c>e-invoice.send</c> with one code.</summary>
    private sealed class Refuses(string code) : IModule, ICommandValidator<SendEInvoice>
    {
        public string Name => "toy.refuses-e-invoices";

        public void Register(IModuleBuilder builder) => builder.Validate<SendEInvoice>(this);

        public IEnumerable<TypedError> Validate(SendEInvoice command, IReadContext reads) =>
            [new TypedError(code, "The customer is on hold.", "documentNo", "toy-rule")];
    }

    [Theory]
    [InlineData("toy.credit-hold", true)]
    [InlineData(EInvoiceErrors.SendPending, false)]
    [InlineData(EInvoiceErrors.ReasonRequired, false)]
    [InlineData(EInvoiceErrors.InternalCorrectionMarked, false)]
    public async Task ES29n_a_refused_automatic_send_shows_on_the_document_unless_it_needs_no_word(string code, bool recorded)
    {
        // [SCENARIO] ES29n: whoever refuses, the invoice did not go out and somebody has to see it.
        var clock = new TestClock(T);
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new Refuses(code)]), clock);
        Given(kernel, Person, Company0(SetUp(autoSend: true), Buyer(), InvoiceTo(Buyer1)));
        var rig = new SendRig(kernel, clock, new SeamChannel(clock));

        var outcome = await rig.DeliverAsync(Posting(kernel));

        Assert.Empty(rig.Channel.Sends);
        Assert.Empty(await rig.RowsAsync());
        if (!recorded)
        {
            Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
            Assert.Null(OutboundState(kernel));
            return;
        }

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, outcome.Kind);
        var problem = Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel)).Problems);
        Assert.Equal((code, "The customer is on hold.", "documentNo", "toy-rule"), (problem.Code, problem.Message, problem.Field, problem.Rule));
        Assert.Equal("refused", (await ViewAsync(kernel)).Status);
    }

    // ---- ES29p: accepted, and not stored --------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29p_an_acceptance_that_cannot_be_stored_eight_times_is_stored_in_the_end()
    {
        // [SCENARIO] ES29p: more failures than the five tries of an unexpected error. The subscriber hands the event over again
        // for as long as its handling throws.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, RequestedInvoices(1));
        UnstorableKernel storing = null!;
        storing = new UnstorableKernel(kernel, plan => storing.Faults < 8 && plan.Commands.Any(c => c is RecordEInvoiceSent));
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), workerKernel: storing);

        for (var delivery = 0; delivery < 20; delivery++)
        {
            if (await Record.ExceptionAsync(() => rig.DeliverAsync(Request(kernel))) is null)
            {
                break;
            }

            clock.Advance(TimeSpan.FromSeconds(16));
        }

        await rig.RoundsUntilAsync(clock.Now + TimeSpan.FromHours(3));

        Assert.Equal(8, storing.Faults);
        await AssertSentOnceAsync(rig);
    }

    [Fact]
    public async Task ES29p_an_acceptance_that_cannot_be_stored_is_not_given_up_after_24_hours()
    {
        // [SCENARIO] ES29p: the operator is back ten minutes before the 24 hours are over, and the database fails until two
        // hours after them.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, RequestedInvoices(1));
        var storing = new UnstorableKernel(kernel, plan => clock.Now < T + TimeSpan.FromHours(2) && plan.Commands.Any(c => c is RecordEInvoiceSent));
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), workerKernel: storing);
        await rig.GivenRowAsync(Request(kernel), T - TimeSpan.FromHours(24) + Minutes(10), T, failures: 99);

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(2) - Minutes(1));
        Assert.Single(await rig.RowsAsync());
        Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(2) + Minutes(16));

        Assert.True(storing.Faults >= 2, "Test setup: it must have failed before and after the 24 hours.");
        await AssertSentOnceAsync(rig);
    }

    private static async Task AssertSentOnceAsync(SendRig rig)
    {
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(1, Assert.Single(Logged<EInvoiceSent>(rig.Kernel)).Attempt);
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)!.Status);
        Assert.Single(rig.Channel.Delivered);
        Assert.Single(rig.Channel.Sends.Select(s => s.Message.MessageKey).Distinct());
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29p1_a_send_that_broke_in_the_channel_five_times_may_have_arrived()
    {
        // [SCENARIO] ES29p1: the connector breaks after it has called the operator, so nobody can say that nothing arrived.
        var rig = SendRig.Create(new TestClock(T), RequestedInvoices(1));
        rig.Channel.LoseAnswer = _ => new InvalidOperationException("The answer could not be read.");
        for (var delivery = 1; delivery < 5; delivery++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.DeliverAsync(Request(rig.Kernel)));
        }

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(EInvoiceErrors.ChannelRejected, failed.Code);
        Assert.Contains("arrived", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex("not (be )?sent", RegexOptions.IgnoreCase), failed.Message);
        Assert.Single(rig.Channel.Delivered);
    }

    // ---- ES29q: a call that does not return ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ES29q_a_call_that_does_not_return_counts_as_unreachable_and_others_go_on(bool automatic, bool heedsCancellation)
    {
        // [SCENARIO] ES29q: a send (SI-1's) or a receiver check (of SI-1's buyer) hangs; SI-2 is another buyer's.
        var clock = new TestClock(T);
        var kernel = automatic
            ? NewCompanyKernel(clock, SetUp(autoSend: true), Buyer(), Customer(Buyer2, "Beta", "10000002", country: Home), InvoiceTo(Buyer1), InvoiceTo(Buyer2))
            : NewCompanyKernel(clock, RequestedInvoices(2));
        var hangs = automatic ? "10000001" : "SI-1";
        var never = new TaskCompletionSource();
        var channel = new SeamChannel(clock)
        {
            WhileCalled = (about, cancellationToken) => about != hangs ? Task.CompletedTask : heedsCancellation ? Task.Delay(Timeout.Infinite, cancellationToken) : never.Task,
        };
        // The limit is real time, and SI-2's own calls must come back within it. 200 ms was too short for them on a loaded
        // machine (the review of #1010); SI-1's call still has to wait the whole limit out.
        var rig = new SendRig(kernel, clock, channel, NoPdf with { CallTimeout = TimeSpan.FromSeconds(3) });
        RecordedEvent Event(string number) => automatic ? Posting(kernel, number) : Request(kernel, number);

        var first = await rig.DeliverAsync(Event("SI-1")).WaitAsync(Patience, Ct);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, first.Kind);
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((Event("SI-1").Stream, 1), (row.Stream, row.Failures));
        Assert.False(string.IsNullOrWhiteSpace(row.LastError));
        Assert.True(rig.Pause.IsOn(channel.Code));

        clock.Advance(TimeSpan.FromSeconds(61));
        var second = await rig.DeliverAsync(Event("SI-2")).WaitAsync(Patience, Ct);

        Assert.Equal((automatic ? EInvoiceOutcomeKind.Requested : EInvoiceOutcomeKind.Sent, "SI-2"), (second.Kind, second.DocumentNo));
        Assert.Equal(row.Stream, Assert.Single(await rig.RowsAsync()).Stream);
        Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
        never.SetResult();
    }

    // ---- ES29r: a row without its event ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29r_a_row_whose_event_is_not_in_the_log_ends_after_24_hours_with_an_error_in_the_log()
    {
        // [SCENARIO] ES29r: the database was restored to a moment before the event, for example. There is no document to show
        // it on. SI-1, which is due later, goes out meanwhile.
        var clock = new TestClock(T);
        var log = new CapturingLogger();
        var kernel = NewCompanyKernel(clock, RequestedInvoices(1));
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), NoPdf with { Logger = log });
        var lost = new EInvoiceWaiting(Tenant, Outbound("SI-99"), 1, T, T, 1, "connection refused");
        await rig.Waiting.AddAsync(lost, Ct);
        await rig.GivenRowAsync(Request(kernel), T, T + Minutes(1));

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) - Minutes(1));

        Assert.Equal(lost.Stream, Assert.Single(await rig.RowsAsync()).Stream);
        Assert.Equal(["SI-1"], rig.Channel.SentNumbers);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
        var logged = kernel.Log.Count;

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));

        Assert.Empty(await rig.RowsAsync());
        Assert.Contains("SI-99", Assert.Single(log.Entries, e => e.Level >= LogLevel.Error).Message, StringComparison.Ordinal);
        Assert.Equal(logged, kernel.Log.Count);
    }

    [Fact]
    public async Task ES29r_a_log_that_cannot_be_read_ends_no_row()
    {
        // [SCENARIO] ES29r, the second row: an outage of our own database is no reason to lose a document, however long the row
        // has waited.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, RequestedInvoices(1));
        var broken = new FaultyLog(kernel);
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), log: broken);
        await rig.GivenRowAsync(Request(kernel), T - TimeSpan.FromHours(25), T);

        await rig.RoundsUntilAsync(T + Minutes(40));
        Assert.Single(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);

        broken.Broken = false;
        await rig.RoundsUntilAsync(T + Minutes(60));
        Assert.Single(Logged<EInvoiceSent>(kernel));
        Assert.Empty(await rig.RowsAsync());
    }

    // ---- ES29s: a clock that was set back --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29s_a_row_that_lies_further_ahead_than_any_wait_is_due_now()
    {
        // [SCENARIO] ES29s: no wait is longer than 15 minutes, so only a clock that ran ahead puts a try more than 30 minutes away.
        var rig = SendRig.Create(new TestClock(T), RequestedInvoices(3));
        var waits = await rig.GivenRowAsync(Request(rig.Kernel, "SI-1"), T, T + Minutes(30));
        await rig.GivenRowAsync(Request(rig.Kernel, "SI-2"), T, T + Minutes(31));
        await rig.GivenRowAsync(Request(rig.Kernel, "SI-3"), T, T + TimeSpan.FromDays(2));

        await rig.RoundAsync();

        Assert.Equal(["SI-2", "SI-3"], rig.Channel.SentNumbers.Order(StringComparer.Ordinal));
        Assert.Equal([waits], await rig.RowsAsync());
    }
}
