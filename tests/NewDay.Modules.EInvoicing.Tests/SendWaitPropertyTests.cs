using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, invariants "no automatic send is lost" and "no blocking", for random histories of
/// postings, outages, syncs, hand sends, crashes and restarts, on a channel with a register and on one without.
/// </summary>
public sealed class SendWaitPropertyTests
{
    private const string Listed = "10000001";
    private const string NotListed = "10000009";

    // The customers of a world, by what an automatic send may answer about them.
    private const int ListedAtHome = 0;
    private const int NotListedAtHome = 1;
    private const int ListedNumberAbroad = 2;
    private const int ListedWithoutCountry = 3;
    private const int PrivatePerson = 4;

    /// <summary>The minutes at the end of a history in which a new event comes just before every round.</summary>
    private const int BusyMinutes = 26;

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>24 hours, one pause and the minute to the next round.</summary>
    private static readonly TimeSpan LongestWait = Day + TimeSpan.FromMinutes(16);

    private enum Step
    {
        Post,
        PostAndCrash,
        SendByHand,
        ChannelDown,
        ChannelUp,
        AnswersLost,
        SyncWorks,
        SyncFails,
        Restart,
        Minutes,
        Hours,
        Busy,
    }

    private static readonly Gen<(Step Step, int Pick)> AnyStep = Gen.Select(
        Gen.Frequency(
            (6, Gen.Const(Step.Post)),
            (2, Gen.Const(Step.PostAndCrash)),
            (2, Gen.Const(Step.SendByHand)),
            (3, Gen.Const(Step.ChannelDown)),
            (2, Gen.Const(Step.ChannelUp)),
            (2, Gen.Const(Step.AnswersLost)),
            (1, Gen.Const(Step.SyncWorks)),
            (1, Gen.Const(Step.SyncFails)),
            (1, Gen.Const(Step.Restart)),
            (4, Gen.Const(Step.Minutes)),
            (2, Gen.Const(Step.Hours)),
            (1, Gen.Const(Step.Busy))),
        Gen.Int[0, 59]);

    /// <summary>A server: the log's subscriber with its cursor, and a round every minute while it runs.</summary>
    private sealed class World
    {
        private readonly Guid[] _buyers = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-000000084d0{i}"))];
        private readonly Dictionary<StreamId, int> _buyerOf = [];
        private readonly Dictionary<(StreamId Stream, long Version), (DateTimeOffset FirstFailureAt, TimeSpan Ran)> _waiting = [];
        private readonly bool _register;
        private DateTimeOffset _nextRound = Start + Minute;
        private TimeSpan _ran;
        private int _cursor;

        public World(bool register)
        {
            var clock = new TestClock(Start);
            _register = register;
            Kernel = NewCompanyKernel(
                clock,
                SetUp(autoSend: true),
                Customer(_buyers[ListedAtHome], "Listed", Listed, country: Home),
                Customer(_buyers[NotListedAtHome], "Not listed", NotListed, country: Home),
                Customer(_buyers[ListedNumberAbroad], "Abroad", Listed, country: Abroad),
                Customer(_buyers[ListedWithoutCountry], "Without a country", Listed),
                Customer(_buyers[PrivatePerson], "A private person", null, naturalPerson: true));
            Channel = register
                ? new RegisterChannel(clock) { Listed = [Listed] }
                : new SeamChannel(clock) { Receives = buyer => buyer.RegistrationNumber == Listed };
            Rig = new SendRig(Kernel, clock, Channel);
            _cursor = Kernel.Log.Count;
        }

        public InMemoryKernel Kernel { get; }

        public SeamChannel Channel { get; }

        public SendRig Rig { get; }

        /// <summary>How many calls the channel had got at each restart; a new process knows of no pause.</summary>
        public HashSet<int> CallsAtRestarts { get; } = [];

        /// <summary>The postings by their stream, with the outcome of the last try.</summary>
        public Dictionary<StreamId, EInvoiceOutcomeKind> Postings { get; } = [];

