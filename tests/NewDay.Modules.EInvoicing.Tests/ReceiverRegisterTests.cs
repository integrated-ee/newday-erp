using System.Globalization;
using CsCheck;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, scenarios 2 (ES10–ES14, ES16, ES17) and decisions 6–8: the copy of the operator's
/// receiver list. The same checks of the store run on PostgreSQL in <see cref="ChannelSeamPostgresTests"/>, where ES18 is.
/// ES15 starts a server and is in the host tests.
/// </summary>
public sealed class ReceiverRegisterTests
{
    private static readonly DateTimeOffset Night = new(2026, 11, 5, 0, 30, 0, TimeSpan.Zero);

    private static readonly TimeOnly SyncAt = new(0, 30);

    /// <summary><paramref name="count"/> different registration numbers from <paramref name="first"/> on.</summary>
    private static string[] Numbers(int count, int first = 10_000_000) => [.. Enumerable.Range(first, count).Select(n => n.ToString(CultureInfo.InvariantCulture))];

    /// <summary>A register channel, its copy and a clock.</summary>
    private sealed class World
    {
        public World() => Channel = new RegisterChannel(Clock);

        public TestClock Clock { get; } = new(Night);

        public RegisterChannel Channel { get; }

        public InMemoryEInvoiceReceiverStore Store { get; } = new();

        public Task<EInvoiceRegisterSyncOutcome> SyncAsync(int? smallestRegister = null) => new EInvoiceRegisterSync(Store, Clock, smallestRegister).RunAsync(Channel, Ct);

