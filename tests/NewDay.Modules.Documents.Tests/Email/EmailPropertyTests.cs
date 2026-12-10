using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>
/// Spec docs/specs/slice-4/email.md, invariants: simulate equals commit, replay rebuilds identical state, flags follow
/// the events, one outcome per message, no ledger effect; and the worker sends each message exactly once under
/// redelivery.
/// </summary>
public sealed class EmailPropertyTests
{
    private static readonly Guid[] MessageIds = [.. Enumerable.Range(1, 4).Select(i => new Guid($"e2000000-0000-4000-8000-00000000000{i}"))];

    private static readonly string[] Addresses = ["a@acme.ee", "B@acme.ee", "c@bounce.test", "not an address"];

    private static readonly Gen<EmailDeliveryStatus> Statuses = Gen.Enum<EmailDeliveryStatus>();

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (4, Gen.Select(Gen.OneOf(MessageIds), Gen.OneOf(Addresses), Gen.OneOf("SI-1", "SI-2"), (id, to, no) => (Command)new SendDocumentEmail(id, DocumentTypes.SalesInvoice, no, to))),
        (3, Gen.Select(Gen.Guid, Gen.OneOf(MessageIds), (id, m) => (Command)new RecordEmailSent(id, m, "fake", "p-" + m.ToString("N")[..4]))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(MessageIds), Gen.OneOf(EmailErrors.SendFailed, EmailErrors.RejectedByServer), (id, m, code) => (Command)new RecordEmailFailure(id, m, code, "failed"))),
        (4, Gen.Select(Gen.Guid, Gen.OneOf(MessageIds), Statuses, Gen.OneOf("x", "y"), (id, m, s, d) => (Command)new RecordEmailDeliveryStatus(id, m, s, d))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(Addresses), Gen.OneOf("checked", " "), (id, a, r) => (Command)new ClearEmailAddressFlag(id, a, r))));

    private static InMemoryKernel NewEmailKernel()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        DocumentsTestData.Given(kernel, [.. Setup(), V1Invoice(), Rendered("SI-1"), V1Invoice(), Rendered("SI-2")]);
        return kernel;
    }

    private static readonly Lazy<int> SetupEntries = new(() => NewEmailKernel().Journal.Count);

    private static readonly EmailDeliveryStatus[] Flagging = [EmailDeliveryStatus.HardBounce, EmailDeliveryStatus.Complaint, EmailDeliveryStatus.Suppressed];

    /// <summary>The spec's status rules, computed independently from a message's events.</summary>
    private static EmailStatus ExpectedStatus(IEnumerable<Event> events)
    {
        var status = EmailStatus.Requested;
        foreach (var @event in events)
        {
            status = @event switch
            {
                EmailSent => EmailStatus.Sent,
                EmailFailed => EmailStatus.Failed,
                EmailDeliveryStatusRecorded { Status: EmailDeliveryStatus.Delivered or EmailDeliveryStatus.SoftBounce } when status is EmailStatus.HardBounce or EmailStatus.Complaint or EmailStatus.Suppressed => status,
                EmailDeliveryStatusRecorded d => d.Status switch
                {
                    EmailDeliveryStatus.Delivered => EmailStatus.Delivered,
                    EmailDeliveryStatus.SoftBounce => EmailStatus.SoftBounce,
                    EmailDeliveryStatus.HardBounce => EmailStatus.HardBounce,
                    EmailDeliveryStatus.Complaint => EmailStatus.Complaint,
                    _ => EmailStatus.Suppressed,
                },
                _ => status,
            };
        }

        return status;
    }

    [Fact]
    public void Random_email_commands_keep_simulate_equal_to_commit_replay_identical_flags_true_to_events_and_post_nothing() =>
        KernelProperties.Check(
            NewEmailKernel,
            Commands,
            kernel =>
            {
                // No ledger effect.
                Assert.Equal(SetupEntries.Value, kernel.Journal.Count);

                foreach (var id in MessageIds)
                {
                    var events = kernel.Log.Where(e => e.Stream == MessageStream(id)).Select(e => e.Event).ToArray();
                    var state = Message(kernel, id);
                    if (events.Length == 0)
                    {
                        Assert.Null(state);
                        continue;
                    }

                    // The request comes first and once; at most one outcome; the state follows the rules.
                    Assert.IsType<DocumentEmailRequested>(events[0]);
                    Assert.Single(events, e => e is DocumentEmailRequested);
                    Assert.True(events.Count(e => e is EmailSent or EmailFailed) <= 1, Json(events));
                    Assert.False(
                        events.Any(e => e is EmailSent) && events.TakeWhile(e => e is not EmailSent).Any(e => e is EmailDeliveryStatusRecorded { Status: EmailDeliveryStatus.HardBounce }),
                        "A message refused at sending cannot be recorded as sent afterwards: " + Json(events));
                    Assert.Equal(ExpectedStatus(events), state!.Status);
                }

                // Flags: only flagging statuses flag; an address is flagged exactly when its last event is a flag.
                foreach (var flagged in kernel.Log.Select(e => e.Event).OfType<EmailAddressFlagged>())
                {
                    Assert.Contains(flagged.Reason, Flagging);
                }

                foreach (var address in Addresses.Select(EmailAddresses.Normalize).Distinct())
                {
                    var last = kernel.Log.LastOrDefault(e => e.Stream == AddressStream(address))?.Event;
                    Assert.Equal(last is EmailAddressFlagged, Flag(kernel, address)?.Flagged ?? false);
                }

                // Every request names a valid, normalized address.
                foreach (var requested in kernel.Log.Select(e => e.Event).OfType<DocumentEmailRequested>())
                {
                    Assert.True(EmailAddresses.IsValid(requested.To), requested.To);
                }
            },
            iterations: 150,
            maxLength: 20);

    private sealed record Op(int Kind, int Pick);

    [Fact]
    public async Task The_worker_sends_each_message_once_however_often_and_in_whatever_order_events_are_delivered()
    {
        await Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1000], (k, p) => new Op(k, p)).Array[1, 25].SampleAsync(
            async ops =>
            {
                var rig = await RigAsync();
                var requested = new List<Guid>();
                foreach (var op in ops)
                {
                    switch (op.Kind)
                    {
                        case 0:
                            var send = Send(to: $"r{requested.Count}@acme.ee");
                            rig.Request(send);
                            requested.Add(send.CommandId);
                            break;
                        case 1 when rig.Kernel.Log.Count > 0:
                            // Redeliver any event logged so far (as an at-least-once subscriber may after a restart).
                            await rig.Worker.HandleAsync(rig.Kernel.Log[op.Pick % rig.Kernel.Log.Count], Ct);
                            break;
                        default:
                            await rig.DeliverFromAsync(op.Pick % (rig.Kernel.Log.Count + 1));
                            break;
                    }
                }

                await rig.DeliverFromAsync(0);

                Assert.Equal(requested.Count, rig.Transport.Calls.Count);
                Assert.Equal(
                    requested.Select(id => $"{id:D}@newday.test").Order(StringComparer.Ordinal).ToArray(),
                    rig.Transport.Calls.Select(c => c.MessageId).Order(StringComparer.Ordinal).ToArray());
                foreach (var id in requested)
                {
                    Assert.Single(rig.MessageEvents(id), e => e is EmailSent);
                    Assert.Equal(EmailStatus.Sent, Message(rig.Kernel, id)!.Status);
                }

                ReplayAssert.RebuildsIdenticalState(rig.Kernel);
            },
            iter: 40);
    }
}
