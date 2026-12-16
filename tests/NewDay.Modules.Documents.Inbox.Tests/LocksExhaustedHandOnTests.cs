using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md decision 18 (#318, reviewer M1) with inbox-hand-on.md IN90 and IN94: the hand-on
/// records a refused hand-on command on the item for good (<c>inbox.record-hand-on-refusal</c>; "a refusal is never
/// retried automatically"), and throws any other failure for the subscriber to retry. <c>kernel.locks-exhausted</c> is a
/// condition of that moment, "as with a conflict" (IN94 already treats the kernel's conflict exception so), and its
/// refusal is not stored: the worker must not record it on the item, and the next delivery hands the item on.
/// </summary>
public sealed class LocksExhaustedHandOnTests
{
    public static TheoryData<string> Workers => ["e-invoice", "bank"];

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task A_locks_exhausted_hand_on_is_not_recorded_on_the_item_and_the_next_delivery_hands_it_on(string worker)
    {
        // [SCENARIO] An e-invoice (D1x) or a bank statement (S1) mailed in; the hand-on command (e-invoice.receive or the
        // bank import proposal) is answered kernel.locks-exhausted once. Nothing is written: no refusal on the item, the
        // item stays new; the worker throws for the subscriber to redeliver (or has retried and handed on by itself). The
        // next delivery hands it on, and no refusal is ever recorded.
        var rig = new HandOnRig();
        var content = worker == "e-invoice" ? D1x : S1;
        var recorded = await rig.MailAsync(content);
        var locks = new LocksExhaustedKernel(rig.Simulating, p => !p.Commands.Any(c => c is RecordInboxHandOnRefusal));
        var eInvoices = new EInvoiceInboxWorker(locks, rig.Kernel, rig.Content, EInvoiceProviders.Of(HandOnModules()), Tenant);
        var bank = new BankInboxWorker(locks, rig.Kernel, rig.Content, [new Camt053Format()], Tenant);
        Task<InboxHandOnOutcome> handOn(RecordedEvent e) => worker == "e-invoice" ? eInvoices.HandleAsync(e, Ct) : bank.HandleAsync(e, Ct);
        var done = worker == "e-invoice" ? InboxHandOnOutcomeKind.HandedOn : InboxHandOnOutcomeKind.Proposed;
        var log = rig.Kernel.Log.Count;

        InboxHandOnOutcome? outcome = null;
        var thrown = await Xunit.Record.ExceptionAsync(async () => outcome = await handOn(recorded));

        Assert.Equal(1, locks.Refusals); // Test setup: the hand-on command was answered locks-exhausted.
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Null(Item(rig.Kernel, content)!.HandOnRefusal);
        if (thrown is not null)
        {
            Assert.Equal(log, rig.Kernel.Log.Count);
            Assert.Equal(InboxItemStatus.New, Item(rig.Kernel, content)!.Status);
            Assert.Equal(done, (await handOn(recorded)).Kind);
        }
        else
        {
            // Not thrown: the subscriber will not redeliver, so the worker must have retried and handed on by itself.
            Assert.Equal(done, outcome!.Kind);
        }

        Assert.Equal(InboxItemStatus.Done, Item(rig.Kernel, content)!.Status);
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Null(Item(rig.Kernel, content)!.HandOnRefusal);
    }
}

/// <summary>
/// A kernel that answers the first <paramref name="times"/> executions of a plan <paramref name="when"/> matches with the
/// PostgreSQL kernel's <c>kernel.locks-exhausted</c> refusal (period-close decision 18: field null, rule
/// <c>lock-table-full</c>, args <c>command</c> and <c>locks</c>; nothing written, not stored), and passes every other
/// call to <paramref name="inner"/>.
/// </summary>
internal sealed class LocksExhaustedKernel(IKernel inner, Func<CommandPlan, bool> when, int times = 1) : IKernel
{
    private readonly object _gate = new();
    private int _refusals;

    /// <summary>How many executions were answered locks-exhausted.</summary>
    public int Refusals
    {
        get
        {
            lock (_gate)
            {
                return _refusals;
            }
        }
    }

    /// <inheritdoc />
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    /// <inheritdoc />
    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_refusals < times && when(plan))
            {
                _refusals++;
                var command = ContractNameAttribute.Of(plan.Commands[0].GetType()) ?? plan.Commands[0].GetType().Name;
                var error = new TypedError(
                    KernelErrorCodes.LocksExhausted,
                    $"The database could not lock everything {command} needs at this moment. Nothing was saved.",
                    rule: "lock-table-full",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = command, ["locks"] = 7_900.ToString(CultureInfo.InvariantCulture) });
                return Task.FromResult(new ExecutionResult(plan.PlanId, ExecutionMode.Execute, Committed: false, Duplicate: false, [new StepResult(plan.Commands[0], [], [], [], [error], [])]));
            }
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
