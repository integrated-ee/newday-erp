using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md decision 18 (#318, reviewer M1): <c>kernel.locks-exhausted</c> is a condition of
/// that moment, "as with a conflict"; its refusal is not stored and a retry with the same ids runs again. The auto-send
/// worker records a typed refusal of <c>e-invoice.send</c> for good (N35: <c>e-invoice.auto-send-refused</c>, status
/// Refused, and the event is done). For this answer it must record nothing and leave the posting to be retried, as it
/// does when the kernel throws: it throws for the subscriber to redeliver, or retries and sends itself.
/// </summary>
public sealed class LocksExhaustedAutoSendTests
{
    private static bool IsSend(CommandPlan plan) => plan.Commands.Any(c => ContractNameAttribute.Of(c.GetType()) == "e-invoice.send");

    [Fact]
    public async Task A_locks_exhausted_auto_send_is_not_recorded_refused_and_the_redelivery_sends()
    {
        // [SCENARIO] N33's givens (auto-send on, C in the channel's register, SI-1 posted). The auto-send's e-invoice.send is
        // answered kernel.locks-exhausted once. No auto-send refusal is recorded, the document is not Refused, and the
        // posting is not given up on: either the worker throws (the subscriber redelivers) or it has sent already. The
        // redelivery of the posting then requests the send once, under the id derived from the posting.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, SetUp(autoSend: true), Si1());
        var locks = new LocksExhaustedKernel(kernel, IsSend);
        var rig = new EInvoicingRig(kernel, clock, locks);
        var posting = rig.Logged<SalesInvoicePosted>();

        EInvoiceOutcome? outcome = null;
        var thrown = await Record.ExceptionAsync(async () => outcome = await rig.Outbound.HandleAsync(posting, Ct));

        Assert.Equal(1, locks.Refusals); // Test setup: the send was answered locks-exhausted.
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.NotEqual(OutboundEInvoiceStatus.Refused, OutboundState(kernel)?.Status);
        if (thrown is null)
        {
            // Not thrown: the subscriber will not redeliver, so the worker must have retried and sent by itself.
            Assert.Equal(EInvoiceOutcomeKind.Requested, outcome!.Kind);
        }

        var again = await rig.Outbound.HandleAsync(posting, Ct);

        Assert.NotEqual(EInvoiceOutcomeKind.AutoSendRefused, again.Kind);
        if (thrown is not null)
        {
            Assert.Equal(EInvoiceOutcomeKind.Requested, again.Kind);
        }

        var request = rig.Logged<EInvoiceSendRequested>();
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(Tenant, posting), request.CommandId);
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(kernel)!.Status);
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