        /// <summary>The channel lists <paramref name="numbers"/> and is synced; that must work.</summary>
        public async Task GivenCopyAsync(params string[] numbers)
        {
            Channel.Listed = numbers;
            Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await SyncAsync()).Kind);
            Clock.Advance(TimeSpan.FromDays(1));
        }

        public Task<EInvoiceRegisterStatus> StatusAsync() => Store.StatusAsync(Channel.Code, Channel.Environment, Ct);

        /// <summary>The copy holds exactly <paramref name="expected"/> and none of <paramref name="others"/>.</summary>
        public Task AssertCopyAsync(IReadOnlyCollection<string> expected, IReadOnlyCollection<string>? others = null) =>
            ReceiverStoreChecks.HoldsExactlyAsync(Store, Channel.Code, Channel.Environment, expected, others ?? []);
    }

    [Fact]
    public async Task ES10_a_sync_keeps_each_number_once_without_spaces()
    {
        // [SCENARIO] ES10
        var world = new World();
        world.Channel.Listed = [" 1000 0001", "10000002", "10000001", ""];

        var outcome = await world.SyncAsync();

        Assert.Equal(new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Completed, 2, null), outcome);
        await world.AssertCopyAsync(["10000001", "10000002"], ["", " ", " 1000 0001"]);
        Assert.Equal(new EInvoiceRegisterStatus(Night, Night, 2, null, null), await world.StatusAsync());
    }

    [Fact]
    public async Task ES11_a_sync_replaces_the_whole_copy()
    {
        // [SCENARIO] ES11: A left the operator's list, C came.
        var world = new World();
        await world.GivenCopyAsync("10000001", "10000002");
        world.Channel.Listed = ["10000002", "10000003"];

        var outcome = await world.SyncAsync();

        Assert.Equal((EInvoiceRegisterSyncKind.Completed, 2), (outcome.Kind, outcome.Count));
        await world.AssertCopyAsync(["10000002", "10000003"], ["10000001"]);
    }

    [Theory]
    [InlineData("unreachable", "e-invoice.channel-unavailable", "timeout after 120 s")]
    [InlineData("refused", "fake.closed", "The list is closed for maintenance.")]
    [InlineData("empty", RegisterEmpty, null)]
    [InlineData("blank", RegisterEmpty, null)]
    public async Task ES12_a_failed_sync_says_why_and_changes_nothing(string failure, string code, string? cause)
    {
        // [SCENARIO] ES12. "blank": a list of blanks holds no number, so it is an empty list; storing it would empty the copy.
        var world = new World();
        await world.GivenCopyAsync("10000001");
        world.Channel.Listed = failure == "blank" ? ["", "  "] : [];
        world.Channel.ListFault = failure switch
        {
            "unreachable" => () => new EInvoiceChannelUnavailableException("timeout after 120 s"),
            "refused" => () => new EInvoiceChannelRefusedException(new EInvoiceProblem("fake.closed", "The list is closed for maintenance.")),
            _ => null,
        };

        var outcome = await world.SyncAsync();

        Assert.Equal((EInvoiceRegisterSyncKind.Failed, code), (outcome.Kind, outcome.Error?.Code));
        await world.AssertCopyAsync(["10000001"]);
        var status = await world.StatusAsync();
        Assert.Equal((Night, Night.AddDays(1), 1, code), (status.LastSuccessAt, status.LastAttemptAt, status.Count, status.ErrorCode));
        Assert.False(string.IsNullOrWhiteSpace(status.ErrorMessage), "The status names the error.");
        if (cause is not null)
        {
            Assert.Contains(cause, status.ErrorMessage, StringComparison.Ordinal);
        }

        // The next good list replaces the copy and clears the error.
        world.Channel.ListFault = null;
        world.Channel.Listed = ["10000002"];
        world.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await world.SyncAsync()).Kind);
        await world.AssertCopyAsync(["10000002"], ["10000001"]);
        Assert.Equal(new EInvoiceRegisterStatus(world.Clock.Now, world.Clock.Now, 1, null, null), await world.StatusAsync());
    }

    [Fact]
    public async Task ES12_before_the_first_success_a_failed_sync_leaves_the_register_never_synced()
    {
        // [SCENARIO] ES12 on an empty copy: "no sync has ever succeeded" (decisions 8 and 9) stays true.
        var world = new World();
        world.Channel.ListFault = () => new EInvoiceChannelUnavailableException("timeout after 120 s");

        Assert.Equal(EInvoiceRegisterSyncKind.Failed, (await world.SyncAsync()).Kind);

        var status = await world.StatusAsync();
        Assert.Equal((null, Night, 0, "e-invoice.channel-unavailable"), (status.LastSuccessAt, status.LastAttemptAt, status.Count, status.ErrorCode));
    }

    [Theory]
    [InlineData(1_000, 499, false)]
    [InlineData(1_000, 500, true)]
    [InlineData(1_001, 500, false)] // 500 is fewer than half of 1,001
    [InlineData(1_001, 501, true)]
    [InlineData(999, 1, true)] // ES14: a small copy may shrink to anything but nothing
    public async Task ES13_ES14_a_list_of_less_than_half_is_not_believed_when_the_copy_is_large(int copy, int listed, bool accepted)
    {
        // [SCENARIO] ES13, ES14: the new numbers are all others, so any change of the copy shows.
        var world = new World();
        var old = Numbers(copy);
        await world.GivenCopyAsync(old);
        var list = Numbers(listed, 20_000_000);
        world.Channel.Listed = list;

        var outcome = await world.SyncAsync();

        if (accepted)
        {
            Assert.Equal(new EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind.Completed, listed, null), outcome);
            await world.AssertCopyAsync(list, old);
        }
        else
        {
            Assert.Equal((EInvoiceRegisterSyncKind.Failed, RegisterIncomplete), (outcome.Kind, outcome.Error?.Code));
            await world.AssertCopyAsync(old, list);
            Assert.Equal((Night, RegisterIncomplete), ((await world.StatusAsync()).LastSuccessAt, (await world.StatusAsync()).ErrorCode));
        }
    }

    [Fact]
    public async Task ES13_a_list_is_measured_by_the_numbers_it_holds_not_by_its_rows()
    {
        // [SCENARIO] ES13 with decision 7 ("each once"): 499 numbers, every one listed three times, are still 499.
        var world = new World();
        await world.GivenCopyAsync(Numbers(1_000));
        world.Channel.Listed = [.. Numbers(499), .. Numbers(499), .. Numbers(499)];

        Assert.Equal(RegisterIncomplete, (await world.SyncAsync()).Error?.Code);
        await world.AssertCopyAsync(Numbers(1_000));
    }

    [Theory]
    [InlineData(1_000, 499, 400, true)]
    [InlineData(1_000, 499, 499, true)] // "at least that many"
    [InlineData(1_000, 499, 500, false)]
    [InlineData(1_000, 600, 2_000, true)] // it accepts more lists, never fewer: 600 is no less than half
    [InlineData(999, 1, 500, true)]
    public async Task ES13a_the_server_setting_accepts_a_list_that_reaches_it(int copy, int listed, int smallestRegister, bool accepted)
    {
        // [SCENARIO] ES13a: EInvoicing:SmallestRegister, for a list that really halved.
        var world = new World();
        await world.GivenCopyAsync(Numbers(copy));
        world.Channel.Listed = Numbers(listed);

        var outcome = await world.SyncAsync(smallestRegister);

        Assert.Equal(accepted ? (EInvoiceRegisterSyncKind.Completed, null) : (EInvoiceRegisterSyncKind.Failed, RegisterIncomplete), (outcome.Kind, outcome.Error?.Code));
        await world.AssertCopyAsync(Numbers(accepted ? listed : copy));
        Assert.Equal("EInvoicing:SmallestRegister", EInvoiceRegisterSync.SmallestRegisterKey);
    }

    // ---- ES16, ES17: when a sync is due --------------------------------------------------------------------------

    private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 11, day, hour, minute, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(5, 23, 0, false)]
    [InlineData(6, 0, 29, false)]
    [InlineData(6, 0, 30, true)]
    [InlineData(8, 12, 0, true)] // the server was off for two nights
    public void ES16_after_a_success_the_next_sync_is_due_at_the_daily_time(int day, int hour, int minute, bool due)
    {
        // [SCENARIO] ES16: the last success was on 5 November at 00:31.
        var status = new EInvoiceRegisterStatus(At(5, 0, 31), At(5, 0, 31), 10, null, null);

        Assert.Equal(due, EInvoiceRegisterSync.IsDue(status, At(day, hour, minute), SyncAt));
    }

    [Theory]
    [InlineData(5, 22, 14, false)]
    [InlineData(5, 22, 15, true)]
    public void ES16_the_daily_time_is_the_servers_setting(int day, int hour, int minute, bool due)
    {
        // [SCENARIO] ES16 with EInvoicing:RegisterSyncAt 22:15; the last success was the evening before, at 22:16.
        var status = new EInvoiceRegisterStatus(At(4, 22, 16), At(4, 22, 16), 10, null, null);

        Assert.Equal(due, EInvoiceRegisterSync.IsDue(status, At(day, hour, minute), new TimeOnly(22, 15)));
    }

    [Theory]
    [InlineData(0, 40, false)]
    [InlineData(1, 29, false)]
    [InlineData(1, 30, true)]
    [InlineData(3, 0, true)]
    public void ES17_a_failed_sync_is_tried_again_after_an_hour(int hour, int minute, bool due)
    {
        // [SCENARIO] ES17: a success yesterday, and today's sync failed at 00:30.
        var status = new EInvoiceRegisterStatus(At(4, 0, 30), At(5, 0, 30), 10, "e-invoice.channel-unavailable", "timeout after 120 s");

        Assert.Equal(due, EInvoiceRegisterSync.IsDue(status, At(5, hour, minute), SyncAt));
    }

    [Theory]
    [InlineData(0, 40)]
    [InlineData(1, 29)]
    [InlineData(1, 30)]
    [InlineData(17, 5)]
    public void ES17_until_the_first_success_a_sync_is_due_at_every_cycle(int hour, int minute)
    {
        // [SCENARIO] ES17: never synced, with and without a failure at 00:30.
        Assert.True(EInvoiceRegisterSync.IsDue(new EInvoiceRegisterStatus(null, At(5, 0, 30), 0, "e-invoice.channel-unavailable", "timeout after 120 s"), At(5, hour, minute), SyncAt));
        Assert.True(EInvoiceRegisterSync.IsDue(new EInvoiceRegisterStatus(null, null, 0, null, null), At(5, hour, minute), SyncAt));
    }

    [Fact]
    public async Task ES17_a_night_of_failures_is_tried_every_hour_until_the_list_comes()
    {
        // [SCENARIO] ES17 through the sync itself: what a sync leaves in the status decides when the next one is due.
        var world = new World();
        await world.GivenCopyAsync("10000001");
        world.Channel.ListFault = () => new EInvoiceChannelUnavailableException("timeout after 120 s");
        var ran = new List<DateTimeOffset>();
        while (world.Clock.Now <= At(7, 0, 40))
        {
            if (EInvoiceRegisterSync.IsDue(await world.StatusAsync(), world.Clock.Now, SyncAt))
            {
                ran.Add(world.Clock.Now);
                world.Channel.ListFault = world.Clock.Now >= At(6, 3, 0) ? null : world.Channel.ListFault;
                await world.SyncAsync();
            }

            world.Clock.Advance(TimeSpan.FromMinutes(10));
        }

        Assert.Equal([At(6, 0, 30), At(6, 1, 30), At(6, 2, 30), At(6, 3, 30), At(7, 0, 30)], ran);
    }

    [Fact]
    public Task The_store_keeps_copies_apart_and_reports_where_each_stands() => ReceiverStoreChecks.ContractAsync(new InMemoryEInvoiceReceiverStore());

    [Fact]
    public async Task While_one_sync_runs_another_does_nothing()
    {
        // [SCENARIO] ES18's rule on the in-memory store; ES18 itself is on PostgreSQL.
        var store = new InMemoryEInvoiceReceiverStore();
        await ReceiverStoreChecks.OnlyOneSyncsAsync(store, store);
    }

    // ---- The invariant -------------------------------------------------------------------------------------------

    private enum Answer
    {
        List,
        Unreachable,
        Refused,
    }

    [Fact]
    public void The_register_is_always_exactly_the_last_accepted_list()
    {
        // [INVARIANT] "The register is always exactly the last accepted list. A failed sync changes nothing." For any
        // sequence of lists (small, large, empty, halved, with duplicates and spaces) and failures, against a model.
        var step = Gen.Select(
            Gen.Frequency((6, Gen.Const(Answer.List)), (1, Gen.Const(Answer.Unreachable)), (1, Gen.Const(Answer.Refused))),
            Gen.OneOf(Gen.Const(0), Gen.Int[1, 5], Gen.OneOf(Gen.Const(499), Gen.Const(500), Gen.Const(501), Gen.Const(999), Gen.Const(1_000), Gen.Const(1_001), Gen.Const(1_300))),
            Gen.Int[0, 3],
            Gen.Bool);
        step.Array[1, 8].Sample(
            steps =>
            {
                var world = new World();
                var copy = new HashSet<string>(StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                DateTimeOffset? lastSuccess = null;
                foreach (var (answer, size, offset, untidy) in steps)
                {
                    world.Clock.Advance(TimeSpan.FromHours(1));
                    var list = Numbers(size, 10_000_000 + (offset * 200));
                    seen.UnionWith(list);
                    world.Channel.Listed = untidy ? [.. list.Select(n => n[..4] + " " + n[4..]), "", .. list] : list;
                    world.Channel.ListFault = answer switch
                    {
                        Answer.Unreachable => () => new EInvoiceChannelUnavailableException("down"),
                        Answer.Refused => () => new EInvoiceChannelRefusedException(new EInvoiceProblem("fake.closed", "No.")),
                        _ => null,
                    };
                    var expected = answer switch
                    {
                        Answer.Unreachable => "e-invoice.channel-unavailable",
                        Answer.Refused => "fake.closed",
                        _ when size == 0 => RegisterEmpty,
                        _ when copy.Count >= 1_000 && size * 2 < copy.Count => RegisterIncomplete,
                        _ => null,
                    };

                    var outcome = world.SyncAsync().GetAwaiter().GetResult();

                    Assert.Equal((expected is null ? EInvoiceRegisterSyncKind.Completed : EInvoiceRegisterSyncKind.Failed, expected), (outcome.Kind, outcome.Error?.Code));
                    if (expected is null)
                    {
                        copy = new HashSet<string>(list, StringComparer.Ordinal);
                        lastSuccess = world.Clock.Now;
                    }

                    world.AssertCopyAsync(copy, seen.Except(copy).ToArray()).GetAwaiter().GetResult();
                    var status = world.StatusAsync().GetAwaiter().GetResult();
                    Assert.Equal((lastSuccess, world.Clock.Now, expected), (status.LastSuccessAt, status.LastAttemptAt, status.ErrorCode));
                }
            },
            iter: 40,
            threads: 1);
    }
}

