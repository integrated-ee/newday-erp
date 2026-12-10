using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec "Invariants": random sequences of receives (three contents, every channel, retries reusing command ids) and
/// complete, dismiss and reopen. <see cref="KernelProperties.Check"/> proves simulate equals execute, refusals change
/// nothing, replay rebuilds identical state and one audit record per committed step; the invariants below prove
/// "once per content and company" and "provenance always recorded".
/// </summary>
public sealed class InboxPropertyTests
{
    private static readonly byte[][] Contents = [P1, P2, C1];

    /// <summary>A small pool of command ids, so retries of one command id happen often.</summary>
    private static readonly Guid[] CommandIds = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-7000-8000-{i:D12}"))];

    private static readonly DateTimeOffset[] Times = [At, At.AddMinutes(5), At.AddDays(1)];

    private static readonly MailAuthentication[] Results =
    [
        AllPass,
        new(MailAuthResult.Fail, MailAuthResult.None, MailAuthResult.Fail),
        new(MailAuthResult.SoftFail, MailAuthResult.Pass, MailAuthResult.TempError),
    ];

    private static Gen<Command> Receive() =>
        Gen.Select(Gen.Int[0, Contents.Length - 1], Gen.Int[0, 2], Gen.Int[0, CommandIds.Length - 1], Gen.Int[0, Times.Length - 1], Gen.Int[0, Results.Length - 1])
            .Select((content, channel, id, time, results) => (Command)(channel switch
            {
                0 => Upload(Contents[content], fileName: $"f{content}.pdf", commandId: CommandIds[id], receivedAt: Times[time]),
                1 => FromMail(Contents[content], fileName: $"m{content}.pdf", authentication: Results[results], commandId: CommandIds[id], receivedAt: Times[time]),
                _ => Upload(Contents[content], fileName: $"d{content}.pdf", commandId: CommandIds[id], receivedAt: Times[time]) with { Channel = InboundChannel.FileDrop, MessageId = $"drop-{id}" },
            }));

    private static Gen<Command> Handle() =>
        Gen.Select(Gen.Int[0, Contents.Length - 1], Gen.Int[0, 2])
            .Select((content, what) => (Command)(what switch
            {
                0 => new CompleteInboxItem(Guid.NewGuid(), ItemOf(Contents[content])),
                1 => new DismissInboxItem(Guid.NewGuid(), ItemOf(Contents[content]), "spam"),
                _ => new ReopenInboxItem(Guid.NewGuid(), ItemOf(Contents[content]), "back"),
            }));

    private static Gen<Command> Commands() => Gen.Frequency((3, Receive()), (2, Handle()));

    [Fact]
    public void Duplicates_by_hash_never_create_a_second_item_and_simulate_equals_commit_and_replay_rebuilds_state()
    {
        // [INVARIANT] Once per content and company; simulate equals commit; replay.
        KernelProperties.Check(
            NewKernel,
            Commands(),
            kernel =>
            {
                var received = Logged<InboxItemReceived>(kernel);
                var perStream = received.GroupBy(e => e.Stream).ToArray();
                Assert.All(perStream, g => Assert.Single(g));
                Assert.Equal(
                    received.Select(e => ((InboxItemReceived)e.Event).ContentSha256).Distinct(StringComparer.Ordinal).Count(),
                    received.Length);
                foreach (var e in received)
                {
                    var item = (InboxItemReceived)e.Event;
                    Assert.Equal(InboxStreams.Item(Company, InboxIds.Item(Tenant, Company, item.ContentSha256)), e.Stream);
                    Assert.Equal(item.ItemId, InboxIds.Item(Tenant, Company, item.ContentSha256));
                }

                // Every item state agrees with the last event of its stream.
                foreach (var g in kernel.Log.Where(e => e.Stream.ToString().StartsWith(InboxStreams.ItemCategory + "/", StringComparison.Ordinal)).GroupBy(e => e.Stream))
                {
                    var state = kernel.State<InboxItemState>(g.Key)!;
                    var expected = g.Last().Event switch
                    {
                        InboxItemReceived or InboxItemReopened => InboxItemStatus.New,
                        InboxItemCompleted => InboxItemStatus.Done,
                        InboxItemDismissed => InboxItemStatus.Dismissed,
                        var other => throw new InvalidOperationException(other.GetType().Name),
                    };
                    Assert.Equal(expected, state.Status);
                }
            },
            iterations: 150);
    }

