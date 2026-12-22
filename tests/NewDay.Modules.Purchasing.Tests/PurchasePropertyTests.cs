using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The CLAUDE.md invariants for purchases over random invoices and credit memos (CsCheck, in memory), and the done-when
/// of #60 over random vendor commands by people and agents. <see cref="KernelProperties.Check"/> already proves that
/// every entry balances, that simulate equals execute, that a refused plan changes nothing, that replay rebuilds
/// identical state and that every committed step is audited once; the invariants here are the purchasing ones.
/// </summary>
public sealed class PurchasePropertyTests
{
    private static readonly Guid[] Vendors = [VendorV, VendorW];

    private static readonly string[] Categories =
    [
        EstonianTaxCategories.Standard,
        EstonianTaxCategories.Reduced9,
        EstonianTaxCategories.Exempt,
        EstonianTaxCategories.ReverseChargePurchase,
        EstonianTaxCategories.ReverseChargeEuGoods,
    ];

    private static readonly string[] Accounts = [EstonianAccounts.Purchases, OtherExpenses];

    private static readonly string?[] Currencies = [null, Eur, Usd];

    /// <summary>A small pool of vendor invoice numbers, so duplicates happen often.</summary>
    private static readonly string[] VendorNumbers = ["A-1", "A-2", "a-1", " A-3 ", "B-1"];

    private static Gen<PurchaseLine> LineGen(int minPrice) =>
        Gen.Select(Gen.Int[1, 100_000], Gen.Int[minPrice, 10_000_000], Gen.OneOf(Accounts), Gen.OneOf(Categories), (q, p, account, category) =>
            new PurchaseLine("Line", q / 1000m, p / 10000m, account, category));

