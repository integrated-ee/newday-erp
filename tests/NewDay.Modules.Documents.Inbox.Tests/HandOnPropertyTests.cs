using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec docs/specs/slice-4/inbox-hand-on.md "Invariants": each item is handed on at most once, whatever is delivered
/// how often and whatever people do meanwhile; nothing reaches the bank books without a person; simulate equals
/// commit; replay rebuilds identical state.
/// </summary>
public sealed class HandOnPropertyTests
{
    private static readonly byte[][] Files = [D1x, D2x, U1, S1, S9, P1];

    private static readonly string[] FileNames = ["d1.xml", "d2.xml", "u1.xml", "s1.xml", "s9.xml", "p1.pdf"];

    private static Guid ItemAt(int file) => ItemOf(Files[file]);

    /// <summary>Every file received: the even ones by mail, the odd ones uploaded, classified by the installed classifiers.</summary>
    private static async Task<HandOnRig> RigWithItemsAsync()
    {
        var rig = new HandOnRig();
        for (var i = 0; i < Files.Length; i++)
        {
            _ = i % 2 == 0 ? await rig.MailAsync(Files[i], FileNames[i]) : await rig.UploadAsync(Files[i], FileNames[i]);
        }

        return rig;
    }

    private static InMemoryKernel KernelWithItems() => RigWithItemsAsync().GetAwaiter().GetResult().Kernel;

    // ---- Worker level ---------------------------------------------------------------------------------------------

    /// <summary>
    /// One step: 0-11 deliver file k's <c>inbox.item-received</c> to the e-invoice (k) or bank (k - 6) worker; 12-29 a
    /// person acts; 30-41 deliver the latest event of file k's item (reopened, dismissed, completed, refused, ...) to the
    /// e-invoice (k - 30) or bank (k - 36) worker (spec IN96, IN97); 42-47 a person completes file k - 42's item by hand
    /// (IN97, IN106).
    /// </summary>
    private static async Task StepAsync(HandOnRig rig, int step)
    {
        if (step >= 42)
        {
            // A person's command may be refused (the item is not new): that is part of the sequence.
            Exec(rig.Kernel, Person, new CompleteInboxItem(Id(), ItemAt(step - 42)));
            return;
        }

        if (step < 12)
        {
            var recorded = rig.ItemEvent(Files[step % 6]);
            _ = step < 6 ? await rig.EInvoiceAsync(recorded) : await rig.BankAsync(recorded);
            return;
        }

        if (step >= 30)
        {
            var latest = rig.LatestItemEvent(Files[(step - 30) % 6]);
            _ = step < 36 ? await rig.EInvoiceAsync(latest) : await rig.BankAsync(latest);
            return;
        }

        var file = step % 6;
        Command command = ((step - 12) / 6) switch
        {
            0 => new DismissInboxItem(Id(), ItemAt(file), "spam"),
            1 => new ReopenInboxItem(Id(), ItemAt(file), "look again"),
            _ => file % 2 == 0 ? new ConfirmBankImport(Id(), ItemAt(3)) : new RejectBankImport(Id(), ItemAt(file < 3 ? 3 : 4), "not ours"),
        };

        // A person's command may be refused (an item already new, no proposal yet): that is part of the sequence. The
        // person is signed in, or no import could ever be confirmed (#859).
        Exec(rig.Kernel, SignedInPerson, command);
    }

