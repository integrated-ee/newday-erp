using System.Globalization;

namespace NewDay.Kernel.Postgres.Tests;

// G-PAY of spec docs/specs/reactor-follow-up-policy.md (#562): the pay-test module extended with commands whose sync
// reactors add follow-ups. Registered only when PayTestModule is built with followUps: true, so the policy-engine
// tests keep exactly their module.
//
// Beyond the spec's G-PAY, for the property tests and FP39c only:
// - pay-test.relay has optional Hops (a relay of a relay, for reactor trees deeper than 2) and BatchKey (the batch id
//   derives from the key instead of the relay's id, so two plans can share one derived follow-up id);
// - pay-test.escalate has an optional Kind naming which governance command its reactor returns (FP-P7).

/// <summary>One entry of a <see cref="PayBatch"/>.</summary>
public sealed record BatchEntry(string Account, decimal Amount, string? Reference = null);

/// <summary>A batch of payments: its sync reactor adds one <see cref="Pay"/> per entry whose account is not held.</summary>
[ContractName("pay-test.batch")]
public sealed record PayBatch(Guid CommandId, IReadOnlyList<BatchEntry> Entries, bool Correct = false, string? ChangeBankIban = null) : Command(CommandId);

/// <summary>A correction the batch reactor adds when asked: marked <see cref="RequiresReasonAttribute"/>, no reason member.</summary>
[ContractName("pay-test.correct")]
[RequiresReason]
public sealed record CorrectBatch(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Relays one payment through a batch (relay → batch → pay); its own reason member is its reason.</summary>
[ContractName("pay-test.relay")]
[RequiresReason(Member = nameof(Reason))]
public sealed record Relay(Guid CommandId, string Account, decimal Amount, bool Correct = false, string? Reason = null, int Hops = 0, string? BatchKey = null) : Command(CommandId);

/// <summary>Sets (or, with <c>To</c> null, clears) where payments from an account go.</summary>
[ContractName("pay-test.set-forward")]
public sealed record SetForward(Guid CommandId, string Account, string? To) : Command(CommandId);

/// <summary>Holds an account: the batch reactor adds no payment for it.</summary>
[ContractName("pay-test.set-hold")]
public sealed record SetHold(Guid CommandId, string Account, bool Held) : Command(CommandId);

/// <summary>Sets an account's default payment reference, which a defaulter fills on <see cref="Pay"/>.</summary>
[ContractName("pay-test.set-default-reference")]
public sealed record SetDefaultReference(Guid CommandId, string Account, string? Reference) : Command(CommandId);

/// <summary>Its reactor returns a governance command (by default <c>approval.approve</c> of the approval).</summary>
[ContractName("pay-test.escalate")]
public sealed record Escalate(Guid CommandId, Guid ApprovalId, string Kind = "approve") : Command(CommandId);

[ContractName("pay-test.batch-requested")]
public sealed record BatchRequested(Guid BatchId, IReadOnlyList<BatchEntry> Entries, bool Correct, string? ChangeBankIban) : Event;

[ContractName("pay-test.relayed")]
public sealed record Relayed(Guid RelayId, string Account, decimal Amount, bool Correct, string? Reason, int Hops, string? BatchKey) : Event;

[ContractName("pay-test.escalated")]
public sealed record Escalated(Guid EscalationId, Guid ApprovalId, string Kind) : Event;

public sealed record ForwardState(string? To);

public sealed record HoldState(bool Held);

public sealed record DefaultReferenceState(string? Reference);

/// <summary>The follow-up parts of the pay-test module (G-PAY).</summary>
public static class PayFollowUps
{
    public const string BatchCategory = "pay-test.batch";
    public const string RelayCategory = "pay-test.relay";
    public const string EscalationCategory = "pay-test.escalation";
    public const string ForwardCategory = "pay-test.forward";
    public const string HoldCategory = "pay-test.hold";
    public const string DefaultReferenceCategory = "pay-test.default-reference";

    public static StreamId Batch(Guid batchId) => StreamId.For(BatchCategory, batchId);

    public static StreamId Forward(string account) => StreamId.For(ForwardCategory, account);

    public static StreamId Hold(string account) => StreamId.For(HoldCategory, account);

    public static StreamId DefaultReference(string account) => StreamId.For(DefaultReferenceCategory, account);

    /// <summary>The derived id of the batch's payment for entry <paramref name="index"/> (G-PAY).</summary>
    public static Guid PaymentId(TenantId tenant, Guid batchId, int index) =>
        DerivedIds.For(tenant, "pay-test-batch", batchId.ToString("D"), index.ToString(CultureInfo.InvariantCulture));

    /// <summary>The derived id of the batch's correction.</summary>
    public static Guid CorrectionId(TenantId tenant, Guid batchId) => DerivedIds.For(tenant, "pay-test-batch-correct", batchId.ToString("D"));

    /// <summary>The derived id of the batch's bank change.</summary>
    public static Guid BankChangeId(TenantId tenant, Guid batchId) => DerivedIds.For(tenant, "pay-test-batch-bank", batchId.ToString("D"));

    /// <summary>The derived id of the batch a relay adds.</summary>
    public static Guid RelayBatchId(TenantId tenant, Guid relayId, string? batchKey = null) => batchKey is null
        ? DerivedIds.For(tenant, "pay-test-relay", relayId.ToString("D"))
        : DerivedIds.For(tenant, "pay-test-relay-key", batchKey);

    /// <summary>The derived id of the relay a relay with hops adds.</summary>
    public static Guid RelayHopId(TenantId tenant, Guid relayId) => DerivedIds.For(tenant, "pay-test-relay-hop", relayId.ToString("D"));

    /// <summary>The derived id of the governance command an escalation returns.</summary>
    public static Guid EscalationFollowUpId(TenantId tenant, Guid escalationId) => DerivedIds.For(tenant, "pay-test-escalate", escalationId.ToString("D"));

    public static void Register(IModuleBuilder builder)
    {
        var reactors = new Reactors();
        builder
            .Event<BatchRequested>()
            .Event<Relayed>()
            .Event<Escalated>()
            .Projection<BatchRequested>(BatchCategory, (_, e) => e as BatchRequested)
            .Projection<Relayed>(RelayCategory, (_, e) => e as Relayed)
            .Projection<Escalated>(EscalationCategory, (_, e) => e as Escalated)
            .Record<ForwardState>(ForwardCategory)
            .Record<HoldState>(HoldCategory)
            .Record<DefaultReferenceState>(DefaultReferenceCategory)
            .Handle<PayBatch>((c, _) => Decision.Emit(Batch(c.CommandId), new BatchRequested(c.CommandId, c.Entries, c.Correct, c.ChangeBankIban)))
            .Handle<CorrectBatch>((c, _) => Decision.Emit(PayTestModule.Note(c.Key), new NoteWritten(c.Key, "corrected")))
            .Handle<Relay>((c, _) => Decision.Emit(StreamId.For(RelayCategory, c.CommandId), new Relayed(c.CommandId, c.Account, c.Amount, c.Correct, c.Reason, c.Hops, c.BatchKey)))
            .Handle<SetForward>((c, _) => Decision.Save(Forward(c.Account), new ForwardState(c.To)))
            .Handle<SetHold>((c, _) => Decision.Save(Hold(c.Account), new HoldState(c.Held)))
            .Handle<SetDefaultReference>((c, _) => Decision.Save(DefaultReference(c.Account), new DefaultReferenceState(c.Reference)))
            .Handle<Escalate>((c, _) => Decision.Emit(StreamId.For(EscalationCategory, c.CommandId), new Escalated(c.CommandId, c.ApprovalId, c.Kind)))
            .Default<Pay>(new DefaultReferenceDefaulter())
            .React<BatchRequested>(reactors)
            .React<Relayed>(reactors)
            .React<Escalated>(reactors);
    }

    /// <summary>Fills a null payment reference from the account's default reference record.</summary>
    private sealed class DefaultReferenceDefaulter : ICommandDefaulter<Pay>
    {
        public Pay Default(Pay command, IReadContext reads)
        {
            var preset = reads.Get<DefaultReferenceState>(DefaultReference(command.Account));
            return command.Reference is null && preset?.Reference is { } reference ? command with { Reference = reference } : command;
        }
    }

    private sealed class Reactors : ISyncReactor<BatchRequested>, ISyncReactor<Relayed>, ISyncReactor<Escalated>
    {
        public IEnumerable<Command> React(BatchRequested @event, IReadContext reads)
        {
            var tenant = reads.Context.Tenant;
            var commands = new List<Command>();
            for (var i = 0; i < @event.Entries.Count; i++)
            {
                var entry = @event.Entries[i];
                if (reads.Get<HoldState>(Hold(entry.Account)) is { Held: true })
                {
                    continue;
                }

                var account = reads.Get<ForwardState>(Forward(entry.Account))?.To ?? entry.Account;
                commands.Add(new Pay(PaymentId(tenant, @event.BatchId, i), account, entry.Amount, entry.Reference));
            }

            if (@event.Correct)
            {
                commands.Add(new CorrectBatch(CorrectionId(tenant, @event.BatchId), "correct-" + @event.BatchId.ToString("N")));
            }

            if (@event.ChangeBankIban is { } iban && @event.Entries.Count > 0)
            {
                commands.Add(new ChangeBank(BankChangeId(tenant, @event.BatchId), @event.Entries[0].Account, iban));
            }

            return commands;
        }

        public IEnumerable<Command> React(Relayed @event, IReadContext reads)
        {
            var tenant = reads.Context.Tenant;
            return @event.Hops > 0
                ? [new Relay(RelayHopId(tenant, @event.RelayId), @event.Account, @event.Amount, @event.Correct, @event.Reason, @event.Hops - 1, @event.BatchKey)]
                : [new PayBatch(RelayBatchId(tenant, @event.RelayId, @event.BatchKey), [new BatchEntry(@event.Account, @event.Amount)], @event.Correct)];
        }

        public IEnumerable<Command> React(Escalated @event, IReadContext reads)
        {
            var id = EscalationFollowUpId(reads.Context.Tenant, @event.EscalationId);
            return @event.Kind switch
            {
                "reject" => [new RejectApproval(id, @event.ApprovalId, RejectionReason.NotNeeded)],
                "policy" => [new UpdatePolicy(id, [])],
                "dismiss" => [new DismissNotice(id, @event.ApprovalId)],
                "request" =>
                [
                    new RequestApproval(
                        id,
                        @event.ApprovalId,
                        @event.ApprovalId,
                        [],
                        reads.Context.Actor,
                        null,
                        null,
                        null,
                        new PolicyDecision(AutonomyLevel.ApprovalRequired, "escalated", null, false, @event.ApprovalId, null)),
                ],
                _ => [new ApproveApproval(id, @event.ApprovalId)],
            };
        }
    }
}