/// <summary>What every <see cref="IEInvoiceReceiverStore"/> does, in memory and on PostgreSQL.</summary>
public static class ReceiverStoreChecks
{
    private static readonly DateTimeOffset T = new(2026, 11, 5, 0, 30, 0, TimeSpan.Zero);

    public static async Task HoldsExactlyAsync(IEInvoiceReceiverStore store, string channel, string environment, IReadOnlyCollection<string> expected, IReadOnlyCollection<string> others)
    {
        Assert.Equal(expected.Count, (await store.StatusAsync(channel, environment, Ct)).Count);
        foreach (var number in expected)
        {
            Assert.True(await store.ContainsAsync(channel, environment, number, Ct), $"The copy must hold {number}.");
        }

        foreach (var number in others)
        {
            Assert.False(await store.ContainsAsync(channel, environment, number, Ct), $"The copy must not hold '{number}'.");
        }
    }

    public static async Task ContractAsync(IEInvoiceReceiverStore store)
    {
        // Never synced: no success and no attempt.
        Assert.Equal(new EInvoiceRegisterStatus(null, null, 0, null, null), await store.StatusAsync("fake", "live", Ct));
        Assert.False(await store.ContainsAsync("fake", "live", "10000001", Ct));

        // One copy per channel and environment (decision 2): a number of the test service says nothing about the live one.
        await store.ReplaceAsync("fake", "test", ["10000001", "10000002"], T, Ct);
        await store.ReplaceAsync("other", "live", ["10000003"], T, Ct);
        await HoldsExactlyAsync(store, "fake", "test", ["10000001", "10000002"], ["10000003"]);
        await HoldsExactlyAsync(store, "other", "live", ["10000003"], ["10000001", "10000002"]);
        await HoldsExactlyAsync(store, "fake", "live", [], ["10000001", "10000002", "10000003"]);
        Assert.Null((await store.StatusAsync("fake", "live", Ct)).LastSuccessAt);

        // A failure keeps the copy and the last success; the next success replaces the copy and clears the error.
        await store.RecordFailureAsync("fake", "test", new EInvoiceProblem("fake.closed", "The list is closed."), T.AddHours(1), Ct);
        Assert.Equal(new EInvoiceRegisterStatus(T, T.AddHours(1), 2, "fake.closed", "The list is closed."), await store.StatusAsync("fake", "test", Ct));
        await HoldsExactlyAsync(store, "fake", "test", ["10000001", "10000002"], []);
        await store.ReplaceAsync("fake", "test", ["10000002", "10000004"], T.AddHours(2), Ct);
        Assert.Equal(new EInvoiceRegisterStatus(T.AddHours(2), T.AddHours(2), 2, null, null), await store.StatusAsync("fake", "test", Ct));
        await HoldsExactlyAsync(store, "fake", "test", ["10000002", "10000004"], ["10000001"]);
        Assert.Equal(new EInvoiceRegisterStatus(T, T, 1, null, null), await store.StatusAsync("other", "live", Ct));

        // The lock is per channel and environment, held by one, and given back when it is disposed.
        var held = await store.TryLockAsync("fake", "test", Ct);
        Assert.NotNull(held);
        Assert.Null(await store.TryLockAsync("fake", "test", Ct));
        var otherEnvironment = await store.TryLockAsync("fake", "live", Ct);
        Assert.NotNull(otherEnvironment);
        await otherEnvironment.DisposeAsync();
        await held.DisposeAsync();
        var again = await store.TryLockAsync("fake", "test", Ct);
        Assert.NotNull(again);
        await again.DisposeAsync();
    }

