using System.Xml.Linq;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The bank invariants of spec docs/specs/slice-3/bank.md over random command sequences (CsCheck, in memory): a payment
/// file never names a vendor account that is not in effect; statements balance and are imported once; entries and
/// payments are matched one to one, duplicates and void entries never; simulate equals execute; replay rebuilds
/// identical state; retries are duplicates.
/// </summary>
public sealed class BankPropertyTests
{
    private static readonly VendorBankAccount[] Pool = [new(IbanA, BicA), new(IbanB), new(IbanC)];

    private static readonly Guid[] Files =
    [
        new("6f1e0000-0000-4000-8000-0000000000a1"),
        new("6f1e0000-0000-4000-8000-0000000000a2"),
        new("6f1e0000-0000-4000-8000-0000000000a3"),
    ];

    /// <summary>One random step: who runs it, what kind of command, and two numbers that pick its details.</summary>
    private sealed record Step(int Actor, int Kind, int Mask, int Pick);

    private static readonly Gen<Step> Steps =
        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 9], Gen.Int[0, 7], Gen.Int[0, 2], (actor, kind, mask, pick) => new Step(actor, kind, mask, pick));

    /// <summary>P, Q, R (signed in a minute ago) and an agent for P; built per call so the sign-in stays recent.</summary>
    private static CommandContext ActorOf(int index) => index switch
    {
        0 => P,
        1 => Q,
        2 => R,
        _ => AgentForP,
    };

    private static IReadOnlyList<VendorBankAccount> Accounts(int mask) => [.. Pool.Where((_, i) => (mask & (1 << i)) != 0)];

    private static Command VendorOrFileCommand(InMemoryKernel kernel, Step step, ref int payments)
    {
        var vendor = Vendor(kernel);
        var file = Files[step.Pick];
        switch (step.Kind)
        {
            case 0:
                return new RequestVendorBankAccountChange(Id(), VendorV, Accounts(step.Mask));
            case 1:
                return new SetVendorCallbackPhone(Id(), VendorV, step.Pick switch { 0 => CallbackPhoneAsTyped, 1 => "+372 5555 0199", _ => null });
            case 2:
                return new RecordVendorBankAccountCallback(
                    Id(), VendorV, vendor.Version, step.Mask % 2 == 0 ? CallbackPhone : "+37255550199", DateTimeOffset.UnixEpoch,
                    (CallbackOutcome)step.Pick, null);
            case 3:
                return new ConfirmVendorBankAccountChange(Id(), VendorV, vendor.Version);
            case 4:
                return new RejectVendorBankAccountChange(Id(), VendorV);
            case 5:
                payments++;
                return Pay(10.00m);
            case 6:
                var iban = step.Mask < 3 ? null : Pool[step.Mask % 3].Iban;
                return new CreatePaymentFile(Id(), file, Lhv, Nov20, [new PaymentFileLine(FormattableString.Invariant($"PM-{Math.Max(1, payments)}"), iban)]);
            case 7:
                return new RegeneratePaymentFile(Id(), file, "again");
            case 8:
                return new CancelPaymentFile(Id(), file, "not needed");
            default:
                return new MarkPaymentFileSent(Id(), file);
        }
    }

    [Fact]
    public void A_payment_file_never_names_a_vendor_account_that_is_not_in_effect_when_it_is_generated()
    {
        // [INVARIANT] B96 / CLAUDE.md "pain.001 never includes an unconfirmed account": whatever people and agents request,
        // call back, confirm, reject, pay and generate in whatever order, every creditor IBAN of every file generation -
        // in the event, in the file's state and in the rendered pain.001 XML - is one of the vendor's bank accounts in
        // effect right after that generation committed.
        var generations = 0;
        Steps.Array[1, 30].Sample(
            steps =>
            {
                // A in effect from the start (Q requested, P called back, R confirmed), so files are generated in most
                // runs; the random steps then request, call back, confirm and reject other accounts around them.
                var kernel = WithParties();
                ConfirmAccounts(kernel, VendorV, Pool[0]);
                var payments = 0;
                foreach (var step in steps)
                {
                    var context = ActorOf(step.Actor);
                    var command = VendorOrFileCommand(kernel, step, ref payments);
                    var result = Exec(kernel, context, command);
                    if (!result.Committed || result.Events.All(e => e.Event is not (PaymentFileCreated or PaymentFileRegenerated)))
                    {
                        continue;
                    }

                    generations++;
                    var inEffect = Vendor(kernel).BankAccounts.Select(a => a.Iban).ToHashSet(StringComparer.Ordinal);
                    var fileId = command is CreatePaymentFile c ? c.FileId : ((RegeneratePaymentFile)command).FileId;
                    var state = kernel.State<PaymentFileState>(BankStreams.PaymentFile(Company, fileId))!;
                    foreach (var created in result.Events.Select(e => e.Event).OfType<PaymentFileCreated>())
                    {
                        Assert.All(created.Transactions, t => Assert.Contains(t.Iban, inEffect));
                    }

                    Assert.All(state.File.Transactions, t => Assert.Contains(t.Iban, inEffect));
                    var xml = XDocument.Parse(System.Text.Encoding.UTF8.GetString(new Pain001Format().Write(PaymentFiles.Document(state, DateTimeOffset.UnixEpoch))));
                    XNamespace ns = Pain001Format.Namespace;
                    var creditorIbans = xml.Descendants(ns + "CdtrAcct").Select(a => a.Element(ns + "Id")!.Element(ns + "IBAN")!.Value).ToArray();
                    Assert.NotEmpty(creditorIbans);
                    Assert.All(creditorIbans, iban => Assert.Contains(iban, inEffect));
                }
            },
            iter: 80,
            threads: 1);

        Assert.True(generations > 0, "The sequences must generate files at all, or the property proves nothing.");
    }

    // --- statements, entries and matching ----------------------------------------------------------

    private static readonly string[] StatementIds = ["S-1", "S-2", "S-3"];
    private static readonly string?[] BankRefs = ["R1", "R2", "R3", null];
    private static readonly decimal[] Amounts = [10.00m, 20.00m, -10.00m, -20.00m];

    private sealed record LineSpec(int Amount, int BankRef, int Day);

    private sealed record StatementStep(int Kind, int Statement, int Hash, bool OffByACent, LineSpec[] Lines, int Pick);

    private static readonly Gen<LineSpec> LineSpecs = Gen.Select(Gen.Int[0, 3], Gen.Int[0, 3], Gen.Int[1, 30], (a, r, d) => new LineSpec(a, r, d));

    private static readonly Gen<StatementStep> StatementSteps = Gen.Select(
        Gen.Int[0, 6], Gen.Int[0, 2], Gen.Int[0, 2], Gen.Int[0, 9].Select(i => i == 0), LineSpecs.Array[0, 3], Gen.Int[0, 5],
        (kind, statement, hash, off, lines, pick) => new StatementStep(kind, statement, hash, off, lines, pick));

    private static Command StatementCommand(InMemoryKernel kernel, StatementStep step, ref decimal balance, List<ImportBankStatement> imported)
    {
        var entries = kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().OrderBy(e => e.Entry.StatementId, StringComparer.Ordinal).ThenBy(e => e.Entry.Line).ToArray();
        var entry = entries.Length == 0 ? null : entries[step.Pick % entries.Length];
        var payments = kernel.Log.Select(e => e.Event).OfType<PaymentRecorded>().Where(p => p.Direction == PaymentDirection.Made).Select(p => p.No).ToArray();
        switch (step.Kind)
        {
            case 0 when step.Hash == 0 && imported.Count > 0:
                // An earlier statement's content again, under a random id: a duplicate unless that statement was voided.
                return imported[step.Pick % imported.Count] with { CommandId = Id(), StatementId = StatementIds[step.Statement] };
            case 0:
            case 1:
                var lines = step.Lines.Select(l => new BankStatementLine(new DateOnly(2026, 11, l.Day), Amounts[l.Amount], null, BankRefs[l.BankRef], null, null, null, null, null)).ToArray();
                var closing = balance + lines.Sum(l => l.Amount) + (step.OffByACent ? 0.01m : 0m);
                var command = new ImportBankStatement(Id(), Lhv, LhvIban, StatementIds[step.Statement], Nov1, Nov30, Eur, balance, closing, lines);
                return command;
            case 2:
                return new VoidBankStatement(Id(), Lhv, StatementIds[step.Statement], "redo");
            case 3 when entry is not null:
                // Record a payment for the entry as its sign says: received from C or made to V.
                return entry.Entry.Amount > 0
                    ? BankTestData.Receive(entry.Entry.Amount, entry.Entry.BookingDate, bankEntryId: entry.Entry.EntryId)
                    : Pay(-entry.Entry.Amount, entry.Entry.BookingDate, bankEntryId: entry.Entry.EntryId);
            case 4 when entry is not null && payments.Length > 0:
                return new MatchBankEntryToPayment(Id(), entry.Entry.EntryId, payments[step.Pick % payments.Length]);
            case 5 when entry is not null:
                return new UnmatchBankEntry(Id(), entry.Entry.EntryId);
            default:
                return Pay(step.Pick % 2 == 0 ? 10.00m : 20.00m, new DateOnly(2026, 11, 1 + step.Pick));
        }
    }

    [Fact]
    public void Statements_balance_import_once_and_entries_and_payments_match_one_to_one()
    {
        // [INVARIANT] Statements: every imported statement balances; a statement id and a content hash are live at most
        // once per bank account, and the hash is the one computed from the statement's typed content; an entry is matched to at most one payment and a payment to at most one entry; duplicate and
        // void entries are never matched; a matched payment is never reversed; simulate equals execute (Exec), and
        // replaying the log rebuilds identical state.
        var imports = 0;
        StatementSteps.Array[1, 25].Sample(
            steps =>
            {
                var kernel = WithInvoices();
                var balance = 0m;
                var importedCommands = new List<ImportBankStatement>();
                foreach (var step in steps)
                {
                    var command = StatementCommand(kernel, step, ref balance, importedCommands);
                    var result = Exec(kernel, P, command);
                    if (result.Committed && command is ImportBankStatement imported)
                    {
                        imports++;
                        balance = imported.ClosingBalance;
                        importedCommands.Add(imported);
                        Assert.Equal(BankStatementHash.Of(imported), result.Events.Select(e => e.Event).OfType<BankStatementImported>().Single().ContentHash);
                    }
                }

                // Every import balanced: opening + credits − debits = closing, and the totals are the entries imported with it.
                foreach (var import in kernel.Log.Where(e => e.Event is BankStatementImported).GroupBy(e => e.CommandId))
                {
                    var statement = (BankStatementImported)import.Single().Event;
                    var lines = kernel.Log.Where(e => e.CommandId == import.Key).Select(e => e.Event).OfType<BankEntryImported>().ToArray();
                    Assert.Equal(statement.ClosingBalance, statement.OpeningBalance + statement.CreditTotal - statement.DebitTotal);
                    Assert.Equal(statement.CreditTotal, lines.Where(l => l.Amount > 0).Sum(l => l.Amount));
                    Assert.Equal(statement.DebitTotal, -lines.Where(l => l.Amount < 0).Sum(l => l.Amount));
                    Assert.Equal(statement.LineCount, lines.Length);
                }

                var statements = kernel.Streams().Values.Select(s => s.State).OfType<BankStatementState>().Where(s => !s.Voided).ToArray();
                Assert.Equal(statements.Length, statements.Select(s => s.Statement.StatementId).Distinct().Count());
                Assert.Equal(statements.Length, statements.Select(s => s.Statement.ContentHash).Distinct().Count());

                var entries = kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().ToArray();
                var matched = entries.Where(e => e.Status == BankEntryStatus.Matched).ToArray();
                Assert.All(matched, e => Assert.NotNull(e.PaymentNo));
                Assert.Equal(matched.Length, matched.Select(e => e.PaymentNo).Distinct().Count());
                Assert.All(entries.Where(e => e.Status != BankEntryStatus.Matched), e => Assert.Null(e.PaymentNo));
                Assert.All(matched, e => Assert.Null(kernel.State<PaymentState>(PaymentStreams.Payment(Company, e.PaymentNo!))!.ReversedOn));
                Assert.All(matched, e =>
                {
                    var payment = kernel.State<PaymentState>(PaymentStreams.Payment(Company, e.PaymentNo!))!.Payment;
                    Assert.Equal(Math.Abs(e.Entry.Amount), payment.Amount);
                    Assert.Equal(e.Entry.Amount > 0, payment.Direction == PaymentDirection.Received);
                    Assert.Equal(e.Entry.BookingDate, payment.PostingDate);
                });

                // Duplicate and void entries were never matched, not even for a while: walking the log in order, every match
                // targets an entry whose latest import was not a duplicate and which was not voided since.
                var importedAsDuplicate = new Dictionary<Guid, bool>();
                foreach (var e in kernel.Log.Select(r => r.Event))
                {
                    switch (e)
                    {
                        case BankEntryImported i:
                            importedAsDuplicate[i.EntryId] = i.DuplicateOf is not null;
                            break;
                        case BankEntryVoided v:
                            importedAsDuplicate[v.EntryId] = true;
                            break;
                        case BankEntryMatched m:
                            Assert.False(importedAsDuplicate[m.EntryId], $"Entry {m.EntryId} was matched while duplicate or void.");
                            break;
                    }
                }

                var replayed = kernel.Replay();
                Assert.Equal(Json(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)), Json(replayed.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)));
            },
            iter: 60,
            threads: 1);

        Assert.True(imports > 0, "Some statements must import, or the property proves nothing.");
    }

    [Fact]
    public void Retrying_any_committed_bank_command_returns_its_stored_result_and_changes_nothing()
    {
        // [INVARIANT] Idempotent retries: every committed import, void, match, unmatch and payment-file command retried
        // with its id (a lost reply) is a duplicate and leaves the log, journal and records alone.
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Si1(), Si2(), PurchaseInvoice(1000.00m));
        var pay = Pay(1000.00m, applications: Apply("PI-1"));
        var statement = S1();
        var record = BankTestData.Receive(434.00m, reference: "13", bankEntryId: E1, applications: Apply("SI-1"));
        var file = new CreatePaymentFile(Id(), Files[0], Lhv, Nov20, [new PaymentFileLine("PM-1")]);
        Command[] commands =
        [
            pay, statement, record, new MatchBankEntryToPayment(Id(), E3, "PM-1"), new UnmatchBankEntry(Id(), E3), file,
            new RegeneratePaymentFile(Id(), Files[0], "again"), new MarkPaymentFileSent(Id(), Files[0]),
        ];

        foreach (var command in commands)
        {
            var first = Ok(kernel, P, command);
            var before = (kernel.Log.Count, kernel.Journal.Count, kernel.RecordVersions.Count, Snapshot(kernel));

            var retry = kernel.Execute(P, CommandPlan.Of(command));

            Assert.True(retry.Duplicate && retry.Committed, $"{command.GetType().Name}: {Json(retry.Errors)}");
            Assert.Equal(Json(first.Events), Json(retry.Events));
            Assert.Equal(before, (kernel.Log.Count, kernel.Journal.Count, kernel.RecordVersions.Count, Snapshot(kernel)));
        }
    }

    [Fact]
    public void Retrying_a_payment_file_command_after_the_sign_in_window_still_returns_the_stored_result()
    {
        // [INVARIANT] A retry is not a new decision: a lost reply retried 20 minutes later is not refused for step-up.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var kernel = NewKernel(clock, NewLhv(), NewVendor());
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m));
        var create = new CreatePaymentFile(Id(), Files[0], Lhv, Nov20, [new PaymentFileLine("PM-1")]);
        var signedIn = P with { SignedInAt = clock.Now };
        var first = kernel.Execute(signedIn, CommandPlan.Of(create));
        Assert.True(first.Committed, Json(first.Errors));

        clock.Now += TimeSpan.FromMinutes(20);
        var retry = kernel.Execute(signedIn, CommandPlan.Of(create));

        Assert.True(retry.Duplicate && retry.Committed, Json(retry.Errors));
    }
}
