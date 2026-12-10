using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec invariants with §11 (#289): exactly once per file and per number when duplicates are recorded, accepted,
/// discarded and reopened; every duplicate points at an inbound e-invoice of the same number; replay and simulate
/// equals commit (<see cref="KernelProperties.CheckSequences"/>); and through the worker, every refused number is visible.
/// </summary>
public sealed class DuplicatePropertyTests
{
    private static readonly string[] Numbers = ["A-1", "A-2", " a-1 "];

    private static readonly Guid[] InboundIds = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000ed2{i:D2}"))];

    private static string MessageOf(int id) => "m-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static RecordDuplicateEInvoice RecordDuplicate(int id, int number)
    {
        var receive = Receive(D1(Numbers[number]), InboundIds[id], VendorV, messageId: MessageOf(id));
        return new RecordDuplicateEInvoice(Id(), receive.InboundId, receive.Channel, receive.MessageId, receive.ContentSha256, receive.Length, receive.Format!, receive.Invoice!, receive.ParseProblems, null, VendorV);
    }

    private static Command ReceiveOf(int id, int number) => Receive(D1(Numbers[number]), InboundIds[id], VendorV, messageId: MessageOf(id));

    private static readonly Gen<int> AnId = Gen.Int[0, 5];

    private static readonly Gen<int> ANumber = Gen.Int[0, 2];

    /// <summary>One random inbound command (the original ranges: six ids, three numbers of which two are A-1).</summary>
    private static readonly Gen<Command> InboundCommand = Gen.OneOf(
        Gen.Select(AnId, ANumber, ReceiveOf),
        Gen.Select(AnId, ANumber, (id, number) => (Command)RecordDuplicate(id, number)),
        Gen.Select(AnId, id => (Command)new AcceptDuplicateEInvoice(Id(), InboundIds[id], "Corrected")),
        Gen.Select(AnId, id => (Command)new DiscardInboundEInvoice(Id(), InboundIds[id], "Not ours")),
        Gen.Select(AnId, id => (Command)new ReopenInboundEInvoice(Id(), InboundIds[id], "Ours after all")),
        Gen.Select(AnId, ANumber, (id, number) => (Command)BookD1(InboundIds[id], number: Numbers[number])));

    /// <summary>
    /// A step is either one plan of one to three random commands, or the accept path (receive X, record Y as its
    /// duplicate, discard X, accept Y) as four plans; random commands reach that path only about once in 80 runs. The
    /// path is interleaved with random plans, so it can be refused part-way.
    /// </summary>
    private static readonly Gen<Command[][]> Step = Gen.Frequency(
        (1, Gen.Select(AnId, AnId, ANumber, (x, y, number) => x == y
            ? new[] { new[] { ReceiveOf(x, number) } }
            : new[]
            {
                new[] { ReceiveOf(x, number) },
                new Command[] { RecordDuplicate(y, number) },
                new Command[] { new DiscardInboundEInvoice(Id(), InboundIds[x], "Replaced") },
                new Command[] { new AcceptDuplicateEInvoice(Id(), InboundIds[y], "Corrected") },
            })),
        (3, InboundCommand.Array[1, 3].Select(plan => new[] { plan })));

    private static readonly Gen<Command[][]> Sequence = Step.Array[1, 14].Select(steps => steps.SelectMany(s => s).ToArray());

    [Fact]
    public void Duplicates_never_hold_a_number_always_point_at_its_holder_and_only_accepted_ones_are_booked()
    {
        // [INVARIANT] Exactly once per file and per number of open inbound e-invoices, with duplicates (spec invariants,
        // N80–N86), with every check of KernelProperties.Check: simulate equals commit, a refused plan changes nothing,
        // one audit record per committed step, every entry audited, the ledger balanced, replay.
        var duplicatesSeen = 0;
        var acceptedSeen = 0;
        KernelProperties.CheckSequences(
            () => NewKernel(null, SetUp()),
            Sequence,
            kernel =>
            {
                var states = InboundIds.Select(id => InboundState(kernel, id)).OfType<InboundEInvoiceState>().ToArray();
                Assert.Equal(states.Length, states.Select(s => s.Received.ContentSha256).Distinct(StringComparer.Ordinal).Count());

                var holders = states.Where(s => s.Status is not (InboundEInvoiceStatus.Discarded or InboundEInvoiceStatus.Duplicate)).ToArray();
                Assert.Equal(holders.Length, holders.Select(s => EInvoicingStreams.NumberKey(s.Received.Invoice!.Number)).Distinct(StringComparer.Ordinal).Count());

                foreach (var duplicate in states.Where(s => s.Status == InboundEInvoiceStatus.Duplicate))
                {
                    duplicatesSeen++;
                    Assert.NotNull(duplicate.DuplicateOf);
                    var holder = Assert.Single(states, s => s.InboundId == duplicate.DuplicateOf);
                    Assert.Equal(EInvoicingStreams.NumberKey(duplicate.Received.Invoice!.Number), EInvoicingStreams.NumberKey(holder.Received.Invoice!.Number));
                    Assert.Null(duplicate.PurchaseInvoiceNo);
                }

                Assert.All(states.Where(s => s.Status != InboundEInvoiceStatus.Duplicate && s.Status != InboundEInvoiceStatus.Discarded), s => Assert.Null(s.DuplicateOf));
                acceptedSeen += Logged<InboundEInvoiceDuplicateAccepted>(kernel).Count;
                foreach (var converted in states.Where(s => s.Status == InboundEInvoiceStatus.Converted))
                {
                    Assert.Single(Logged<PurchaseInvoicePosted>(kernel), p => p.InboundEInvoiceId == converted.InboundId);
                }

                Assert.Equal(states.Count(s => s.Status == InboundEInvoiceStatus.Converted), Logged<PurchaseInvoicePosted>(kernel).Count);
            },
            iterations: 60);

        Assert.True(duplicatesSeen > 0, "The generator must produce recorded duplicates; none were recorded.");
        Assert.True(acceptedSeen >= 10, $"The generator must reach the accept path in many runs (about 45 accepts in 60 runs); accepted {acceptedSeen}.");
    }

    [Fact]
    public void Polling_any_listing_makes_every_refused_number_visible_once()
    {
        // [INVARIANT] Through the worker: each file listed is either the received holder of its number, or a recorded
        // duplicate pointing at it, or a refused copy of a file already recorded; never only a log line. Replay rebuilds it.
        var messages = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1], Gen.Int[0, 1], (number, variant, copy) => (Number: number, Variant: variant, Copy: copy)).Array[1, 12];
        var batches = Gen.Select(messages, Gen.Int[1, 4], (m, b) => (Messages: m, Batches: b));

        batches.Sample(
            sample =>
            {
                var rig = EInvoicingRig.Create(SetUp());
                var outcomes = new List<EInvoiceOutcome>();
                var perBatch = (sample.Messages.Length + sample.Batches - 1) / sample.Batches;
                foreach (var batch in sample.Messages.Chunk(perBatch))
                {
                    foreach (var (number, variant, copy) in batch)
                    {
                        var id = $"n{number}-v{variant}-c{copy}";
                        if (rig.Channel.Inbox.All(m => m.MessageId != id))
                        {
                            rig.Channel.Inbox.Add(new EInvoiceInboundMessage(id, Bytes(D1("B-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture)), $"v{variant}"), null));
                        }
                    }

                    outcomes.AddRange(rig.Inbound.PollAsync(Company, Ct).GetAwaiter().GetResult());
                    rig.Clock.Advance(TimeSpan.FromMinutes(3));
                }

                var received = Logged<EInvoiceReceived>(rig.Kernel);
                var duplicates = Logged<EInvoiceDuplicateReceived>(rig.Kernel);
                var files = sample.Messages.Select(m => (m.Number, m.Variant)).Distinct().ToArray();
                Assert.Equal(files.Select(f => f.Number).Distinct().Count(), received.Count);
                Assert.Equal(files.Length - received.Count, duplicates.Count);
                Assert.All(duplicates, d => Assert.Equal(d.Invoice.Number, Assert.Single(received, r => r.InboundId == d.DuplicateOf).Invoice!.Number));
                Assert.Equal(duplicates.Count, outcomes.Count(o => o.Kind == EInvoiceOutcomeKind.DuplicateNumber));
                Assert.All(outcomes.Where(o => o.Kind == EInvoiceOutcomeKind.DuplicateNumber), o => Assert.NotNull(InboundState(rig.Kernel, o.InboundId!.Value)));
                ReplayAssert.RebuildsIdenticalState(rig.Kernel);
            },
            iter: 25,
            threads: 1);
    }
}