    /// <summary>ES18: two instances, each with its own store over the same copy, sync at once.</summary>
    public static async Task OnlyOneSyncsAsync(IEInvoiceReceiverStore first, IEInvoiceReceiverStore second)
    {
        var clock = new TestClock(T);
        var listing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = new RegisterChannel(clock)
        {
            Listed = ["10000001"],
            WhileListing = async cancellationToken =>
            {
                listing.TrySetResult();
                await answer.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            },
        };

        var running = new EInvoiceRegisterSync(first, clock).RunAsync(channel, Ct);
        await Task.WhenAny(listing.Task, running).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(running.IsCompleted, "Test setup: the first sync must be waiting for the operator's list.");
        var other = await new EInvoiceRegisterSync(second, clock).RunAsync(channel, Ct);
        var meanwhile = await second.StatusAsync(channel.Code, channel.Environment, Ct);
        answer.SetResult();
        var completed = await running;

        Assert.Equal((EInvoiceRegisterSyncKind.AlreadyRunning, null), (other.Kind, other.Error));
        Assert.Equal(new EInvoiceRegisterStatus(null, null, 0, null, null), meanwhile); // it recorded no failure
        Assert.Equal((EInvoiceRegisterSyncKind.Completed, 1), (completed.Kind, completed.Count));
        Assert.Equal(1, channel.Lists);
        Assert.Equal(new EInvoiceRegisterStatus(T, T, 1, null, null), await second.StatusAsync(channel.Code, channel.Environment, Ct));

        // Both a sync that worked and one that failed give the right to sync back.
        channel.WhileListing = null;
        channel.ListFault = () => new EInvoiceChannelUnavailableException("down");
        Assert.Equal(EInvoiceRegisterSyncKind.Failed, (await new EInvoiceRegisterSync(second, clock).RunAsync(channel, Ct)).Kind);
        channel.ListFault = null;
        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await new EInvoiceRegisterSync(first, clock).RunAsync(channel, Ct)).Kind);
        Assert.Equal(3, channel.Lists);
    }
}