    private static void AssertHandedOnAtMostOnce(HandOnRig rig)
    {
        var kernel = rig.Kernel;
        foreach (var file in Enumerable.Range(0, Files.Length))
        {
            var item = ItemAt(file);
            var received = kernel.Log.Where(e => e.Event is EInvoiceReceived r && r.InboxItemId == item).ToArray();
            var proposed = kernel.Log.Where(e => e.Event is BankImportProposed p && p.InboxItemId == item).ToArray();
            var refused = kernel.Log.Where(e => e.Event is InboxHandOnRefused r && r.ItemId == item).ToArray();
            Assert.True(received.Length <= 1, $"Item {file} was received {received.Length} times.");
            Assert.True(proposed.Length <= 1, $"Item {file} was proposed {proposed.Length} times.");
            Assert.True(refused.Length <= 1, $"Item {file} has {refused.Length} refusals.");
            Assert.True(received.Length + proposed.Length + refused.Length <= 1, $"Item {file} was handed on and refused, or handed on twice.");

            // Every hand-on completes its item in its own commit.
            foreach (var handOn in received.Concat(proposed))
            {
                Assert.Contains(kernel.Log, e => e.CommandId == handOn.CommandId && e.Event is InboxItemCompleted c && c.ItemId == item);
            }

            // Structure decides: an e-invoice item only ever goes to e-invoicing, a statement only to the bank.
            var kind = kernel.State<InboxItemState>(StreamOf(Files[file]))!.Kind;
            Assert.True(received.Length == 0 || kind == InboundKinds.EInvoice);
            Assert.True(proposed.Length == 0 || kind == InboundKinds.BankStatement);
        }

        // Nothing reaches the bank books without a person's confirmation.
        foreach (var imported in kernel.Log.Where(e => e.Event is BankStatementImported or BankEntryImported))
        {
            var audit = Assert.Single(kernel.Audit, a => a.CommandId == imported.CommandId);
            Assert.Equal(("bank-import.confirm", ActorKind.Person), (audit.CommandName, audit.Actor.Kind));
        }

        // P1 (other) and S9 (unknown IBAN) are never handed on.
        Assert.DoesNotContain(kernel.Log, e => e.Event is EInvoiceReceived r && r.InboxItemId == ItemAt(5));
        Assert.DoesNotContain(kernel.Log, e => e.Event is BankImportProposed p && p.InboxItemId == ItemAt(4));
        AssertNothingHandedOnAfterAPersonCompletedIt(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    /// <summary>
    /// No item is handed on (<c>e-invoice.received</c> or <c>bank.import-proposed</c> naming it) after a person completed
    /// it by hand (<c>inbox.complete</c>), whatever happened to it since (spec IN97, IN106).
    /// </summary>
    private static void AssertNothingHandedOnAfterAPersonCompletedIt(InMemoryKernel kernel)
    {
        var log = kernel.Log.Select((e, i) => (Recorded: e, Index: i)).ToArray();
        foreach (var file in Enumerable.Range(0, Files.Length))
        {
            var item = ItemAt(file);
            var byHand = log
                .Where(x => x.Recorded.Event is InboxItemCompleted c && c.ItemId == item
                    && Assert.Single(kernel.Audit, a => a.CommandId == x.Recorded.CommandId).CommandName == "inbox.complete")
                .Select(x => x.Index)
                .DefaultIfEmpty(int.MaxValue)
                .Min();
            var later = log
                .Where(x => x.Index > byHand && ((x.Recorded.Event is EInvoiceReceived r && r.InboxItemId == item) || (x.Recorded.Event is BankImportProposed p && p.InboxItemId == item)))
                .ToArray();
            Assert.True(later.Length == 0, $"Item {file} was handed on after a person completed it by hand.");
        }
    }

    [Fact]
    public void Each_item_is_handed_on_at_most_once_whatever_is_delivered_and_whatever_people_do()
    {
        // [INVARIANT] Each item is handed on at most once, also when reopened items' events are delivered (IN96, IN97);
        // refused items and items a person completed by hand are never handed on (IN97, IN106); nothing is imported without a person; simulate equals commit (every
        // worker plan); replay rebuilds identical state.
        Gen.Int[0, 47].Array[1, 30].Sample(
            steps =>
            {
                var rig = RigWithItemsAsync().GetAwaiter().GetResult();
                foreach (var step in steps)
                {
                    StepAsync(rig, step).GetAwaiter().GetResult();
                }

                AssertHandedOnAtMostOnce(rig);
            },
            iter: 40,
            threads: 1,
            print: steps => string.Join(",", steps));
    }

    [Fact]
    public void Delivering_every_event_in_any_order_any_number_of_times_gives_the_same_result()
    {
        // [INVARIANT] Idempotent per item: the outcome of a set of deliveries does not depend on order or repeats.
        var expected = Outcome([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);
        Gen.Int[0, 11].Array[0, 20].SelectMany(extra => Gen.Shuffle(Enumerable.Range(0, 12).Concat(extra).ToArray())).Sample(
            steps => Assert.Equal(expected, Outcome(steps)),
            iter: 25,
            threads: 1,
            print: steps => string.Join(",", steps));

        static string Outcome(int[] steps)
        {
            var rig = RigWithItemsAsync().GetAwaiter().GetResult();
            foreach (var step in steps)
            {
                StepAsync(rig, step).GetAwaiter().GetResult();
            }

            AssertHandedOnAtMostOnce(rig);

            // Which items were handed on, proposed, refused or left alone (D1x before D2x or the other way round is
            // decided by order, so the two are compared as a set).
            var states = Enumerable.Range(0, Files.Length)
                .Select(f => rig.Kernel.State<InboxItemState>(StreamOf(Files[f]))!)
                .Select(s => (s.Status, Refused: s.HandOnRefusal?.Target))
                .ToArray();
            return Json(new
            {
                d = new[] { states[0], states[1] }.OrderBy(s => s.Status).ThenBy(s => s.Refused, StringComparer.Ordinal).Select(s => $"{s.Status}/{s.Refused}").ToArray(),
                rest = states.Skip(2).Select(s => $"{s.Status}/{s.Refused}").ToArray(),
                received = All<EInvoiceReceived>(rig.Kernel).Count,
                proposed = All<BankImportProposed>(rig.Kernel).Count,
            });
        }
    }

    // ---- Command level --------------------------------------------------------------------------------------------

    private static readonly Guid[] CommandIds = [.. Enumerable.Range(1, 5).Select(i => new Guid($"00000000-0000-7334-8000-{i:D12}"))];

    private static ReceiveEInvoice ReceiveCommand(int file, Guid commandId)
    {
        var content = Files[file];
        var item = ItemAt(file);
        var (format, read) = EInvoiceFormats.Read(content, EInvoiceProviders.Of(HandOnModules()).Formats);
        return new ReceiveEInvoice(
            commandId, InboundOf(item), "inbox", item.ToString("D"), Sha(content), content.Length, format, read.Invoice, read.Problems,
            VendorId: read.Invoice is null ? null : VendorV, InboxItemId: item);
    }

    private static ProposeBankImport ProposeCommand(int file, Guid commandId)
    {
        var content = Files[file];
        var statements = new Camt053Format().Read(content).Statements
            .Select(s => new ProposedBankStatement(s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines))
            .ToArray();
        return new ProposeBankImport(commandId, ItemAt(file), Sha(content), Camt053Format.FormatCode, statements);
    }

    private static Gen<Command> Commands() =>
        Gen.Select(Gen.Int[0, 9], Gen.Int[0, Files.Length - 1], Gen.Int[0, CommandIds.Length - 1]).Select((what, file, id) => what switch
        {
            0 or 1 => (Command)ReceiveCommand(new[] { 0, 1, 2, 5 }[file % 4], CommandIds[id]),
            2 or 3 => ProposeCommand(new[] { 3, 4 }[file % 2], CommandIds[id]),
            4 => new ConfirmBankImport(Guid.NewGuid(), ItemAt(new[] { 3, 4 }[file % 2])),
            5 => new RejectBankImport(Guid.NewGuid(), ItemAt(new[] { 3, 4 }[file % 2]), "not ours"),
            6 => new RecordInboxHandOnRefusal(Guid.NewGuid(), ItemAt(file), "e-invoice.receive", [new InboxHandOnError("e-invoice.duplicate-number", "invoice.number", null)]),
            7 => new DismissInboxItem(Guid.NewGuid(), ItemAt(file), "spam"),
            8 => new ReopenInboxItem(Guid.NewGuid(), ItemAt(file), "back"),
            _ => new CompleteInboxItem(Guid.NewGuid(), ItemAt(file)),
        });

    /// <summary>Who runs the commands: a person signed in, or no import could ever be confirmed (#859).</summary>
    private static CommandContext SignedInNow(InMemoryKernel kernel) => TestContexts.SignedIn(kernel.UtcNow);

    [Fact]
    public void The_hand_on_commands_simulate_as_they_commit_refuse_without_writing_and_replay()
    {
        // [INVARIANT] Simulate equals commit; a refusal changes nothing; replay; one audit record per committed step;
        // and at the command level, too, an item gets at most one e-invoice and one proposal, each completing it. Random
        // runs confirm an import only now and then, so the shortest way to one runs first, with the same checks.
        KernelProperties.CheckSequences(
            KernelWithItems,
            Gen.Const(new Command[][] { [ProposeCommand(3, Guid.NewGuid())], [new ConfirmBankImport(Guid.NewGuid(), ItemAt(3))] }),
            kernel => Assert.Single(kernel.Log, e => e.Event is BankStatementImported),
            iterations: 1,
            context: SignedInNow);
        KernelProperties.Check(
            KernelWithItems,
            Commands(),
            kernel =>
            {
                foreach (var file in Enumerable.Range(0, Files.Length))
                {
                    var item = ItemAt(file);
                    var handOns = kernel.Log.Where(e => (e.Event is EInvoiceReceived r && r.InboxItemId == item) || (e.Event is BankImportProposed p && p.InboxItemId == item)).ToArray();
                    Assert.True(handOns.Length <= 1, $"Item {file} was handed on {handOns.Length} times.");
                    Assert.All(handOns, h => Assert.Contains(kernel.Log, e => e.CommandId == h.CommandId && e.Event is InboxItemCompleted c && c.ItemId == item));
                }

                Assert.DoesNotContain(kernel.Log, e => e.Event is EInvoiceReceived r && r.InboxItemId == ItemAt(5));
                Assert.DoesNotContain(kernel.Log, e => e.Event is BankImportProposed p && p.InboxItemId == ItemAt(4));
                foreach (var imported in kernel.Log.Where(e => e.Event is BankStatementImported))
                {
                    Assert.Equal("bank-import.confirm", Assert.Single(kernel.Audit, a => a.CommandId == imported.CommandId).CommandName);
                }
            },
            iterations: 60,
            maxLength: 20,
            context: SignedInNow);
    }

    /// <summary>
    /// The hand-on commands of D1x and S1 issued directly, mixed with a person completing, reopening and dismissing
    /// their items: the commands of the spec IN106 race, in every order.
    /// </summary>
    private static Gen<Command> PersonAndHandOn() =>
        Gen.Select(Gen.Int[0, 5], Gen.Int[0, 1], Gen.Int[0, CommandIds.Length - 1]).Select((what, which, id) =>
        {
            var file = which == 0 ? 0 : 3;
            Command HandOn(Guid commandId) => file == 0 ? ReceiveCommand(file, commandId) : ProposeCommand(file, commandId);
            return what switch
            {
                0 => HandOn(CommandIds[id]),
                1 => HandOn(Guid.NewGuid()),
                2 => new CompleteInboxItem(Guid.NewGuid(), ItemAt(file)),
                3 => new ReopenInboxItem(Guid.NewGuid(), ItemAt(file), "back"),
                4 => new DismissInboxItem(Guid.NewGuid(), ItemAt(file), "later"),
                _ => HandOn(Guid.NewGuid()),
            };
        });

    [Fact]
    public void No_item_is_handed_on_by_a_command_after_a_person_completed_it_by_hand()
    {
        // [INVARIANT] Spec IN106 (orchestrator decision, review of #334): the completed-by-hand rule holds in the
        // handlers, so no sequence of hand-on commands, completions, reopenings and dismissals hands on an item after a
        // person completed it; simulate equals commit, a refusal changes nothing, replay rebuilds identical state.
        KernelProperties.Check(
            KernelWithItems,
            PersonAndHandOn(),
            kernel =>
            {
                AssertNothingHandedOnAfterAPersonCompletedIt(kernel);
                foreach (var file in new[] { 0, 3 })
                {
                    var item = ItemAt(file);
                    Assert.True(
                        kernel.Log.Count(e => (e.Event is EInvoiceReceived r && r.InboxItemId == item) || (e.Event is BankImportProposed p && p.InboxItemId == item)) <= 1,
                        $"Item {file} was handed on more than once.");
                }
            },
            iterations: 100,
            maxLength: 12);
    }
}
