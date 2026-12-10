using Microsoft.Extensions.Logging;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using Instances = NewDay.Modules.EInvoicing.Tests.StatusRefreshAcrossInstancesTests.Instances;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N123 (second review of #307, open question 46): an operator's answer that reaches a refresh after its lease was
/// lost is not recorded. Without the check the stalled instance records an older answer after the instance that took
/// over recorded a newer one, and the status flips backwards. Two outbound workers over one in-memory lease store, fake
/// clock; A's status call is held with the operator's answer in hand.
/// </summary>
public sealed class StatusRefreshStaleAnswerTests
{
    private static readonly DateTimeOffset T = Start;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private static readonly EInvoiceDeliveryReport Rejected = new(EInvoiceDeliveryState.ReceiverRejected, "Wrong buyer");

    [Fact]
    public async Task N123_an_answer_that_arrives_after_the_lease_was_lost_does_not_flip_the_status_back()
    {
        // [SCENARIO] N123: A asked at T and the operator said Delivered; the answer reaches A only after B took the company
        // over at T + 6 min and recorded the operator's newer answer, ReceiverRejected. A's record would carry another
        // command id than B's, so it is not a retry: recorded, it flips the status back to delivered.
        var two = await Instances.CreateAsync();
        var inHand = two.ChannelA.HoldAnswer(1);
        var a = Task.Run(() => two.A.RefreshStatusesAsync(Company, Ct), Ct);
        await inHand.Entered.WaitAsync(Wait, Ct);

        two.Rig.Channel.Statuses["msg-1"] = Rejected;
        two.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);
        var b = await two.B.RefreshStatusesAsync(Company, Ct);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(b).Kind);

        inHand.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);

        Assert.DoesNotContain(outcomes, o => o.Kind == EInvoiceOutcomeKind.StatusRecorded);
        Assert.Equal(
            [(EInvoiceDeliveryState.ReceiverRejected, (string?)"Wrong buyer")],
            Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel).Select(e => (e.Status, e.Detail)).ToArray());
        var state = OutboundState(two.Kernel)!;
        Assert.Equal(OutboundEInvoiceStatus.ReceiverRejected, state.Status);
        Assert.Equal((1, 1), (two.ChannelA.Calls, two.ChannelB.Calls));
    }

    [Fact]
    public async Task N123_the_instance_whose_answer_is_dropped_logs_the_lost_lease_once()
    {
        // [SCENARIO] N123 / N122: dropping the answer is the lost-lease case, logged once with the company; B, which kept
        // its lease, logs no warning.
        var two = await Instances.CreateAsync();
        var inHand = two.ChannelA.HoldAnswer(1);
        var a = Task.Run(() => two.A.RefreshStatusesAsync(Company, Ct), Ct);
        await inHand.Entered.WaitAsync(Wait, Ct);
        two.Rig.Channel.Statuses["msg-1"] = Rejected;
        two.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);
        await two.B.RefreshStatusesAsync(Company, Ct);
        inHand.Release();
        await a.WaitAsync(Wait, Ct);

        var lost = Assert.Single(two.LogA.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal(LogLevel.Warning, lost.Level);
        Assert.Contains(lost.State, kv => kv.Key == "Company" && (kv.Value?.ToString() == Company.ToString() || kv.Value?.ToString() == Company.Value.ToString()));
        Assert.DoesNotContain(two.LogB.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task N123_an_answer_is_dropped_when_the_lease_is_lost_even_if_nothing_newer_was_recorded_yet()
    {
        // [SCENARIO] N123, separately: B has taken the company over and is still asking when A's answer arrives. Nothing
        // has been recorded yet, so a check of "has a newer status been recorded since I asked" would let A's stale
        // Delivered in; the lease is what decides. B's answer is then the only one recorded.
        var two = await Instances.CreateAsync();
        var inHand = two.ChannelA.HoldAnswer(1);
        var a = Task.Run(() => two.A.RefreshStatusesAsync(Company, Ct), Ct);
        await inHand.Entered.WaitAsync(Wait, Ct);

        two.Clock.Now = T + Lease + TimeSpan.FromMinutes(1);
        var asking = two.ChannelB.Hold(1);
        var b = Task.Run(() => two.B.RefreshStatusesAsync(Company, Ct), Ct);
        await asking.Entered.WaitAsync(Wait, Ct);

        inHand.Release();
        var outcomes = await a.WaitAsync(Wait, Ct);
        Assert.DoesNotContain(outcomes, o => o.Kind == EInvoiceOutcomeKind.StatusRecorded);
        Assert.Empty(Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel));

        two.Rig.Channel.Statuses["msg-1"] = Rejected;
        asking.Release();
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await b.WaitAsync(Wait, Ct)).Kind);
        Assert.Equal([EInvoiceDeliveryState.ReceiverRejected], Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel).Select(e => e.Status).ToArray());
        Assert.Equal(OutboundEInvoiceStatus.ReceiverRejected, OutboundState(two.Kernel)!.Status);
    }

    [Fact]
    public async Task N123_an_answer_that_arrives_while_the_lease_is_still_held_is_recorded()
    {
        // [SCENARIO] N123 control (N115): the check drops only answers of a lost lease. A's answer arrives at T + 4 min,
        // within its lease, and is recorded; dropping every slow answer would never record a status from a slow operator.
        var two = await Instances.CreateAsync();
        var inHand = two.ChannelA.HoldAnswer(1);
        var a = Task.Run(() => two.A.RefreshStatusesAsync(Company, Ct), Ct);
        await inHand.Entered.WaitAsync(Wait, Ct);

        two.Clock.Now = T + TimeSpan.FromMinutes(4);
        inHand.Release();

        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await a.WaitAsync(Wait, Ct)).Kind);
        Assert.Equal([EInvoiceDeliveryState.Delivered], Logged<EInvoiceDeliveryStatusRecorded>(two.Kernel).Select(e => e.Status).ToArray());
        Assert.DoesNotContain(two.LogA.Entries, e => e.Level >= LogLevel.Warning);
    }
}
