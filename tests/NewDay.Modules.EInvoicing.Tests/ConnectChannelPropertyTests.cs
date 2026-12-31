using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// The invariants of docs/specs/e-invoice-channel-seams.md, decision 24: at most one connection request is pending per company
/// and channel, a request holds for one registration number (24i), a failure keeps the state as it was, the operator is called by the worker only, every request ends, and a
/// replay rebuilds the same state.
/// </summary>
public sealed class ConnectChannelPropertyTests
{
    private enum Step
    {
        Connect,
        ConnectSendOnly,
        Disconnect,
        DisconnectCard,
        CardOld,
        CardNew,
        CardNone,
        Deliver,
        DeliverOld,
        Pass,
        Accept,
        Refuse,
        Down,
        Die,
        Restart,
    }

    /// <summary>What the events mean, written down a second time from the spec.</summary>
    private static (bool Connected, bool SendOnly, EInvoiceConnectionOperation? Pending, string? Number, string? PendingNumber) Model(IEnumerable<Event> events)
    {
        (bool Connected, bool SendOnly, EInvoiceConnectionOperation? Pending, string? Number, string? PendingNumber) state = default;
        foreach (var e in events)
        {
            switch (e)
            {
                case EInvoiceChannelConnectRequested or EInvoiceChannelDisconnectRequested:
                    Assert.Null(state.Pending);
                    state.Pending = e is EInvoiceChannelConnectRequested ? EInvoiceConnectionOperation.Connect : EInvoiceConnectionOperation.Disconnect;
                    state.PendingNumber = e is EInvoiceChannelConnectRequested connect ? connect.RegistrationNumber : ((EInvoiceChannelDisconnectRequested)e).RegistrationNumber;
                    Assert.NotNull(state.PendingNumber);
                    break;
                case EInvoiceChannelConnected connected:
                    Assert.Equal(EInvoiceConnectionOperation.Connect, state.Pending);
                    state = (true, connected.SendOnly, null, state.PendingNumber, null);
                    break;
                case EInvoiceChannelDisconnected:
                    Assert.Equal(EInvoiceConnectionOperation.Disconnect, state.Pending);

                    // Another number's agreement was ended: the connected one still runs (24i, ES58e).
                    state = state.Connected && state.Number != state.PendingNumber
                        ? (true, state.SendOnly, null, state.Number, null)
                        : (false, false, null, state.PendingNumber, null);
                    break;
                case EInvoiceChannelConnectionFailed failed:
                    Assert.Equal(failed.Operation, state.Pending);
                    (state.Pending, state.PendingNumber) = (null, null);
                    break;
                default:
                    Assert.Fail("Unknown event " + Json(e));
                    break;
            }
        }

        return state;
    }

    private static void AssertModel(ConnectRig rig)
    {
        var expected = Model(rig.Events());
        var actual = rig.State();
        Assert.Equal((expected.Connected, expected.Pending, expected.Number, expected.PendingNumber), (actual?.Connected ?? false, actual?.Pending, actual?.RegistrationNumber, actual?.PendingRegistrationNumber));
        if (expected.Connected)
        {
            Assert.Equal(expected.SendOnly, actual!.SendOnly);
        }
    }

    /// <summary>The operator was asked with the number of the pending request, and to connect only while the card has it too.</summary>
    private static void AssertCalls(ConnectRig rig, int from, (bool Connected, bool SendOnly, EInvoiceConnectionOperation? Pending, string? Number, string? PendingNumber) before, string? card) =>
        Assert.All(rig.Channel.Asked.Skip(from), call =>
        {
            Assert.Equal((before.Pending, before.PendingNumber), (call.Operation, call.Account.RegistrationNumber));
            if (call.Operation == EInvoiceConnectionOperation.Connect)
            {
                Assert.Equal(card, call.Account.RegistrationNumber);
            }
        });

