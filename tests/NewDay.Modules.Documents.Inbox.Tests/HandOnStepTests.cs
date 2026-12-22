using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL11 for the two workers that hand on
/// inbox items: they ask whether their server still has the lease once the file was read, before the command or the refusal of an
/// item without one, and not between a refused command and the record of its refusal. Written with the code.
/// </summary>
public sealed class HandOnStepTests
{
    private const string Refusal = "inbox.record-hand-on-refusal";

    /// <summary>What comes to the inbox, and what the worker does with it once it may.</summary>
    public static TheoryData<string, string[]> Items => new()
    {
        { "an e-invoice", ["e-invoice.receive"] },
        { "a statement", [BankInboxWorker.ProposeCommand] },
        { "a statement of an unknown account", [BankInboxWorker.ProposeCommand, Refusal] },
        { "a statement that cannot be read", [Refusal] },
        { "a statement whose file is gone", [Refusal] },
    };

    private static Task<RecordedEvent> MailAsync(HandOnRig rig, string item) => item switch
    {
        "an e-invoice" => rig.MailAsync(D1x),
        "a statement" => rig.MailAsync(S1),
        "a statement of an unknown account" => rig.MailAsync(S9),
        "a statement that cannot be read" => rig.ReceiveAsAsync(BrokenStatement, InboundKinds.BankStatement, Camt053Format.FormatCode, mail: true),
        _ => rig.ReceiveAsAsync(S1, InboundKinds.BankStatement, Camt053Format.FormatCode, mail: true, store: false),
    };

    /// <summary>The worker of the item. When it asks, the file must have been read.</summary>
    private static Func<RecordedEvent, CancellationToken, Task<InboxHandOnOutcome>> WorkerOf(HandOnRig rig, WorkerSteps steps, string item)
    {
        return item == "an e-invoice"
            ? new EInvoiceInboxWorker(steps, steps, rig.Content, EInvoiceProviders.Of(HandOnModules()), Tenant) { BeforeStep = AskAsync }.HandleAsync
            : new BankInboxWorker(steps, steps, rig.Content, [new Camt053Format()], Tenant) { BeforeStep = AskAsync }.HandleAsync;

        Task AskAsync(CancellationToken cancellationToken)
        {
            Assert.Equal(steps.Log.Count(s => s == WorkerSteps.Ask) + 1, rig.Blobs.Reads);
            return steps.AskAsync(cancellationToken);
        }
    }

    [Theory]
    [MemberData(nameof(Items))]
    public async Task WL11_it_asks_once_after_the_file_was_read(string item, string[] then)
    {
        // [SCENARIO] WL11
        var rig = new HandOnRig();
        var recorded = await MailAsync(rig, item);
        using var steps = new WorkerSteps(rig.Kernel);

        await WorkerOf(rig, steps, item)(recorded, steps.Held);

        Assert.Equal(["read", "ask", .. then], steps.Log);
    }

    [Theory]
    [MemberData(nameof(Items))]
    public async Task WL11_without_the_lease_an_item_is_neither_handed_on_nor_refused(string item, string[] then)
    {
        // [SCENARIO] WL11: a refusal would keep the item from being handed on by the server that has the lease now.
        var rig = new HandOnRig();
        var recorded = await MailAsync(rig, item);
        using var steps = new WorkerSteps(rig.Kernel, loseAt: 1);
        var worker = WorkerOf(rig, steps, item);
        var log = rig.Kernel.Log.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker(recorded, steps.Held));

        Assert.Equal(["read", "ask"], steps.Log);
        Assert.Equal(log, rig.Kernel.Log.Count);
        await worker(recorded, Ct);
        Assert.Equal(["read", "ask", .. then], steps.Log.Skip(2));
    }

    [Fact]
    public async Task WL11_a_hand_on_that_kept_failing_is_recorded_only_with_the_lease()
    {
        // [SCENARIO] WL11: what the subscriber records after its last attempt (IN95).
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(S1);
        using var steps = new WorkerSteps(rig.Kernel, loseAt: 1);
        Task<ExecutionResult?> GiveUpAsync(CancellationToken cancellationToken) => InboxHandOnRunner.RecordFailureAsync(
            steps, steps, Tenant, BankInboxWorker.Actor, InboundKinds.BankStatement, BankInboxWorker.ProposeCommand, recorded, steps.AskAsync, cancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GiveUpAsync(steps.Held));
        Assert.Equal(["read", "ask"], steps.Log);
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));

        Assert.True((await GiveUpAsync(Ct))!.Committed);
        Assert.Equal(["read", "ask", Refusal], steps.Log.Skip(2));
    }
}
