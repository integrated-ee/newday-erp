using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, invariants "no automatic send is lost" and "no blocking", for random histories of
/// postings, outages, syncs, hand sends and restarts.
/// </summary>
public sealed class SendWaitPropertyTests
{
    private const string Listed = "10000001";
    private const string NotListed = "10000009";

    /// <summary>24 hours, one pause and the minute to the next round.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(24) + TimeSpan.FromMinutes(16);

    private enum Step
    {
        Post,
        PostAndCrash,
        SendByHand,
        ChannelDown,
        ChannelUp,
        SyncWorks,
        SyncFails,
        Restart,
        Minutes,
        Hours,
    }

    private static readonly Gen<(Step Step, int Pick)> AnyStep = Gen.Select(
        Gen.Frequency(
            (6, Gen.Const(Step.Post)),
            (1, Gen.Const(Step.PostAndCrash)),
            (2, Gen.Const(Step.SendByHand)),
            (3, Gen.Const(Step.ChannelDown)),
            (2, Gen.Const(Step.ChannelUp)),
            (1, Gen.Const(Step.SyncWorks)),
            (1, Gen.Const(Step.SyncFails)),
            (1, Gen.Const(Step.Restart)),
            (4, Gen.Const(Step.Minutes)),
            (2, Gen.Const(Step.Hours))),
        Gen.Int[0, 59]);

    /// <summary>A server: the log's subscriber with its cursor, and a round every minute.</summary>
    private sealed class World
    {
        private readonly Guid[] _buyers = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-4000-8000-000000084d0{i}"))];
        private int _cursor;

        public World(bool register)
        {
            var clock = new TestClock(Start);
            Kernel = NewCompanyKernel(
                clock,
                SetUp(autoSend: true),
                Customer(_buyers[0], "Listed", Listed, country: Home),
                Customer(_buyers[1], "Not listed", NotListed, country: Home),
                Customer(_buyers[2], "Abroad", Listed, country: Abroad),
                Customer(_buyers[3], "Without a country", Listed),
                Customer(_buyers[4], "A private person", null, naturalPerson: true));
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
            switch (step)
            {
                case Step.Post or Step.PostAndCrash:
                    RunOk(Kernel, InvoiceTo(_buyers[pick % _buyers.Length]));
                    Deliver();
                    if (step == Step.PostAndCrash)
                    {
                        // The process died after the last event was handled and before the cursor moved.
                        Restart();
                        _cursor--;
                    }

                    break;
                case Step.SendByHand when Postings.Count > 0:
                    Run(Kernel, Send("SI-" + ((pick % Postings.Count) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case Step.ChannelDown:
                    Channel.GoDown();
                    break;
                case Step.ChannelUp:
                    Channel.ComeUp();
                    break;
                case Step.SyncWorks or Step.SyncFails when Channel is RegisterChannel register:
                    register.ListFault = step == Step.SyncFails ? () => new EInvoiceChannelUnavailableException("down") : null;
                    new EInvoiceRegisterSync(Rig.Receivers, Rig.Clock).RunAsync(register, Ct).GetAwaiter().GetResult();
                    break;
                case Step.Restart:
                    Restart();
                    break;
                case Step.Minutes:
                    Pass(pick + 1);
                    break;
                case Step.Hours:
                    Pass((pick % 20) * 60);
                    break;
                default:
                    break;
            }

            Deliver();
        }

        /// <summary>Minutes go by: a round each, then the subscriber's new events.</summary>
        public void Pass(int minutes)
        {
            for (var i = 0; i < minutes; i++)
            {
                Rig.Clock.Advance(TimeSpan.FromMinutes(1));
                foreach (var outcome in Rig.RoundAsync().GetAwaiter().GetResult())
                {
                    Note(outcome);
                }

                Deliver();
                foreach (var row in Rows())
                {
                    Assert.True(Rig.Clock.Now - row.FirstFailureAt <= LongestWait, $"{row.Stream} has waited since {row.FirstFailureAt}, now {Rig.Clock.Now}.");
                }
            }
        }

        public IReadOnlyList<EInvoiceWaiting> Rows() => Rig.RowsAsync().GetAwaiter().GetResult();

        private void Restart()
        {
            Rig.Restart();
            CallsAtRestarts.Add(Channel.Answers.Count);
        }

        /// <summary>
        /// Hands over every new event once. "No blocking": nothing here is worse than an unreachable channel, so nothing may
        /// throw; what throws would be delivered again and hold up the rest.
        /// </summary>
        private void Deliver()
        {
            while (_cursor < Kernel.Log.Count)
            {
                var recorded = Kernel.Log[_cursor++];
                var outcome = Rig.DeliverAsync(recorded).GetAwaiter().GetResult();
                if (recorded.Event is SalesInvoicePosted)
                {
                    Postings[recorded.Stream] = outcome.Kind;
                }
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
            if (last == EInvoiceOutcomeKind.NotAReceiver && !requested)
            {
                Assert.Null(state);
            }

            Assert.False(waits && last == EInvoiceOutcomeKind.NotAReceiver, $"{number} is no receiver and still waits.");

            // One attempt at most: nothing here is sent again with a reason, by hand or automatically.
            Assert.True(state is null or { Attempts.Count: <= 1 });
            if (state is { Status: OutboundEInvoiceStatus.Requested })
            {
                Assert.Contains(rows, r => r.Stream == Outbound(number));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void No_automatic_send_is_lost_and_nothing_blocks(bool register)
    {
        // [INVARIANT] "For any sequence of failures, syncs and restarts, every marked posting ends as requested, as
        // NotAReceiver or as a refusal on the document, or has a waiting row"; "no event waits longer ..." (checked every
        // minute); "the subscriber delivers an event whose channel is unreachable once".
        AnyStep.Array[3, 14].Sample(
            steps =>
            {
                var world = new World(register);
                foreach (var (step, pick) in steps)
                {
                    world.Do(step, pick);
                    AssertNothingIsLost(world);
                }

                // Whatever the state of the channel, a day later everything has ended.
                var waiting = world.Rows().Select(r => (r.Stream, r.Version)).ToHashSet();
                world.Pass((int)LongestWait.TotalMinutes);
                AssertNothingIsLost(world);
                Assert.DoesNotContain(world.Rows(), r => waiting.Contains((r.Stream, r.Version)));

                // Every document was sent once at most, and an unreachable channel was left alone for a minute (decision 11).
                Assert.Equal(Logged<EInvoiceSent>(world.Kernel).Count, Logged<EInvoiceSent>(world.Kernel).Select(s => s.DocumentNo).Distinct(StringComparer.Ordinal).Count());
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