        public void Do(Step step, int pick)
        {
            // Events come between the rounds, so the pause that one of them starts can cover the next round.
            Pass(TimeSpan.FromSeconds(pick));
            switch (step)
            {
                case Step.Post:
                    Post(pick % _buyers.Length);
                    break;
                case Step.PostAndCrash:
                    // The process dies after it handled the posting or what followed from it and before the cursor moved,
                    // and is off for up to five hours. The event is handed over again.
                    Post(pick % _buyers.Length);
                    Deliver(handled: 1 + (pick % 2));
                    _cursor--;
                    StartAgain(TimeSpan.FromMinutes(5 * pick));
                    break;
                case Step.SendByHand when Postings.Count > 0:
                    Run(Kernel, Send("SI-" + ((pick % Postings.Count) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case Step.ChannelDown:
                    Channel.GoDown();
                    break;
                case Step.ChannelUp:
                    Channel.ComeUp();
                    Channel.LoseAnswer = null;
                    break;
                case Step.AnswersLost:
                    // The operator takes what it is sent and the answer does not arrive, until the channel is up again.
                    Channel.ComeUp();
                    Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout after 120 s");
                    break;
                case Step.SyncWorks or Step.SyncFails when Channel is RegisterChannel register:
                    register.ListFault = step == Step.SyncFails ? () => new EInvoiceChannelUnavailableException("down") : null;
                    new EInvoiceRegisterSync(Rig.Receivers, Rig.Clock).RunAsync(register, Ct).GetAwaiter().GetResult();
                    break;
                case Step.Restart:
                    StartAgain(TimeSpan.FromMinutes(pick));
                    break;
                case Step.Minutes:
                    Pass(TimeSpan.FromMinutes(pick));
                    break;
                case Step.Hours:
                    Pass(TimeSpan.FromHours(pick % 20));
                    break;
                case Step.Busy:
                    PassBusy(1 + (pick % 10));
                    break;
                default:
                    break;
            }

            Deliver();
        }

        /// <summary>Time goes by: every minute a round, then the subscriber's new events.</summary>
        public void Pass(TimeSpan time)
        {
            var until = Rig.Clock.Now + time;
            while (_nextRound <= until)
            {
                MoveTo(_nextRound);
                Round();
            }

            MoveTo(until);
        }

        /// <summary>Minutes in which a new document finds the channel just before the round does: "new events keep starting the pause".</summary>
        public void PassBusy(int minutes)
        {
            for (var i = 0; i < minutes; i++)
            {
                MoveTo(_nextRound);
                Post(ListedAtHome);
                Deliver();
                Round();
            }
        }

        public IReadOnlyList<EInvoiceWaiting> Rows() => Rig.RowsAsync().GetAwaiter().GetResult();

        /// <summary>
        /// Who may be answered with "not a receiver": on a channel with a register also the buyer it cannot reach. Never one
        /// it lists, whatever is missing: the copy, the operator or the customer's country (decision 9).
        /// </summary>
        public bool IsNoReceiver(StreamId posting) => _buyerOf[posting] is NotListedAtHome or PrivatePerson || (_register && _buyerOf[posting] == ListedNumberAbroad);

        /// <summary>Whom the register cannot reach is no receiver at once, so such a posting never waits (ES20a).</summary>
        public bool NeverWaits(StreamId posting) => _register && _buyerOf[posting] is ListedNumberAbroad or PrivatePerson;

        private void Post(int buyer)
        {
            RunOk(Kernel, InvoiceTo(_buyers[buyer]));
            _buyerOf[Kernel.Log.Last(e => e.Event is SalesInvoicePosted).Stream] = buyer;
        }

        private void MoveTo(DateTimeOffset at)
        {
            _ran += at - Rig.Clock.Now;
            Rig.Clock.Now = at;
        }

        private void Round()
        {
            _nextRound = Rig.Clock.Now + Minute;
            foreach (var outcome in Rig.RoundAsync().GetAwaiter().GetResult())
            {
                Note(outcome);
            }

            // Decision 12: a round tries what is due or, when it ends early, gives up what is due and has waited 24 hours.
            Assert.DoesNotContain(Rows(), r => r.NextAt <= Rig.Clock.Now && Rig.Clock.Now - r.FirstFailureAt >= Day);
            Deliver();
        }

        /// <summary>The process ends and starts again after a while; nothing runs in between.</summary>
        private void StartAgain(TimeSpan off)
        {
            Rig.Clock.Now += off;
            Rig.Restart();
            CallsAtRestarts.Add(Channel.Answers.Count);
            _nextRound = Rig.Clock.Now + Minute;
        }

        /// <summary>
        /// Hands over every new event once, or as many as <paramref name="handled"/> that are not ignored. "No blocking":
        /// nothing here is worse than an unreachable channel, so nothing may throw; what throws would be delivered again and
        /// hold up the rest.
        /// </summary>
        private void Deliver(int handled = int.MaxValue)
        {
            while (_cursor < Kernel.Log.Count && handled > 0)
            {
                var recorded = Kernel.Log[_cursor++];
                var outcome = Rig.DeliverAsync(recorded).GetAwaiter().GetResult();
                if (recorded.Event is SalesInvoicePosted)
                {
                    Postings[recorded.Stream] = outcome.Kind;
                }

                handled -= outcome.Kind == EInvoiceOutcomeKind.Ignored ? 0 : 1;
                CheckRows();
            }

            CheckRows();
        }

        /// <summary>"While the server runs, no event waits longer after its first failure than ...", which never moves.</summary>
        private void CheckRows()
        {
            var rows = Rows();
            foreach (var row in rows)
            {
                if (_waiting.TryAdd((row.Stream, row.Version), (Rig.Clock.Now, _ran)))
                {
                    Assert.Equal(Rig.Clock.Now, row.FirstFailureAt);
                    continue;
                }

                var (firstFailureAt, ran) = _waiting[(row.Stream, row.Version)];
                Assert.Equal(firstFailureAt, row.FirstFailureAt);
                Assert.True(_ran - ran <= LongestWait, $"{row.Stream} has waited since {firstFailureAt}, now {Rig.Clock.Now}.");
            }

            foreach (var gone in _waiting.Keys.Except(rows.Select(r => (r.Stream, r.Version))).ToList())
            {
                _waiting.Remove(gone);
            }
        }

        private void Note(EInvoiceOutcome outcome)
        {
            var stream = outcome.DocumentNo is { } number ? Posting(Kernel, number).Stream : throw new InvalidOperationException("An outcome of a round names its document.");
            if (outcome.Kind is EInvoiceOutcomeKind.Requested or EInvoiceOutcomeKind.NotAReceiver or EInvoiceOutcomeKind.AutoSendRefused)
            {
                Postings[stream] = outcome.Kind;
            }
        }
    }

    /// <summary>Every posting has ended or waits, and every attempt that is pending waits.</summary>
    private static void AssertNothingIsLost(World world)
    {
        var rows = world.Rows();
        Assert.Equal(rows.Count, rows.Select(r => (r.Stream, r.Version)).Distinct().Count());
        foreach (var (stream, last) in world.Postings)
        {
            var number = ((SalesInvoicePosted)world.Kernel.Log.Single(e => e.Stream == stream && e.Event is SalesInvoicePosted).Event).No;
            var state = OutboundState(world.Kernel, number);
            var waits = rows.Any(r => r.Stream == stream);
            var requested = state is { Attempts.Count: > 0 };
            var refused = state is { Status: OutboundEInvoiceStatus.Refused };
            Assert.True(waits || requested || refused || last == EInvoiceOutcomeKind.NotAReceiver, $"{number} is lost: its last outcome was {last}.");
            if (last == EInvoiceOutcomeKind.NotAReceiver)
            {
                Assert.True(world.IsNoReceiver(stream), $"{number} was not sent, as if its buyer were no receiver.");
                Assert.False(waits, $"{number} is no receiver and still waits.");
                Assert.True(requested || state is null, $"{number} is no receiver and shows an error.");
            }

            Assert.False(waits && world.NeverWaits(stream), $"{number} waits for a buyer the register cannot reach.");

            // One attempt at most: nothing here is sent again with a reason, by hand or automatically.
            Assert.True(state is null or { Attempts.Count: <= 1 });
            if (state is { Status: OutboundEInvoiceStatus.Requested })
            {
                Assert.Contains(rows, r => r.Stream == Outbound(number));
            }
        }
    }

    /// <summary>
    /// What was given up had its 24 hours, and no automatic send is refused twice or after somebody requested it. The channel
    /// here refuses nothing, so an attempt fails only because the channel could not be reached.
    /// </summary>
    private static void AssertGivenUpInTime(World world)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var recorded in world.Kernel.Log)
        {
            switch (recorded.Event)
            {
                case EInvoiceSendRequested request:
                    asked.Add(request.DocumentNo);
                    break;
                case EInvoiceSendFailed failed:
                    Assert.Equal(EInvoiceErrors.ChannelUnavailable, failed.Code);
                    Assert.True(recorded.CommittedAt - Request(world.Kernel, failed.DocumentNo).CommittedAt >= Day, $"The attempt of {failed.DocumentNo} was given up at {recorded.CommittedAt}.");
                    break;
                case EInvoiceAutoSendRefused refused:
                    Assert.True(asked.Add(refused.DocumentNo), $"{refused.DocumentNo} was refused after it had been requested or refused.");
                    if (Assert.Single(refused.Problems).Code == ReceiverCheckUnavailable)
                    {
                        Assert.True(recorded.CommittedAt - Posting(world.Kernel, refused.DocumentNo).CommittedAt >= Day, $"The automatic send of {refused.DocumentNo} was given up at {recorded.CommittedAt}.");
                    }

                    break;
                default:
                    break;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_automatic_send_is_lost_and_nothing_blocks(bool register)
    {
        // [INVARIANT] "For any sequence of failures, syncs and restarts, every marked posting ends as requested, as
        // NotAReceiver or as a refusal on the document, or has a waiting row"; "no event waits longer ..., also when new
        // events keep starting the pause" (checked every minute); "the subscriber delivers an event whose channel is
        // unreachable once".
        AnyStep.Array[3, 14].Sample(
            steps =>
            {
                var world = new World(register);
                foreach (var (step, pick) in steps)
                {
                    world.Do(step, pick);
                    AssertNothingIsLost(world);
                }

                // Whatever the state of the channel, a day later everything has ended, also with a busy end of the day.
                var waiting = world.Rows().Select(r => (r.Stream, r.Version)).ToHashSet();
                world.Pass(LongestWait - (BusyMinutes * Minute));
                world.PassBusy(BusyMinutes);
                AssertNothingIsLost(world);
                AssertGivenUpInTime(world);
                Assert.DoesNotContain(world.Rows(), r => waiting.Contains((r.Stream, r.Version)));

                // Every document was sent and delivered once at most, also when answers were lost (ES29m), and an unreachable channel was left alone for a minute (decision 11).
                Assert.Equal(Logged<EInvoiceSent>(world.Kernel).Count, Logged<EInvoiceSent>(world.Kernel).Select(s => s.DocumentNo).Distinct(StringComparer.Ordinal).Count());
                Assert.Equal(world.Channel.Delivered.Count, world.Channel.Delivered.Select(d => d.DocumentNo).Distinct(StringComparer.Ordinal).Count());
                var calls = world.Channel.Answers;
                for (var i = 1; i < calls.Count; i++)
                {
                    Assert.True(
                        !calls[i - 1].Unreachable || world.CallsAtRestarts.Contains(i) || calls[i].At - calls[i - 1].At >= EInvoiceDeliveries.CallPause,
                        $"The channel was unreachable at {calls[i - 1].At} and called again at {calls[i].At}.");
                }

                ReplayAssert.RebuildsIdenticalState(world.Kernel);
            },
            iter: 25,
            threads: 1);
    }
}