    [Fact]
    public void A_receive_is_refused_as_a_duplicate_exactly_when_its_content_already_has_an_item()
    {
        // [INVARIANT] Refusal iff duplicate: drives plans one by one and predicts each outcome from what came before.
        Gen.Int[0, CommandIds.Length - 1].Array[1, 30].Select(Gen.Int[0, Contents.Length - 1].Array[30])
            .Sample((ids, contents) =>
            {
                var kernel = NewKernel();
                var items = new HashSet<string>(StringComparer.Ordinal);
                var committed = new Dictionary<Guid, string>();
                for (var i = 0; i < ids.Length; i++)
                {
                    var content = Contents[contents[i]];
                    var command = Upload(content, commandId: CommandIds[ids[i]]);
                    var result = kernel.Execute(Person, CommandPlan.Of(command));
                    if (committed.TryGetValue(command.CommandId, out var firstSha) && firstSha == Sha(content))
                    {
                        Assert.True(result.Duplicate, "A retry with the same command id and payload must be the kernel's duplicate.");
                        continue;
                    }

                    if (committed.ContainsKey(command.CommandId))
                    {
                        Assert.False(result.Committed && !result.Duplicate, "A reused command id with another payload never commits a second item.");
                        continue;
                    }

                    if (items.Contains(Sha(content)))
                    {
                        Assert.False(result.Committed);
                        Assert.Contains(result.Errors, e => e.Code == InboxErrors.Duplicate && e.Field == "contentSha256");
                    }
                    else
                    {
                        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
                        items.Add(Sha(content));
                        committed[command.CommandId] = Sha(content);
                    }
                }

                Assert.Equal(items.Count, Logged<InboxItemReceived>(kernel).Length);
            },
            iter: 100);
    }

    [Fact]
    public void Provenance_is_always_recorded_from_the_command_and_its_actor()
    {
        // [INVARIANT] Provenance always recorded: each item's provenance equals its command's channel, time, mail fields
        // and the committing actor (taken from the audit record of the command that emitted it); for an upload or a file
        // drop also the actor's kind, for mail none (spec inbox-hand-on IN107).
        KernelProperties.Check(
            NewKernel,
            Receive(),
            kernel =>
            {
                foreach (var e in Logged<InboxItemReceived>(kernel))
                {
                    var item = (InboxItemReceived)e.Event;
                    var audit = Assert.Single(kernel.Audit, a => a.CommandId == e.CommandId);
                    var command = Assert.IsType<ReceiveInboundFile>(audit.Command);
                    Assert.Equal(
                        new InboundProvenance(
                            command.Channel, command.ReceivedAt, audit.Actor.Id, command.Sender, command.Recipient, command.MessageId, command.MessageSha256, command.Authentication,
                            ReceivedByKind: command.Channel == InboundChannel.Mailbox ? null : audit.Actor.Kind),
                        item.Provenance);
                    Assert.Equal((command.ContentSha256, command.Length, command.FileName, command.MediaType, command.Kind, command.Format), (item.ContentSha256, item.Length, item.FileName, item.MediaType, item.Kind, item.Format));
                    if (command.Channel == InboundChannel.Mailbox)
                    {
                        Assert.NotNull(item.Provenance.Sender);
                        Assert.NotNull(item.Provenance.Authentication);
                        Assert.NotNull(item.Provenance.MessageSha256);
                    }
                }
            },
            iterations: 100);
    }
}
