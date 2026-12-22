using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 6 as decided on 22 Dec 2026: whatever goes wrong while a channel lists its
/// receivers is a failed sync that keeps the old list, and an empty list is refused whatever the server's setting says. The
/// failures a channel means to report are ES12, in <see cref="ReceiverRegisterTests"/>.
/// </summary>
public sealed class RegisterListingFaultTests
{
    private const string Private = "row 17: Jaan Tamm, Harbour street 9";

    private static readonly DateTimeOffset Night = new(2026, 11, 5, 0, 30, 0, TimeSpan.Zero);

    private static readonly TimeOnly SyncAt = new(0, 30);

    /// <summary>A copy of 10000001 and 10000002 read at <see cref="Night"/>, and the next night's clock.</summary>
    private static async Task<(RegisterChannel Channel, InMemoryEInvoiceReceiverStore Store, TestClock Clock)> CopiedAsync()
    {
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock) { Listed = ["10000001", "10000002"] };
        var store = new InMemoryEInvoiceReceiverStore();
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct)).Kind);
        clock.Advance(TimeSpan.FromDays(1));
        return (channel, store, clock);
    }

    [Theory]
    [InlineData("a defect", nameof(InvalidOperationException))]
    [InlineData("a timeout of the client's own", nameof(TaskCanceledException))]
    [InlineData("no list at all", nameof(ArgumentNullException))]
    public async Task An_unexpected_exception_while_listing_is_a_failed_sync_that_keeps_the_old_list(string what, string kind)
    {
        // [SCENARIO] ES12a, decided 22 Dec 2026. A timeout that a client reports as a cancellation is a failure too: nobody
        // stopped the server. The status names the kind of the exception and nothing of its message.
        var (channel, store, clock) = await CopiedAsync();
        channel.ListFault = what switch
        {
            "a defect" => () => new InvalidOperationException(Private),
            "a timeout of the client's own" => () => new TaskCanceledException(Private),
            _ => null,
        };
        if (what == "no list at all")
        {
            channel.Listed = null!;
        }

        var outcome = await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct);

        Assert.Equal((EInvoiceRegisterSyncKind.Failed, 2, EInvoiceErrors.ChannelRejected), (outcome.Kind, outcome.Count, outcome.Error?.Code));
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, ["10000001", "10000002"], []);
        var status = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal((Night, Night.AddDays(1), 2, EInvoiceErrors.ChannelRejected), (status.LastSuccessAt, status.LastAttemptAt, status.Count, status.ErrorCode));
        Assert.Contains(kind, status.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Tamm", status.ErrorMessage, StringComparison.Ordinal);

        // It is tried again an hour later like any failed sync, and the next good list is taken over.
        Assert.False(EInvoiceRegisterSync.IsDue(status, Night.AddDays(1).AddMinutes(59), SyncAt));
        Assert.True(EInvoiceRegisterSync.IsDue(status, Night.AddDays(1).AddHours(1), SyncAt));
        channel.ListFault = null;
        channel.Listed = ["10000003"];
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Completed, 1, null), await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct));
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, ["10000003"], ["10000001", "10000002"]);
    }

    [Fact]
    public async Task A_sync_that_stops_with_the_server_records_nothing_and_gives_the_right_to_sync_back()
    {
        // [SCENARIO] ES12a, the last sentence. A cancellation that is ours is no failure of the operator: the next start is not
        // told of one, and it can sync at once.
        var (channel, store, clock) = await CopiedAsync();
        var before = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        using var stopping = new CancellationTokenSource();
        channel.WhileListing = async cancellationToken =>
        {
            await stopping.CancelAsync();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EInvoiceRegisterSync(store, clock).RunAsync(channel, stopping.Token));

        Assert.Equal(before, await store.StatusAsync(channel.Code, channel.Environment, Ct));
        channel.WhileListing = null;
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct)).Kind);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task An_empty_list_is_refused_whatever_the_setting_says(int smallestRegister, bool blanks)
    {
        // [SCENARIO] ES13b, decided 22 Dec 2026: "at least that many" would hold for an empty list and EInvoicing:SmallestRegister
        // 0, but an operator without a single receiver is an operator that answered wrongly.
        var (channel, store, clock) = await CopiedAsync();
        channel.Listed = blanks ? ["", " ", "\u200B"] : [];

        var outcome = await new EInvoiceRegisterSync(store, clock, smallestRegister).RunAsync(channel, Ct);

        Assert.Equal((EInvoiceRegisterSyncKind.Failed, 2, RegisterEmpty), (outcome.Kind, outcome.Count, outcome.Error?.Code));
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, ["10000001", "10000002"], []);
        Assert.Equal(Night, (await store.StatusAsync(channel.Code, channel.Environment, Ct)).LastSuccessAt);
    }

    [Fact]
    public async Task An_empty_first_list_leaves_the_register_never_synced()
    {
        // [SCENARIO] Decision 8: "until the first success" goes on, so an automatic send waits instead of finding nobody.
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock);
        var store = new InMemoryEInvoiceReceiverStore();

        var outcome = await new EInvoiceRegisterSync(store, clock, smallestRegister: 0).RunAsync(channel, Ct);

        Assert.Equal((EInvoiceRegisterSyncKind.Failed, 0, RegisterEmpty), (outcome.Kind, outcome.Count, outcome.Error?.Code));
        var status = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal((null, Night, 0, RegisterEmpty), (status.LastSuccessAt, status.LastAttemptAt, status.Count, status.ErrorCode));
        Assert.True(EInvoiceRegisterSync.IsDue(status, Night.AddMinutes(1), SyncAt));
    }
}
