using System.Collections;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 6 and 8, the open points of the review of #899 (ES29q2, ES29t2 to ES29t4).
/// Written with the code, not before it: how long a receiver list may be and take, and when one that failed is read again.
/// </summary>
public sealed class RegisterOpenPointTests
{
    private const string NotStored = "e-invoice.register-not-stored";

    private static readonly DateTimeOffset Night = new(2026, 11, 5, 0, 30, 0, TimeSpan.Zero);

    private static readonly TimeOnly SyncAt = new(0, 30);

    private static readonly string[] Copy = ["10000001", "10000002"];

    /// <summary>A list that says how long it is and has only these numbers: millions of real ones would only slow the test down.</summary>
    private sealed class LongList(int count, params string[] numbers) : IReadOnlyList<string>
    {
        public int Count => count;

        public string this[int index] => numbers[index];

        public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)numbers).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A copy of 10000001 and 10000002 read at <see cref="Night"/>, and the next night's clock.</summary>
    private static async Task<(RegisterChannel Channel, InMemoryEInvoiceReceiverStore Store, TestClock Clock)> CopiedAsync()
    {
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock);
        var store = new InMemoryEInvoiceReceiverStore();
        await store.ReplaceAsync(channel.Code, channel.Environment, Copy, Night, Ct);
        clock.Advance(TimeSpan.FromDays(1));
        return (channel, store, clock);
    }

    // ---- ES29q2: a list that does not come -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29q2_a_list_that_does_not_come_is_a_failed_sync(bool heedsCancellation)
    {
        // [SCENARIO] ES29q2: a listing that hangs would hold the poll cycle, and with it every company's received invoices.
        var (channel, store, clock) = await CopiedAsync();
        var never = new TaskCompletionSource();
        channel.WhileListing = cancellationToken => heedsCancellation ? Task.Delay(Timeout.Infinite, cancellationToken) : never.Task;
        // The limit is real time. 3 s, as in ES29q (the review of #1010); the listing still has to wait the whole limit out.
        var sync = new EInvoiceRegisterSync(store, clock) { ListTimeout = TimeSpan.FromSeconds(3) };

        var outcome = await sync.RunAsync(channel, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal((EInvoiceRegisterSyncKind.Failed, 2, EInvoiceErrors.ChannelUnavailable), (outcome.Kind, outcome.Count, outcome.Error?.Code));
        Assert.Equal("no answer within 3 s", outcome.Error!.Message);
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, Copy, []);

        // The right to sync was given back, so the next list is taken.
        channel.WhileListing = null;
        channel.Listed = ["10000003"];
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await sync.RunAsync(channel, Ct)).Kind);
        never.SetResult();
    }

    [Fact]
    public void ES29q2_a_list_may_take_ten_minutes_when_nobody_says_otherwise() =>
        Assert.Equal(TimeSpan.FromMinutes(10), new EInvoiceRegisterSync(new InMemoryEInvoiceReceiverStore(), new TestClock(Night)).ListTimeout);

    // ---- ES29t2: a list that is too long -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(2_000_000, true)]
    [InlineData(2_000_001, false)]
    public async Task ES29t2_a_list_of_more_than_two_million_entries_is_not_stored(int entries, bool taken)
    {
        // [SCENARIO] ES29t2: the whole list is held in memory. The limit is said in the error, so whoever runs the server sees it.
        var (channel, store, clock) = await CopiedAsync();
        channel.Listed = new LongList(entries, "10000003");

        var outcome = await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct);

        Assert.Equal(taken ? EInvoiceRegisterSyncKind.Completed : EInvoiceRegisterSyncKind.Failed, outcome.Kind);
        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, taken ? ["10000003"] : Copy, taken ? Copy : ["10000003"]);
        var status = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal(taken ? null : NotStored, status.ErrorCode);
        if (!taken)
        {
            Assert.Contains("2000000", status.ErrorMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ES29t2_an_entry_longer_than_any_customers_number_is_left_out()
    {
        // [SCENARIO] ES29t2: a customer's registration number has at most 50 characters, so no longer entry can be anybody's; the
        // spaces between do not count. And of an entry with a NUL nothing is kept: its rest could be another company's number.
        var (channel, store, clock) = await CopiedAsync();
        var longest = new string('1', 50);
        channel.Listed = ["10000003", string.Join(' ', longest.Chunk(5).Select(c => new string(c))), new string('2', 51), "1000\00004"];

        Assert.Equal(new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Completed, 2, null), await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct));

        await ReceiverStoreChecks.HoldsExactlyAsync(store, channel.Code, channel.Environment, ["10000003", longest], [new string('2', 51), new string('2', 50), "10000004", "1000"]);
    }

    // ---- ES29t3, ES29t4: when a sync is due -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29t3_a_first_list_that_cannot_be_stored_is_not_read_again_for_15_minutes()
    {
        // [SCENARIO] ES29t3: before the first success every cycle asks for the list (ES15), because automatic sends wait for it.
        // When it is our own database that cannot take it, that would fetch the whole list every few minutes.
        var clock = new TestClock(Night);
        var channel = new RegisterChannel(clock) { Listed = new LongList(2_000_001) };
        var store = new InMemoryEInvoiceReceiverStore();
        Assert.True(await DueAsync(TimeSpan.Zero));

        Assert.Equal(EInvoiceRegisterSyncKind.Failed, (await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct)).Kind);
        Assert.Equal(NotStored, (await store.StatusAsync(channel.Code, channel.Environment, Ct)).ErrorCode);
        Assert.False(await DueAsync(TimeSpan.FromMinutes(1)));
        Assert.False(await DueAsync(TimeSpan.FromMinutes(14)));
        Assert.True(await DueAsync(TimeSpan.FromMinutes(15)));
        Assert.True(await DueAsync(TimeSpan.FromDays(-1))); // the clock was set back

        // An operator that cannot be reached is another matter: it is asked in every cycle, as ES15 says.
        channel.ListFault = () => new EInvoiceChannelUnavailableException("connection refused");
        clock.Advance(TimeSpan.FromMinutes(15));
        await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct);
        Assert.True(EInvoiceRegisterSync.IsDue(await store.StatusAsync(channel.Code, channel.Environment, Ct), clock.Now.AddMinutes(2), SyncAt));

        async Task<bool> DueAsync(TimeSpan after) =>
            EInvoiceRegisterSync.IsDue(await store.StatusAsync(channel.Code, channel.Environment, Ct), Night + after, SyncAt);
    }

    [Theory]
    [InlineData(24 * 60, null, true)] // the last success lies a day ahead: the clock was set back since
    [InlineData(30, null, false)] // half an hour ahead: two servers' clocks differ a little
    [InlineData(-24 * 60, 24 * 60, true)] // the last failed try lies a day ahead
    [InlineData(-24 * 60, 30, false)] // half an hour ahead: within the hour, whichever way
    [InlineData(24 * 60, -10, false)] // both: it failed ten minutes ago
    public void ES29t4_a_clock_that_was_set_back_does_not_put_the_next_sync_off(int succeeded, int? failed, bool due)
    {
        // [SCENARIO] ES29t4, in minutes from now: 10:00, so today's sync at 00:30 is over.
        var now = new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);
        var status = new EInvoiceRegisterStatus(
            now.AddMinutes(succeeded),
            now.AddMinutes(failed ?? succeeded),
            2,
            failed is null ? null : EInvoiceErrors.ChannelUnavailable,
            failed is null ? null : "connection refused");

        Assert.Equal(due, EInvoiceRegisterSync.IsDue(status, now, SyncAt));
    }
}