    private static readonly Gen<PurchaseLine[]> Lines =
        Gen.Select(LineGen(1), LineGen(0).Array[0, 4], (first, rest) => (PurchaseLine[])[first, .. rest]);

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.OneOf(VendorNumbers), Gen.Int[1, 30], Lines, Gen.OneOf(Currencies), (id, vendor, number, day, lines, currency) =>
            (Command)new PostPurchaseInvoice(id, vendor, number, new DateOnly(2026, 11, day), new DateOnly(2026, 11, day), lines, Currency: currency));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 8], Gen.Int[1, 30], (id, invoice, day) =>
            (Command)new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{invoice}"), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> Documents = Gen.OneOf(InvoiceGen, InvoiceGen, CreditMemoGen);

    /// <summary>Company EE with the pack, vendors V (DOMESTIC) and W (EU), USD at 0.92 from 1 Jan and 0.9137 from 15 Nov.</summary>
    private static InMemoryKernel NewPurchaseKernel() => NewKernel(
        null,
        NewVendor(),
        NewVendorW(),
        CreateUsd(),
        UsdRate(new DateOnly(2026, 1, 1), 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m));

    [Fact]
    public void Random_purchase_invoices_and_credit_memos_keep_the_payables_and_VAT_invariants() =>
        KernelProperties.Check(NewPurchaseKernel, Documents, DocumentInvariants, iterations: 60, maxLength: 12);

    [Fact]
    public void Retrying_any_committed_purchase_document_returns_its_stored_result_and_changes_nothing() =>
        // [INVARIANT] Idempotent retries: whatever invoices and credit memos ran before, retrying a committed one (same
        // command id, in a new plan) returns its number and entry again and leaves the log, journal and series alone;
        // the payables, VAT and gapless invariants still hold afterwards.
        Documents.Array[1, 10].Sample(
            commands =>
            {
                var kernel = NewPurchaseKernel();
                foreach (var command in commands.DistinctBy(c => c.CommandId))
                {
                    var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (!first.Committed)
                    {
                        continue;
                    }

                    var before = Json(new { kernel.Log.Count, Journal = kernel.Journal.Count, PI = kernel.LastSequence(Company, PurchaseNumberSeries.Invoice), PC = kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo) });
                    var retry = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [command]));

                    Assert.True(retry.Committed && retry.Succeeded && retry.Duplicate, $"The retry must return the stored result, but got {Json(retry.Errors)}");
                    Assert.Equal(Json(first.Numbers), Json(retry.Numbers));
                    Assert.Equal(Json(first.JournalEntries), Json(retry.JournalEntries));
                    Assert.Equal(before, Json(new { kernel.Log.Count, Journal = kernel.Journal.Count, PI = kernel.LastSequence(Company, PurchaseNumberSeries.Invoice), PC = kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo) }));
                }

                DocumentInvariants(kernel);
            },
            iter: 40,
            threads: 1);

    private static void DocumentInvariants(InMemoryKernel kernel)
    {
        var invoiceStates = States<PurchaseInvoiceState>(kernel, PurchaseStreams.InvoiceCategory);
        var invoices = invoiceStates.Select(s => s.Invoice).ToArray();
        var creditMemos = States<PurchaseCreditMemoState>(kernel, PurchaseStreams.CreditMemoCategory).Select(s => s.CreditMemo).ToArray();

        foreach (var invoice in invoices)
        {
            // The payables line is the first line, names the vendor and is the invoice's total in EUR, credited.
            var payables = Entry(kernel, invoice.No).Entry.Lines[0];
            Assert.Equal(invoice.PayablesAccount, payables.Account);
            Assert.Equal(-invoice.TotalAccounting, payables.Amount.Amount);
            Assert.Equal(PurchaseStreams.Party(invoice.VendorId), payables.Party);
            Assert.Equal(invoice.Net + invoice.Tax, invoice.Total);
            Assert.Equal(invoice.Net, invoice.Lines.Sum(l => l.Amount));
            Assert.Equal(invoice.Tax, invoice.Lines.Sum(l => l.ChargedTax));

            // A reverse charge is self-assessed and deducted in full: its two journal lines cancel out.
            foreach (var tax in invoice.TaxLines.Where(t => t.ReverseChargeEntryLine is not null))
            {
                var lines = Entry(kernel, invoice.No).Entry.Lines;
                Assert.Equal(-lines[tax.DeductibleEntryLine!.Value].Amount.Amount, lines[tax.ReverseChargeEntryLine!.Value].Amount.Amount);
                Assert.Equal(tax.AmountAccounting, lines[tax.DeductibleEntryLine.Value].Amount.Amount);
            }

            // Only the payables line names a party.
            Assert.All(Entry(kernel, invoice.No).Entry.Lines.Skip(1), l => Assert.Null(l.Party));
        }

        foreach (var vendor in Vendors)
        {
            // A vendor's balance on 2100 is what its uncredited invoices still claim, as a credit.
            var open = invoiceStates.Where(s => s.CreditMemoNo is null && s.Invoice.VendorId == vendor).Sum(s => s.Invoice.TotalAccounting);
            Assert.Equal(-open, Balance(kernel, EstonianAccounts.Payables, vendor));

            // Among a vendor's uncredited invoices, the vendor's own numbers are unique (trimmed, case-insensitive).
            var numbers = invoiceStates
                .Where(s => s.CreditMemoNo is null && s.Invoice.VendorId == vendor)
                .Select(s => s.Invoice.VendorInvoiceNo.Trim().ToUpperInvariant())
                .ToArray();
            Assert.Equal(numbers.Length, numbers.Distinct(StringComparer.Ordinal).Count());
        }

        Assert.Equal(invoiceStates.Count(s => s.CreditMemoNo is not null), creditMemos.Length);
        foreach (var creditMemo in creditMemos)
        {
            // A credit memo is its invoice's entry negated line by line, at the invoice's rates.
            Assert.Equal(creditMemo.No, kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, creditMemo.InvoiceNo!))?.CreditMemoNo);
            var invoice = Entry(kernel, creditMemo.InvoiceNo!).Entry.Lines;
            var reversal = Entry(kernel, creditMemo.No).Entry.Lines;
            Assert.Equal(invoice.Count, reversal.Count);
            for (var i = 0; i < invoice.Count; i++)
            {
                Assert.Equal(invoice[i].Account, reversal[i].Account);
                Assert.Equal(-invoice[i].Amount.Amount, reversal[i].Amount.Amount);
                Assert.Equal(invoice[i].Party, reversal[i].Party);
            }
        }

        AssertGapless(kernel, "PI-", PurchaseNumberSeries.Invoice, invoices.Length);
        AssertGapless(kernel, "PC-", PurchaseNumberSeries.CreditMemo, creditMemos.Length);
    }

    // --- #60 done-when: bank accounts change only through a person's confirmation --------------------

    private static readonly VendorBankAccount[] Accounts3 = [new(IbanA), new(IbanB), new(IbanForeign)];

    /// <summary>Four people signed in a minute before the step (a change needs several), one whose sign-in time is not known, an agent and the system.</summary>
    private static readonly Func<CommandContext>[] Actors =
        [() => FourEyes.P, () => FourEyes.Q, () => FourEyes.R, () => FourEyes.S, () => TestContexts.Default, () => TestContexts.AgentForUser, () => As(ActorKind.System)];

    private static readonly Gen<IReadOnlyList<VendorBankAccount>> AccountList =
        Gen.Int[0, 7].Select(mask => (IReadOnlyList<VendorBankAccount>)[.. Accounts3.Where((_, i) => (mask & (1 << i)) != 0)]);

    /// <summary>A vendor command and the actor running it.</summary>
    private sealed record VendorStep(Func<CommandContext> Actor, Command Command);

    /// <summary>Mostly callbacks and confirmations of the current version, so that changes take effect in many runs.</summary>
    private static readonly Gen<VendorStep> VendorSteps = Gen.Select(
        Gen.OneOf(Actors),
        Gen.Frequency((5, Gen.Int[0, 4]), (3, Gen.Const(5)), (4, Gen.Const(6))),
        AccountList,
        Gen.Int[1, 12],
        (actor, kind, accounts, version) => new VendorStep(actor, kind switch
        {
            0 => new RequestVendorBankAccountChange(Guid.NewGuid(), VendorV, accounts),
            1 => new ConfirmVendorBankAccountChange(Guid.NewGuid(), VendorV, version),
            2 => new RejectVendorBankAccountChange(Guid.NewGuid(), VendorV),
            3 => new UpdateVendor(Guid.NewGuid(), VendorV, Name: FormattableString.Invariant($"Vendor {version}")),
            4 => new RestoreVendorVersion(Guid.NewGuid(), VendorV, version),
            5 => FourEyes.Callback(-1), // replaced below by a callback about the current version
            _ => new ConfirmVendorBankAccountChange(Guid.NewGuid(), VendorV, -1), // replaced below by a confirm of the current version
        }));

    [Fact]
    public void A_vendors_bank_accounts_in_effect_change_only_through_a_confirmation_by_a_person()
    {
        // [SCENARIO] #60 done-when, as a property: whatever people, agents and the system run in whatever order, every
        // saved version whose bank accounts in effect differ from the version before was saved by
        // vendor.confirm-bank-account-change run by a person signed in, and it took exactly the list that was pending.
        var confirmed = 0;
        VendorSteps.Array[1, 20].Sample(
            steps =>
            {
                // A is requested and the callback phone is on file, so a callback and a confirmation are enough.
                var kernel = NewKernel(null, NewVendor(bankAccounts: [new VendorBankAccount(IbanA)]));
                Run(kernel, FourEyes.S, new SetVendorCallbackPhone(Id(), VendorV, FourEyes.PhoneAsTyped));
                var byCommand = new Dictionary<Guid, (CommandContext Context, Command Command)>();
                foreach (var step in steps)
                {
                    var current = kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorV))!.Version;
                    var command = step.Command switch
                    {
                        RecordVendorBankAccountCallback callback => callback with { ExpectedVersion = current },
                        ConfirmVendorBankAccountChange { ExpectedVersion: -1 } confirm => confirm with { ExpectedVersion = current },
                        _ => step.Command,
                    };
                    var context = step.Actor();
                    byCommand[command.CommandId] = (context, command);
                    _ = kernel.Execute(context, CommandPlan.Of(command));
                }

                var versions = kernel.RecordVersions
                    .Where(v => v.Record == PurchaseStreams.Vendor(Company, VendorV))
                    .OrderBy(v => v.Version)
                    .ToArray();
                Assert.Empty(Assert.IsType<VendorState>(versions[0].State).BankAccounts);
                for (var i = 1; i < versions.Length; i++)
                {
                    var before = Assert.IsType<VendorState>(versions[i - 1].State);
                    var after = Assert.IsType<VendorState>(versions[i].State);
                    Assert.Equal(versions[i].Version, after.Version);
                    if (Json(before.BankAccounts) == Json(after.BankAccounts))
                    {
                        continue;
                    }

                    var (context, command) = byCommand[versions[i].CommandId];
                    Assert.IsType<ConfirmVendorBankAccountChange>(command);
                    Assert.Equal(ActorKind.Person, context.Actor.Kind);
                    Assert.NotNull(context.SignedInAt);
                    Assert.Equal(Json(before.PendingBankAccounts), Json(after.BankAccounts));
                    Assert.Null(after.PendingBankAccounts);
                    confirmed++;
                }
            },
            iter: 100,
            threads: 1);

        Assert.True(confirmed > 0, "Some change must take effect, or the property proves nothing (#886).");
    }

    private static void AssertGapless(InMemoryKernel kernel, string prefix, string series, int documents)
    {
        var numbers = kernel.Journal
            .Select(e => e.Entry.DocumentNo)
            .Where(n => n is not null && n.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(Enumerable.Range(1, documents).Select(i => FormattableString.Invariant($"{prefix}{i}")).ToArray(), numbers);
        Assert.Equal((long)documents, kernel.LastSequence(Company, series));
    }

    private static TState[] States<TState>(InMemoryKernel kernel, string category)
        where TState : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<TState>(s.Value.State))];
}
