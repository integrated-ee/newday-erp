using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, WL37 to WL39 and WL41 (#1061): a failure of the moment is no try of an e-invoice, what the
/// channel's call throws always is, and no wait outlives the time for which the operator knows the key. Written with the code.
/// </summary>
public sealed class PassingFailureTests
{
    private static readonly DateTimeOffset T = Start;

    /// <summary>SI-1 and SI-2, posted and marked to be sent by themselves, or requested by a person.</summary>
    private static (SendRig Rig, Queue<Exception> Database) Rig(bool automatic = false)
    {
        var clock = new TestClock(T);
        var kernel = automatic
            ? NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), InvoiceTo(Buyer1))
            : NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send("SI-1"), InvoiceTo(Buyer1), Send("SI-2"));
        var state = DispatchProxy.Create<IStateStore, FailingState>();
        ((FailingState)(object)state).Inner = kernel;
        return (new SendRig(kernel, clock, new SeamChannel(clock), state: state), ((FailingState)(object)state).Failures);
    }

    private static Exception Failure(string kind) => kind switch
    {
        "the connection is lost" => new NpgsqlException("injected", new IOException("injected")),
        "a time limit" => new TimeoutException("injected"),
        "a time limit inside" => new InvalidOperationException("injected", new TimeoutException("injected")),
        "a conflict" => new KernelConflictException("injected"),
        _ => new InvalidOperationException("injected"),
    };

    private static void Fail(Queue<Exception> database, string kind, int times)
    {
        for (var i = 0; i < times; i++)
        {
            database.Enqueue(Failure(kind));
        }
    }

    [Theory]
    [InlineData("the connection is lost")]
    [InlineData("a time limit")]
    [InlineData("a conflict")]
    public async Task WL37_a_request_whose_database_failed_before_the_call_is_sent_once_when_it_can_be(string kind)
    {
        // [SCENARIO] WL37, from the log: twelve deliveries, and an unexpected error has five. No row: that needs the database too.
        var (rig, database) = Rig();
        Fail(database, kind, 12);
        for (var delivery = 1; delivery <= 12; delivery++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        }

        Assert.Empty(database);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);

        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Single(rig.Channel.Sends);
    }

    [Fact]
    public async Task WL37_a_waiting_request_whose_database_fails_in_the_rounds_is_sent_once_when_it_can_be()
    {
        // [SCENARIO] WL37, in rounds: the channel was out first, so the request has a row.
        var (rig, database) = Rig();
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        rig.Channel.ComeUp();
        Fail(database, "the connection is lost", 12);

        var rounds = await rig.RoundsUntilAsync(T + TimeSpan.FromHours(6));

        Assert.Empty(database);
        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(rounds, r => r.Outcome.Kind != EInvoiceOutcomeKind.Waiting).Outcome.Kind);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(2, rig.Channel.Sends.Count);
        Assert.Single(rig.Channel.Delivered);
        Assert.Empty(await rig.RowsAsync());
    }

    [Theory]
    [InlineData("a time limit", false)]
    [InlineData("a time limit", true)]
    [InlineData("a time limit inside", false)]
    [InlineData("a time limit inside", true)]
    [InlineData("the connection is lost", false)]
    [InlineData("the connection is lost", true)]
    public async Task WL38_what_the_channels_call_throws_each_time_is_given_up_and_the_next_event_goes_on(string kind, bool automatic)
    {
        // [SCENARIO] WL38: a connector lets its own time limit out, or an error of its own store. That says nothing about our database,
        // and waiting for it without a limit would hold up the sends of every tenant.
        var (rig, _) = Rig(automatic);
        rig.Channel.SendFault = number => number == "SI-1" ? Failure(kind) : null;
        var checks = 0;
        rig.Channel.CheckFault = _ => ++checks <= 5 ? Failure(kind) : null;
        var (first, next) = automatic ? (Posting(rig.Kernel, "SI-1"), Posting(rig.Kernel, "SI-2")) : (Request(rig.Kernel, "SI-1"), Request(rig.Kernel, "SI-2"));

        for (var delivery = 1; delivery <= 4; delivery++)
        {
            var thrown = await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(first));
            Assert.IsNotType<EInvoiceChannelUnavailableException>(thrown);
        }

        var given = await rig.DeliverAsync(first);

        Assert.Equal(automatic ? EInvoiceOutcomeKind.AutoSendRefused : EInvoiceOutcomeKind.Failed, given.Kind);
        Assert.Equal(
            EInvoiceErrors.ChannelRejected,
            automatic ? Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel)).Problems).Code : Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(automatic ? EInvoiceOutcomeKind.Requested : EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(next)).Kind);
    }

    [Fact]
    public async Task WL39_only_the_failures_that_may_come_each_time_use_up_the_tries()
    {
        // [SCENARIO] WL39: four errors nobody expected among nine lost connections; the fifth is the last try.
        var (rig, database) = Rig();
        foreach (var kind in new[] { "the connection is lost", "a bug", "a bug", "the connection is lost", "a bug", "the connection is lost", "a bug" })
        {
            Fail(database, kind, kind == "a bug" ? 1 : 3);
        }

        while (database.Count > 0)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        }

        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Fail(database, "a bug", 1);

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceErrors.ChannelRejected, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(rig.Channel.Calls);
    }

    // ---- WL41: the 24 hours of the key, without a row -------------------------------------------------------------------------------

    /// <summary>SI-1 requested; until <paramref name="until"/> no command is stored and no waiting row is written.</summary>
    private static SendRig ReadOnlyUntil(DateTimeOffset until)
    {
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send("SI-1"));
        var waiting = DispatchProxy.Create<IEInvoiceWaitStore, FailingRows>();
        ((FailingRows)(object)waiting).Refuses = () => clock.Now < until;
        return new SendRig(kernel, clock, new SeamChannel(clock), workerKernel: new UnstorableKernel(kernel, _ => clock.Now < until), waiting: waiting);
    }

    private static async Task DeliverHourlyAsync(SendRig rig, int hours)
    {
        for (var hour = 0; hour < hours; hour++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel)));
            rig.Clock.Advance(TimeSpan.FromHours(1));
        }
    }

    [Fact]
    public async Task WL41_a_request_that_nothing_could_be_stored_for_is_not_sent_again_after_the_operator_may_have_forgotten_it()
    {
        // [SCENARIO] WL41: the operator accepts at once. For 25 hours neither its answer nor a waiting row can be stored.
        var rig = ReadOnlyUntil(T + TimeSpan.FromHours(25));
        await DeliverHourlyAsync(rig, 25);

        var outcome = await rig.DeliverAsync(Request(rig.Kernel));

        Assert.Equal(EInvoiceOutcomeKind.Failed, outcome.Kind);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, failed.Code);
        Assert.Contains("It is not known whether the e-invoice arrived.", failed.Message, StringComparison.Ordinal);
        Assert.All(rig.Channel.Calls, at => Assert.True(at < T + TimeSpan.FromHours(24), $"Called at {at:O}."));
        Assert.Single(rig.Channel.Delivered);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task WL41_a_row_that_comes_late_still_counts_the_24_hours_from_the_request()
    {
        // [SCENARIO] WL41: the rows can be written again after 23 hours, and the channel cannot be reached then.
        var rig = ReadOnlyUntil(T + TimeSpan.FromHours(23));
        await DeliverHourlyAsync(rig, 23);
        rig.Channel.GoDown();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        Assert.Equal(Request(rig.Kernel).CommittedAt, Assert.Single(await rig.RowsAsync()).FirstFailureAt);
    }

    [Fact]
    public async Task WL41_an_old_request_that_never_reached_the_operator_is_sent()
    {
        // [SCENARIO] WL41, the other side: the server was off, or the database failed before every call.
        var (rig, database) = Rig();
        Fail(database, "the connection is lost", 6);
        for (var delivery = 1; delivery <= 6; delivery++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        }

        rig.Clock.Advance(TimeSpan.FromHours(30));

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        Assert.Single(rig.Channel.Sends);
    }

    [Fact]
    public async Task WL41_an_old_request_of_which_nobody_can_say_whether_it_reached_the_operator_is_not_sent()
    {
        // [SCENARIO] WL41: the content store, which keeps what was tried, cannot be read.
        var (rig, _) = Rig();
        rig.Clock.Advance(TimeSpan.FromHours(30));
        rig.Blobs.Broken = _ => true;
        for (var delivery = 1; delivery <= 4; delivery++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        }

        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);

        Assert.Contains("It is not known whether the e-invoice arrived.", Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Message, StringComparison.Ordinal);
        Assert.Empty(rig.Channel.Calls);
    }

    [Fact]
    public async Task WL41_one_error_of_the_content_store_does_not_end_an_old_request()
    {
        // [SCENARIO] WL41: the server was off for 30 hours, and the first look fails.
        var (rig, _) = Rig();
        rig.Clock.Advance(TimeSpan.FromHours(30));
        rig.Blobs.Broken = _ => true;
        await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        rig.Blobs.Broken = _ => false;

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WL41_a_request_with_a_row_is_not_sent_again_and_again_after_the_24_hours_while_nothing_can_be_stored(bool fromTheLog)
    {
        // [SCENARIO] WL41: the operator is away at first, so the request has a row. Then the operator is back and accepts, and for more
        // than a day nothing can be stored: neither its answer nor that it answered. The log may deliver the request again too.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send("SI-1"));
        var readOnly = false;
        var waiting = DispatchProxy.Create<IEInvoiceWaitStore, FailingRows>();
        ((FailingRows)(object)waiting).Refuses = () => readOnly;
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), workerKernel: new UnstorableKernel(kernel, _ => readOnly), waiting: waiting);
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(kernel))).Kind);
        rig.Channel.ComeUp();
        readOnly = true;
        for (var hour = 1; hour <= 30; hour++)
        {
            clock.Advance(TimeSpan.FromHours(1));
            await Record.ExceptionAsync(rig.RoundAsync);
            if (fromTheLog)
            {
                await Record.ExceptionAsync(() => rig.DeliverAsync(Request(kernel)));
            }
        }

        Assert.All(rig.Channel.Calls, at => Assert.True(at < T + TimeSpan.FromHours(24), $"Called at {at:O}."));
        var calls = rig.Channel.Calls.Count;

        // The one try that is left tells what became of it.
        readOnly = false;
        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Equal(calls + 1, rig.Channel.Calls.Count);
        Assert.Single(rig.Channel.Delivered);
        Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
    }

    [Fact]
    public async Task WL37_a_database_that_fails_at_the_last_try_does_not_end_the_request()
    {
        // [SCENARIO] WL37: the operator was away for a day. At the last try it is our database that fails, before the call.
        var (rig, database) = Rig();
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        rig.Clock.Advance(TimeSpan.FromHours(25));
        rig.Channel.ComeUp();
        Fail(database, "the connection is lost", 1);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Empty(database);
        var rounds = await rig.RoundsUntilAsync(rig.Clock.Now + TimeSpan.FromMinutes(20));

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(rounds).Outcome.Kind);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task WL39_a_content_store_that_gives_up_by_itself_uses_up_the_tries(int hours)
    {
        // [SCENARIO] WL39: its client ends its own call, which looks like a cancellation, and nobody asked for one.
        var (rig, _) = Rig();
        rig.Clock.Advance(TimeSpan.FromHours(hours));
        rig.Blobs.Broken = _ => throw new TaskCanceledException("injected");
        for (var delivery = 1; delivery <= 4; delivery++)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => rig.DeliverAsync(Request(rig.Kernel, "SI-1")));
        }

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        Assert.Empty(rig.Channel.Calls);
    }

    [Theory]
    [InlineData("our limit of the call")]
    [InlineData("the connector's own limit, said")]
    [InlineData("the connector's own limit, let out")]
    public async Task WL38_an_operator_that_does_not_answer_in_time_ends_a_request_of_a_day_ago(string kind)
    {
        // [SCENARIO] WL38: a time limit is inside the failure, and it is the operator's, not our database's. It is the last try.
        var (rig, _) = Rig();
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        rig.Clock.Advance(TimeSpan.FromHours(25));
        var before = rig.Channel.Calls.Count;
        var client = new TaskCanceledException("injected", new TimeoutException("injected"));
        rig.Channel.SendFault = _ => kind switch
        {
            "our limit of the call" => new EInvoiceChannelUnavailableException("no answer", new TimeoutException()),
            "the connector's own limit, said" => new EInvoiceChannelUnavailableException("no answer", client),
            _ => client,
        };

        Assert.Equal(EInvoiceOutcomeKind.Failed, Assert.Single(await rig.RoundAsync()).Kind);

        Assert.Equal(before + 1, rig.Channel.Calls.Count);
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task WL40_a_request_that_waits_for_our_database_for_more_than_a_day_is_an_error_in_the_log_each_hour()
    {
        // [SCENARIO] WL40, in rounds: nobody is held up, but nobody would know. No call is made meanwhile.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send("SI-1"));
        var state = DispatchProxy.Create<IStateStore, FailingState>();
        ((FailingState)(object)state).Inner = kernel;
        var log = new CapturingLogger();
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), NoPdf with { Logger = log }, state: state);
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(kernel))).Kind);
        rig.Channel.ComeUp();
        var calls = rig.Channel.Calls.Count;
        Fail(((FailingState)(object)state).Failures, "a time limit", 1000);

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(27) + TimeSpan.FromMinutes(30));

        Assert.Equal(calls, rig.Channel.Calls.Count);
        Assert.Single(await rig.RowsAsync());
        Assert.Equal(4, log.Entries.Count(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Error));
    }

    /// <summary>The waiting rows of a database that can be read and not written.</summary>
    public class FailingRows : DispatchProxy
    {
        private readonly InMemoryEInvoiceWaitStore _inner = new();

        /// <summary>Whether it takes no row now.</summary>
        public Func<bool> Refuses { get; set; } = () => false;

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name is nameof(IEInvoiceWaitStore.AddAsync) or nameof(IEInvoiceWaitStore.SaveAsync) && Refuses()
                ? Task.FromException(new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.ReadOnlySqlTransaction))
                : targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
    }

    /// <summary>Committed state whose reads of an outbound e-invoice fail as the queue says, one failure for each.</summary>
    public class FailingState : DispatchProxy
    {
        /// <summary>The state that is read.</summary>
        public IStateStore? Inner { get; set; }

        /// <summary>The failures of the next reads.</summary>
        public Queue<Exception> Failures { get; } = new();

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IStateStore.GetStateAsync) && args![1] is StreamId stream && stream.Category == Outbound("SI-1").Category && Failures.TryDequeue(out var failure)
                ? Task.FromException<StateRow?>(failure)
                : targetMethod.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, args, null);
    }
}
