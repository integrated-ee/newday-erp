using System.Data.Common;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, the erratum of 23 Dec 2026 (the review of #971), written with the code. A PDF that is
/// not there yet waits in a row from the first try and is tried again within seconds (ES29a1 to ES29a4). A send given up
/// without its PDF says that it may have arrived when a try of it reached the channel (ES29v11, ES29v12). A recovery that fails
/// runs again, its failure logged once, for any reason but two; a request that cannot be looked at until the next start is
/// logged once and left out (ES29w10, ES29w11, changed by the review of #1010). An attempt shows the environment it was asked in
/// (ES7a). And one property over lost rows, lost answers, starts and environments.
/// </summary>
public sealed class LatePdfAndRecoveryTests
{
    private static readonly DateTimeOffset T = Start;

    private static readonly EInvoiceWorkerOptions Pdf = new(AttachPdf: true);

    private static readonly string[] Numbers = ["SI-1", "SI-2", "SI-3"];

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    private static string Number(int number) => "SI-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>SI-1, SI-2, … posted and requested by a person.</summary>
    private static SendRig Rig(int requested, EInvoiceWorkerOptions options)
    {
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home));
        for (var i = 1; i <= requested; i++)
        {
            Given(kernel, Person, InvoiceTo(Buyer1), Send(Number(i)));
        }

        return new SendRig(kernel, clock, new SeamChannel(clock), options);
    }

    /// <summary>The rig's deliveries as the server makes them: with short waits for a PDF, on a clock of their own.</summary>
    private static EInvoiceDeliveries WithWaits(SendRig rig, EInvoicePdfWaits waits) =>
        new(rig.Worker, rig.Kernel, Tenant, rig.Waiting, new EInvoiceRetries(), rig.Clock) { PdfWaits = waits };

    private static Exception LostAnswer(string documentNo) => new EInvoiceChannelUnavailableException("timeout after 120 s");

    // ---- A PDF that is not there yet (ruling 1) ------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29a1_a_pdf_that_is_not_there_yet_is_looked_for_after_2_4_8_16_32_and_then_every_60_seconds()
    {
        // [SCENARIO] ES29a1: the row is due at once by its own rule, so the rounds once a minute try it; the short waits only
        // bring a try forward. The server's clock stands still here, as in the host tests: the waits go by the time that passes.
        var rig = Rig(1, Pdf);
        var passes = new TestClock(T);
        var waits = new EInvoicePdfWaits(passes);
        var deliveries = WithWaits(rig, waits);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await deliveries.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        foreach (var wait in new[] { 2, 4, 8, 16, 32, 60, 60 })
        {
            passes.Advance(Seconds(wait) - TimeSpan.FromMilliseconds(1));
            Assert.False(waits.AnyOver(), $"Not yet after {wait} seconds less a millisecond.");
            Assert.Empty(await deliveries.RetryPdfWaitsAsync(Ct));
            passes.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal([Tenant], waits.TenantsOver());
            Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await deliveries.RetryPdfWaitsAsync(Ct)).Kind);
        }

        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((T, T, 8), (row.FirstFailureAt, row.NextAt, row.Failures));
        Assert.Contains("SI-1", row.LastError, StringComparison.Ordinal);
        Assert.Empty(rig.Channel.Calls);

        await rig.RenderAsync("SI-1");
        passes.Advance(Seconds(60));
        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await deliveries.RetryPdfWaitsAsync(Ct)).Kind);

        Assert.NotNull(Assert.Single(rig.Channel.Sends).Message.Pdf);
        Assert.Empty(await rig.RowsAsync());
        passes.Advance(Seconds(60));
        Assert.False(waits.AnyOver());
        Assert.Empty(Logged<DocumentRenderRequested>(rig.Kernel)); // the posting's own rendering was still to come
    }

    [Fact]
    public async Task ES29a2_a_short_wait_never_brings_forward_a_row_that_waits_for_something_else()
    {
        // [SCENARIO] ES29a2: SI-1's PDF was not there at its first try. At the next one it is, and the channel cannot be reached:
        // the row waits its pause, and its short wait is gone.
        var rig = Rig(1, Pdf);
        var passes = new TestClock(T);
        var waits = new EInvoicePdfWaits(passes);
        var deliveries = WithWaits(rig, waits);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await deliveries.HandleAsync(Request(rig.Kernel), Ct)).Kind);
        await rig.RenderAsync("SI-1");
        rig.Channel.GoDown();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await deliveries.RetryDueAsync(Ct)).Kind);
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((T + Minutes(2), 2), (row.NextAt, row.Failures));
        var calls = rig.Channel.Calls.Count;

        passes.Advance(Minutes(5));
        rig.Channel.ComeUp();

        Assert.False(waits.AnyOver());
        Assert.Empty(await deliveries.RetryPdfWaitsAsync(Ct));
        Assert.Equal(calls, rig.Channel.Calls.Count);
        Assert.Equal(row, Assert.Single(await rig.RowsAsync()));
    }

    [Fact]
    public async Task ES29a3_a_start_loses_only_the_short_waits_and_the_next_round_tries_the_row()
    {
        // [SCENARIO] ES29a3: the rows are stored, the short waits are not.
        var rig = Rig(1, Pdf);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await WithWaits(rig, new EInvoicePdfWaits(new TestClock(T))).HandleAsync(Request(rig.Kernel), Ct)).Kind);
        await rig.RenderAsync("SI-1");

        rig.Restart();
        var passes = new TestClock(T);
        var started = WithWaits(rig, new EInvoicePdfWaits(passes));
        passes.Advance(Minutes(5));
        Assert.Empty(await started.RetryPdfWaitsAsync(Ct));
        Assert.Empty(rig.Channel.Calls);

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await started.RetryDueAsync(Ct)).Kind);
        Assert.NotNull(Assert.Single(rig.Channel.Sends).Message.Pdf);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29a4_a_send_whose_pdf_is_not_there_does_not_hold_up_the_next_one()
    {
        // [SCENARIO] ES29a4: the log goes on at once. On the server: ES29a5 in EInvoiceChannelSeamHostTests.
        var rig = Rig(2, Pdf);
        await rig.RenderAsync("SI-2");

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);

        Assert.Equal(["SI-2"], rig.Channel.SentNumbers);
        Assert.Equal(Request(rig.Kernel, "SI-1").Stream, Assert.Single(await rig.RowsAsync()).Stream);
    }

    // ---- Given up without a PDF, after a try that may have arrived (ruling 2) ---------------------------------------------------

    /// <summary>The attempt failed with <c>e-invoice.pdf-required</c>, and the text does not say that it was not sent.</summary>
    private static async Task AssertMayHaveArrivedAsync(SendRig rig)
    {
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(("SI-1", EInvoiceErrors.PdfRequired), (failed.DocumentNo, failed.Code));
        Assert.Contains("PDF", failed.Message, StringComparison.Ordinal);
        Assert.Contains("It is not known whether the e-invoice arrived.", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not sent", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(rig.Channel.Sends);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29v11_a_send_whose_pdf_is_gone_after_a_try_that_reached_the_channel_may_have_arrived()
    {
        // [SCENARIO] ES29v11: SI-1 went to the operator with its PDF and the answer was lost; then the PDF is gone from the
        // content store, and it never comes back.
        var rig = Rig(1, Pdf);
        await rig.RenderAsync("SI-1");
        rig.Channel.LoseAnswer = LostAnswer;
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        rig.Channel.LoseAnswer = null;
        var rendered = rig.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!;
        await rig.Blobs.DeleteAsync(ContentStore.KeyOf(Tenant, Company, rendered.Sha256), Ct);

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));

        await AssertMayHaveArrivedAsync(rig);
    }

    [Fact]
    public async Task ES29v12_a_send_an_earlier_version_tried_without_a_pdf_may_have_arrived()
    {
        // [SCENARIO] ES29v12: a version that sent without a PDF handed SI-1 to the operator and lost the answer. The version that
        // needs the PDF never gets it.
        var rig = Rig(1, Pdf);
        var earlier = new EInvoiceOutboundWorker(rig.Kernel, rig.Kernel, rig.Content, EInvoiceProviders.Of(AllModules()), [rig.Channel], Tenant, NoPdf with { Time = rig.Clock });
        rig.Channel.LoseAnswer = LostAnswer;
        var waits = await new EInvoiceDeliveries(earlier, rig.Kernel, Tenant, rig.Waiting, new EInvoiceRetries(), rig.Clock).HandleAsync(Request(rig.Kernel), Ct);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, waits.Kind);
        rig.Channel.LoseAnswer = null;
        Assert.Null(Assert.Single(rig.Channel.Sends).Message.Pdf);

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));

        await AssertMayHaveArrivedAsync(rig);
    }

    // ---- A recovery that fails (ruling 4) --------------------------------------------------------------------------------------------

    /// <summary>An event log in which one stream cannot be read, or reads without its send request.</summary>
    private sealed class BrokenStream(IStreamLog inner, StreamId broken, Func<Exception?> failure) : IStreamLog
    {
        public bool Broken { get; set; } = true;

        public int Reads { get; private set; }

        public async Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            if (stream != broken)
            {
                return await inner.ReadStreamAsync(tenant, stream, cancellationToken);
            }

            Reads++;
            if (!Broken)
            {
                return await inner.ReadStreamAsync(tenant, stream, cancellationToken);
            }

            return failure() is { } e ? throw e : [];
        }
    }

    /// <summary>A database failure, as a driver reports it.</summary>
    private sealed class DatabaseFailure(string message) : DbException(message);

    public static TheoryData<string> Passing => ["io", "timeout", "database", "conflict", "transient", "wrapped", "several", "unforeseen"];

    private static Exception PassingFailure(string kind) => kind switch
    {
        "io" => new IOException("The connection was reset."),
        "timeout" => new TimeoutException("The database did not answer in time."),
        "database" => new DatabaseFailure("terminating connection due to administrator command"),
        "conflict" => new KernelConflictException("The plan kept conflicting."),
        "transient" => new TransientResultException("The result is not known yet."),
        "wrapped" => new InvalidOperationException("Reading the log failed.", new IOException("The connection was reset.")),
        "unforeseen" => new InvalidOperationException("Something nobody foresaw."),
        _ => new AggregateException(new TimeoutException("The database did not answer in time.")),
    };

    /// <summary>Three requests; reading SI-2's stream fails as <paramref name="failure"/> says.</summary>
    private static (SendRig Rig, BrokenStream Log, CapturingLogger Logger) BrokenRig(Func<Exception?> failure)
    {
        var made = Rig(3, NoPdf);
        var log = new BrokenStream(made.Kernel, Outbound("SI-2"), failure);
        var logger = new CapturingLogger();
        return (new SendRig(made.Kernel, made.Clock, made.Channel, NoPdf with { Logger = logger }, log: log), log, logger);
    }

    private static string[] Documents(EInvoiceRecovery recovery) => [.. recovery.Outcomes.Select(o => o.DocumentNo!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Passing))]
    public async Task ES29w10_a_recovery_that_fails_for_a_reason_that_may_pass_is_incomplete_and_finds_the_request_later(string kind)
    {
        // [SCENARIO] ES29w10: the server runs the recovery again, after a wait that grows, while it is incomplete. The review of
        // #1010: only the two failures of ES29w11 leave a request out, and the failure is logged once, not at every look.
        var (rig, log, logger) = BrokenRig(() => PassingFailure(kind));

        var first = await rig.Deliveries.RecoverAllAsync(Ct);
        Assert.False(first.Complete);
        Assert.Equal(["SI-1", "SI-3"], Documents(first));
        var again = await rig.Deliveries.RecoverAllAsync(Ct);
        Assert.False(again.Complete);
        Assert.Empty(again.Outcomes);
        Assert.Equal(2, log.Reads);
        Assert.Single(logger.Entries, e => e.EventId.Id == 4921);

        log.Broken = false;
        var last = await rig.Deliveries.RecoverAllAsync(Ct);

        Assert.True(last.Complete);
        Assert.Equal(["SI-2"], Documents(last));
        Assert.DoesNotContain(logger.Entries, e => e.EventId.Id == 4924);
        Assert.Equal(3, (await rig.RowsAsync()).Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29w11_a_request_that_can_never_be_read_is_logged_once_and_left_out_until_the_next_start(bool unregistered)
    {
        // [SCENARIO] ES29w11: an event of a module that is not installed, or a stream without its send request. Neither passes
        // by itself, so it does not make the recovery incomplete.
        var (rig, log, logger) = BrokenRig(() => unregistered ? new InvalidOperationException("Stored event type 'x.y' is not registered by any installed module.") : null);

        var first = await rig.Deliveries.RecoverAllAsync(Ct);
        Assert.True(first.Complete);
        Assert.Equal(["SI-1", "SI-3"], Documents(first));
        var reads = log.Reads;
        log.Broken = false;
        var again = await rig.Deliveries.RecoverAllAsync(Ct);

        Assert.True(again.Complete);
        Assert.Empty(again.Outcomes);
        Assert.Equal(reads, log.Reads);
        Assert.Single(logger.Entries, e => e.EventId.Id == 4924);
        Assert.DoesNotContain(logger.Entries, e => e.EventId.Id == 4921);

        rig.Restart();
        Assert.Equal("SI-2", Assert.Single(await rig.Deliveries.RecoverAsync(Ct)).DocumentNo);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    // ---- The environment of an attempt (a minor of the review) ----------------------------------------------------------------------

    [Theory]
    [InlineData(EInvoiceEnvironments.Test)]
    [InlineData(EInvoiceEnvironments.Live)]
    public async Task ES7a_an_attempt_shows_the_environment_it_was_asked_in_while_pending_and_after_a_failure(string environment)
    {
        // [SCENARIO] ES7a: outbound-e-invoice, as a person or an agent reads it.
        var kernel = NewCompanyKernelIn(environment, new TestClock(T), SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home));
        Given(kernel, Person, InvoiceTo(Buyer1), Send("SI-1"));

        var pending = Assert.Single((await ViewAsync(kernel)).Attempts);
        Assert.Equal(("requested", environment), (pending.Status, pending.Environment));

        RunOk(kernel, SetupAndSendTests.Failed(1));
        var failed = Assert.Single((await ViewAsync(kernel)).Attempts);

        Assert.Equal(("failed", environment), (failed.Status, failed.Environment));
    }

    // ---- Lost rows, lost answers, starts and environments, in any order (ruling 6) -------------------------------------------------

    private enum Move
    {
        Deliver,
        LoseRow,
        LoseAnswers,
        KeepAnswers,
        ChannelDown,
        ChannelUp,
        Start,
        OtherEnvironment,
        Minutes,
        Hours,
    }

    [Fact]
    public void Every_pending_request_has_a_row_or_has_ended_and_none_is_sent_under_two_keys()
    {
        // [INVARIANT] Review of #971: after a last start every pending request has a row; then each ends once, and no document
        // went to the channel under two keys or reached the buyer twice.
        Gen.Select(Gen.Enum<Move>(), Gen.Int[1, 3], Gen.Int[1, 12]).Array[1, 20].Sample(
            moves =>
            {
                var rig = Rig(3, NoPdf);
                var other = new SeamChannel(rig.Clock, EInvoiceEnvironments.Test);
                RunAsync(rig, other, moves).GetAwaiter().GetResult();

                rig.Channel.LoseAnswer = null;
                rig.Channel.ComeUp();
                rig.Restart();
                rig.Deliveries.RecoverAsync(Ct).GetAwaiter().GetResult();
                var rows = rig.RowsAsync().GetAwaiter().GetResult();
                foreach (var number in Numbers.Where(n => OutboundState(rig.Kernel, n)!.Status == OutboundEInvoiceStatus.Requested))
                {
                    Assert.Contains(rows, r => r.Stream == Outbound(number));
                }

                rig.RoundsUntilAsync(rig.Clock.Now + TimeSpan.FromHours(25)).GetAwaiter().GetResult();

                Assert.Empty(rig.RowsAsync().GetAwaiter().GetResult());
                Assert.Empty(other.Sends);
                foreach (var number in Numbers)
                {
                    var ends = Logged<EInvoiceSent>(rig.Kernel).Count(s => s.DocumentNo == number) + Logged<EInvoiceSendFailed>(rig.Kernel).Count(f => f.DocumentNo == number);
                    Assert.True(ends == 1, $"{number} must end once, but it ended {ends} times.");
                    Assert.True(rig.Channel.Sends.Where(s => s.Message.DocumentNo == number).Select(s => s.Message.MessageKey).Distinct().Count() <= 1, $"{number} went out under two keys.");
                    Assert.True(rig.Channel.Delivered.Count(d => d.DocumentNo == number) <= 1, $"The buyer got {number} twice.");
                }
            },
            iter: 50);

        static async Task RunAsync(SendRig rig, SeamChannel other, (Move Move, int Which, int Amount)[] moves)
        {
            foreach (var (move, which, amount) in moves)
            {
                var request = Request(rig.Kernel, Number(which));
                switch (move)
                {
                    case Move.Deliver: await rig.DeliverAsync(request); break;
                    case Move.LoseRow: await rig.Waiting.RemoveAsync(Tenant, request.Stream, request.Version, Ct); break;
                    case Move.LoseAnswers: rig.Channel.LoseAnswer = LostAnswer; break;
                    case Move.KeepAnswers: rig.Channel.LoseAnswer = null; break;
                    case Move.ChannelDown: rig.Channel.GoDown(); break;
                    case Move.ChannelUp: rig.Channel.ComeUp(); break;
                    case Move.Start:
                        rig.Restart();
                        await rig.Deliveries.RecoverAsync(Ct);
                        break;
                    case Move.OtherEnvironment:
                        rig.Restart([other]);
                        await rig.Deliveries.RecoverAsync(Ct);
                        break;
                    case Move.Minutes: await rig.RoundsUntilAsync(rig.Clock.Now + Minutes(amount)); break;
                    default: await rig.RoundsUntilAsync(rig.Clock.Now + TimeSpan.FromHours(amount)); break;
                }
            }
        }
    }
}
