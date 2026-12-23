using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 23 Dec 2026 (#1028), the invariants, over random histories of three
/// e-invoices (requests, sends, reports of the latest and of an earlier attempt, failures and markings, minutes to weeks apart):
/// (1) the first refresh of a new worker asks about exactly the deliveries decision 50 gives from the outbound states and the
/// times of their events, each once, about its latest attempt; (2) the rows of <see cref="EInvoicingReadNames.OpenDeliveries"/>
/// are decision 51's: an <c>s|</c> row per e-invoice whose latest attempt is sent, with its sending's time, and a <c>c|</c> row per
/// recorded report; (3) rebuilding the read model from the log gives the same rows. CsCheck, in memory.
/// <para>
/// Not <c>InMemoryKernel.Replay()</c> of the log: it commits every event again at the clock's current time, and these
/// rows hold the times the events were committed, so its rows differ whenever time passed after a sending or a report (seed
/// fInGKaL4mP_6, the full run of 3a38f8c1). The rebuild is what both kernels do with the read model: fold the log again with
/// the times it has.
/// </para>
/// </summary>
public sealed class OpenDeliveryPropertyTests
{
    private const int Documents = 3;

    private static readonly TimeSpan Window = EInvoiceWorkerOptions.DefaultStatusWindow;

    private enum Op
    {
        Request,
        Send,
        Deliver,
        Reject,
        Fail,
        Unconfirm,
        ReportEarlier,
    }

    private sealed record Step(Op Op, int Document, int Minutes);

    private static readonly Gen<Op> AnOp = Gen.Frequency(
        (3, Gen.Const(Op.Request)),
        (4, Gen.Const(Op.Send)),
        (3, Gen.Const(Op.Deliver)),
        (2, Gen.Const(Op.Reject)),
        (1, Gen.Const(Op.Fail)),
        (1, Gen.Const(Op.Unconfirm)),
        (1, Gen.Const(Op.ReportEarlier)));

    /// <summary>Minutes before a step: often minutes, sometimes hours or days, now and then weeks.</summary>
    private static readonly Gen<int> AWait = Gen.Frequency((4, Gen.Int[0, 90]), (3, Gen.Int[60, 4 * 24 * 60]), (1, Gen.Int[7 * 24 * 60, 35 * 24 * 60]));

    private static readonly Gen<Step[]> AHistory = Gen.Select(AnOp, Gen.Int[1, Documents], AWait, (op, document, wait) => new Step(op, document, wait)).Array[1, 24];

    private static string Number(int document) => "SI-" + document.ToString(CultureInfo.InvariantCulture);

    private static string MessageOf(string number, int attempt) => "m:" + number + ":" + attempt.ToString(CultureInfo.InvariantCulture);

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>Three sales invoices posted and requested at <see cref="EInvoicingTestData.Start"/>.</summary>
    private static InMemoryKernel NewHistoryKernel(TestClock clock) =>
        NewKernel(clock, [SetUp(), .. Enumerable.Range(1, Documents).Select(_ => (Command)Si1()), .. Enumerable.Range(1, Documents).Select(d => (Command)Send(Number(d)))]);

    /// <summary>One step of the history, on the latest attempt unless it reports an earlier one; a refusal changes nothing.</summary>
    private static void Apply(InMemoryKernel kernel, TestClock clock, Step step)
    {
        clock.Advance(TimeSpan.FromMinutes(step.Minutes));
        var number = Number(step.Document);
        var attempts = OutboundState(kernel, number)?.Attempts ?? [];
        var latest = attempts.Count == 0 ? 1 : attempts[^1].Attempt;
        Command command = step.Op switch
        {
            Op.Request => Send(number, reason: "Again"),
            Op.Send => new RecordEInvoiceSent(Id(), Si, number, latest, new string('a', 64), 100, number + ".json", MessageOf(number, latest), Environment: EInvoiceEnvironments.Local),
            Op.Deliver => new RecordEInvoiceDeliveryStatus(Id(), Si, number, latest, EInvoiceDeliveryState.Delivered),
            Op.Reject => new RecordEInvoiceDeliveryStatus(Id(), Si, number, latest, EInvoiceDeliveryState.ReceiverRejected, "Wrong buyer " + step.Minutes.ToString(CultureInfo.InvariantCulture)),
            Op.Fail => new RecordEInvoiceSendFailure(Id(), Si, number, latest, EInvoiceErrors.ReceiverNotRegistered, "Not a receiver."),
            Op.Unconfirm => new RecordEInvoiceDeliveryUnconfirmed(Id(), Si, number, latest, 7),
            _ => new RecordEInvoiceDeliveryStatus(Id(), Si, number, Math.Max(1, latest - 1), EInvoiceDeliveryState.Delivered),
        };
        Run(kernel, command);
    }

    /// <summary>Decision 50 from the states and the log: the latest attempt's message of each e-invoice whose delivery is open at <paramref name="now"/>.</summary>
    private static string[] Open(InMemoryKernel kernel, DateTimeOffset now)
    {
        var open = new List<string>();
        for (var d = 1; d <= Documents; d++)
        {
            var number = Number(d);
            if (OutboundState(kernel, number) is not { Attempts: [.., var latest] })
            {
                continue;
            }

            if (latest.Status == OutboundEInvoiceStatus.Sent)
            {
                open.Add(MessageOf(number, latest.Attempt));
            }
            else if (latest.Status is OutboundEInvoiceStatus.Delivered or OutboundEInvoiceStatus.ReceiverRejected)
            {
                var changed = kernel.Log.Last(e => e.Stream == Outbound(number) && e.Event is EInvoiceDeliveryStatusRecorded r && r.Attempt == latest.Attempt).CommittedAt;
                if (now - changed <= Window)
                {
                    open.Add(MessageOf(number, latest.Attempt));
                }
            }
        }

        return [.. open.Order(StringComparer.Ordinal)];
    }

    /// <summary>Every row of the read model, in key order.</summary>
    private static List<ReadModelRow<EInvoiceOpenDelivery>> Rows(InMemoryKernel kernel)
    {
        var rows = new List<ReadModelRow<EInvoiceOpenDelivery>>();
        string? after = null;
        while (true)
        {
            var page = Sync(kernel.ListAsync<EInvoiceOpenDelivery>(EInvoicingReadNames.OpenDeliveries, after, 100, Ct));
            rows.AddRange(page);
            if (page.Count < 100)
            {
                return rows;
            }

            after = page[^1].Key;
        }
    }

    /// <summary>Decision 51: the <c>s|</c> rows are the e-invoices whose latest attempt is sent; one <c>c|</c> row per recorded report.</summary>
    private static void RowsAreDecision51s(InMemoryKernel kernel)
    {
        var rows = Rows(kernel);
        var expectedSent = new List<string>();
        for (var d = 1; d <= Documents; d++)
        {
            var number = Number(d);
            if (OutboundState(kernel, number) is { Attempts: [.., { Status: OutboundEInvoiceStatus.Sent } latest] })
            {
                var at = kernel.Log.Last(e => e.Stream == Outbound(number) && e.Event is EInvoiceSent s && s.Attempt == latest.Attempt).CommittedAt;
                expectedSent.Add(Json(new ReadModelRow<EInvoiceOpenDelivery>("s|" + Outbound(number).Key, new EInvoiceOpenDelivery(Si, number, latest.Attempt, OutboundEInvoiceStatus.Sent, at))));
            }
        }

        Assert.Equal(expectedSent, rows.Where(r => r.Key.StartsWith("s|", StringComparison.Ordinal)).Select(r => Json(r)).ToList());

        var reports = kernel.Log
            .Where(e => e.Event is EInvoiceDeliveryStatusRecorded)
            .Select(e => (EInvoiceDeliveryStatusRecorded)e.Event)
            .Select(r => (r.DocumentNo, r.Attempt, r.Status == EInvoiceDeliveryState.Delivered ? OutboundEInvoiceStatus.Delivered : OutboundEInvoiceStatus.ReceiverRejected))
            .Order()
            .ToArray();
        var changes = rows.Where(r => r.Key.StartsWith("c|", StringComparison.Ordinal)).ToArray();
        Assert.All(changes, r => Assert.StartsWith("c|" + Company.Value.ToString("D") + "|", r.Key, StringComparison.Ordinal));
        Assert.Equal(reports, changes.Select(r => (r.Row.DocumentNo, r.Row.Attempt, r.Row.Status)).Order().ToArray());
        Assert.Equal(rows.Count, expectedSent.Count + changes.Length);
    }

    private static int s_open;

    private static int s_reported;

    [Fact]
    public void The_first_refresh_asks_about_exactly_the_open_deliveries_and_the_rows_are_rebuilt_from_the_log()
    {
        // [INVARIANT] #1028: the index is the open deliveries (decisions 50 and 51), and replay rebuilds identical rows.
        s_open = 0;
        s_reported = 0;
        Gen.Select(AHistory, Gen.Int[0, 40 * 24 * 60]).Sample(
            (history, wait) =>
            {
                var clock = new TestClock(Start);
                var kernel = NewHistoryKernel(clock);
                foreach (var step in history)
                {
                    Apply(kernel, clock, step);
                }

                RowsAreDecision51s(kernel);
                var rows = Json(Rows(kernel));
                kernel.RebuildReadModel(EInvoicingReadNames.OpenDeliveries);
                Assert.Equal(rows, Json(Rows(kernel)));

                clock.Advance(TimeSpan.FromMinutes(wait));
                var expected = Open(kernel, clock.Now);
                var channel = new SeamChannel(clock) { Report = _ => null };
                var worker = new EInvoiceOutboundWorker(
                    kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, new EInvoiceWorkerOptions(AttachPdf: false, Time: clock));
                Sync(worker.RefreshStatusesAsync(Company, Ct));

                Assert.Equal(expected, channel.AskedAbout.Order(StringComparer.Ordinal).ToArray());
                s_open += expected.Length;
                s_reported += kernel.Log.Count(e => e.Event is EInvoiceDeliveryStatusRecorded);
            },
            iter: 60);

        Assert.True(s_open > 20, $"The histories must leave open deliveries; only {s_open} were seen.");
        Assert.True(s_reported > 20, $"The histories must record reports; only {s_reported} were.");
    }
}