    [Fact]
    public void For_any_order_of_requests_answers_and_failures_the_connection_follows_the_operator()
    {
        // [INVARIANT] See the class.
        Gen.Enum<Step>().Array[3, 16].Sample(
            steps =>
            {
                var rig = ConnectRig.Create();
                var next = rig.Kernel.Log.Count; // what the subscriber has not had yet
                var card = (string?)CompanyRegNo;
                foreach (var step in steps)
                {
                    var asked = rig.Channel.Asked.Count;
                    var before = Model(rig.Events());
                    switch (step)
                    {
                        case Step.Connect or Step.ConnectSendOnly or Step.Disconnect or Step.DisconnectCard:
                            Command command = step == Step.Disconnect ? new DisconnectEInvoiceChannel(Id(), RegistrationNumber: before.Connected ? before.Number : null)
                                : step == Step.DisconnectCard ? new DisconnectEInvoiceChannel(Id(), RegistrationNumber: card)
                                : new ConnectEInvoiceChannel(Id(), step == Step.ConnectSendOnly);
                            string[] refusal = card is null && !(step == Step.Disconnect && before.Connected) ? ["e-invoice.registration-number-missing"] : before.Pending is not null ? ["e-invoice.connection-pending"] : [];
                            var simulated = rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(command));
                            var executed = Run(rig.Kernel, command);
                            Assert.Equal(refusal.Length == 0, executed.Committed);
                            Assert.Equal(refusal, executed.Errors.Select(e => e.Code));
                            Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
                            Assert.Equal(Json(executed.Events.Select(e => e.Event)), Json(simulated.Events.Select(e => e.Event)));
                            Assert.Equal(asked, rig.Channel.Asked.Count);
                            break;
                        case Step.CardOld or Step.CardNew or Step.CardNone:
                            card = step == Step.CardOld ? CompanyRegNo : step == Step.CardNew ? "87654321" : null;
                            rig.Card(card);
                            break;
                        case Step.Deliver:
                            Deliver(rig, ref next);
                            break;
                        case Step.DeliverOld:
                            foreach (var old in rig.Recorded().Where(r => rig.Kernel.Log.ToList().IndexOf(r) < next).ToArray())
                            {
                                Record.Exception(() => Wait(rig.Send.DeliverAsync(old)));
                            }

                            break;
                        case Step.Pass:
                            Wait(rig.Send.RoundsUntilAsync(rig.Clock.Now.AddMinutes(20)));
                            break;
                        case Step.Accept:
                            (rig.Dead, rig.Channel.Fault) = (false, null);
                            rig.Channel.Accept("Yes");
                            break;
                        case Step.Refuse:
                            (rig.Dead, rig.Channel.Fault) = (false, null);
                            rig.Channel.Refuse("fake.no", "No");
                            break;
                        case Step.Down:
                            rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("down");
                            break;
                        case Step.Die:
                            rig.Dead = true;
                            break;
                        default:
                            rig.Send.Restart();
                            break;
                    }

                    AssertModel(rig);
                    AssertCalls(rig, asked, before, card);
                }

                var (last, end) = (rig.Channel.Asked.Count, Model(rig.Events()));

                // The database is back; the operator is as it is. Within a day and an hour every request has ended.
                rig.Dead = false;
                rig.Send.Restart();
                for (var tries = 0; next < rig.Kernel.Log.Count && tries < 200; tries++)
                {
                    Deliver(rig, ref next);
                }

                Assert.True(next == rig.Kernel.Log.Count, "An event blocks the log.");

                Wait(rig.Send.RoundsUntilAsync(rig.Clock.Now.AddHours(25)));
                AssertModel(rig);
                AssertCalls(rig, last, end, card);
                Assert.Null(rig.State()?.Pending);
                Assert.Empty(Wait(rig.Send.RowsAsync()));
                ReplayAssert.RebuildsIdenticalState(rig.Kernel);
            },
            iter: 25,
            threads: 1);
    }

    /// <summary>The subscriber takes the next event; one that throws is handed over again next time.</summary>
    private static void Deliver(ConnectRig rig, ref int next)
    {
        if (next < rig.Kernel.Log.Count)
        {
            var recorded = rig.Kernel.Log[next];
            if (Record.Exception(() => Wait(rig.Send.DeliverAsync(recorded))) is null)
            {
                next++;
            }
        }
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
}

/// <summary>Decision 24 on PostgreSQL: the race of two requests, and the state that is stored. Needs Docker.</summary>
public sealed class ConnectChannelPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    [Fact]
    public async Task Of_requests_at_the_same_time_one_is_made()
    {
        // [INVARIANT] At most one request is pending per company and channel, under concurrency.
        var clock = new TestClock(Start);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), [.. AllModules(), new OnboardingDescriptions()], new PostgresKernelOptions { Time = clock }, Ct);
        var person = Person with { SignedInAt = Start };
        foreach (var command in Basics(SetUp()))
        {
            var given = await pg.ExecuteAsync(person, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, Json(given.Errors));
        }

        var commands = Enumerable.Range(0, 6).Select(i => i % 2 == 0 ? (Command)new ConnectEInvoiceChannel(Id()) : new DisconnectEInvoiceChannel(Id())).ToArray();
        var results = await Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(person, CommandPlan.Of(c), Ct), Ct)));

        var won = Assert.Single(results, r => r.Committed);
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == "e-invoice.connection-pending"));
        var stored = Assert.Single(await pg.ReadStreamAsync(Tenant, ConnectRig.Stream(), Ct));
        Assert.Equal(Json(Assert.Single(won.Events).Event), Json(stored.Event));

        var channel = new OnboardingChannel(clock);
        channel.Accept("Confirm it at the register", Start.AddDays(7));
        var worker = new EInvoiceOutboundWorker(pg, pg, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of([.. AllModules(), new OnboardingDescriptions()]), [channel], Tenant, SeamKit.NoPdf with { Time = clock });
        await worker.HandleAsync(stored, Ct);

        var state = Assert.IsType<EInvoiceConnectionState>((await pg.GetStateAsync(Tenant, ConnectRig.Stream(), Ct))?.State);
        Assert.Equal((stored.Event is EInvoiceChannelConnectRequested, null, "Confirm it at the register"), (state.Connected, state.Pending, state.Detail));
        Assert.Single(channel.Asked);
    }
}
