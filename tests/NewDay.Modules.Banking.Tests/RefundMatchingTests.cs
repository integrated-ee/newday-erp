using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/refunds.md §4–§6 (RF40–RF47, RF52, RF60): refunds are matched to bank entries exactly as payments are
/// (bank.md B30–B37, FX20–FX22): a refund from a vendor needs a money-in entry, a refund to a customer a money-out entry;
/// amount, currency (or the bank amount), booking date and G/L account must fit; the entry is matched in the same
/// transaction, linked later, and unmatched when the refund is reversed. A customer refund never goes in a payment file.
/// The entry record offers *Record refund from vendor* / *Record refund to customer* on open entries. A vendor's credit
/// note whose invoice is not in New Day is posted from the entry with <c>bank-entry.post-to-account</c> (RF60).
/// Givens: LHV, C, D, V; PI-1 1000.00 and PM-1 1200.00 on 10 Nov applying it (PM-1 open +200.00); SI-1 434.00 and PR-1
/// 500.00 on 10 Nov applying it (PR-1 open -66.00); statement S7 with R1 +200.00 and R2 -66.00 on 20 Nov.
/// </summary>
public sealed class RefundMatchingTests
{
    private const string S7Id = "LHV-2026-11-007";

    private static Guid R1 => EntryId(S7Id, 1);

    private static Guid R2 => EntryId(S7Id, 2);

    private static InMemoryKernel WithS7()
    {
        var kernel = WithParties();
        Given(
            kernel,
            P,
            PurchaseInvoice(1000.00m),
            Pay(1000.00m + 200.00m, Nov10, applications: Apply("PI-1")),
            Si1(),
            BankTestData.Receive(500.00m, Nov10, applications: Apply("SI-1")),
            Statement(S7Id, 10_000.00m, Credit(200.00m, date: Nov20, bankRef: "R1", iban: null), Debit(66.00m, date: Nov20, bankRef: "R2")));
        return kernel;
    }

    private static RecordVendorRefund VendorRefund(decimal amount, Guid? bankEntryId, DateOnly? date = null, string bankAccount = BankGl, string? currency = null, decimal? bankAmount = null, params PaymentApplication[] applications) =>
        new(Id(), VendorV, date ?? Nov20, bankAccount, amount, currency, null, applications.Length == 0 ? null : applications, bankEntryId, bankAmount);

    private static RecordCustomerRefund CustomerRefund(decimal amount, Guid? bankEntryId, params PaymentApplication[] applications) =>
        new(Id(), CustomerC, Nov20, BankGl, amount, null, null, applications.Length == 0 ? null : applications, bankEntryId);

    // --- RF40–RF43 recording with the entry --------------------------------------------------------------

    [Fact]
    public void RF40_a_vendor_refund_with_the_entry_id_posts_it_and_matches_the_money_in_entry_in_one_transaction()
    {
        // [SCENARIO] RF40
        var kernel = WithS7();
        var bank = Balance(kernel, BankGl);

        var result = Ok(kernel, P, VendorRefund(200.00m, R1, applications: Apply("PM-1")));

        Assert.Equal("PR-2", Assert.Single(result.Numbers).Value);
        Assert.Equal(new BankEntryMatched(R1, "PR-2", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        var events = result.Events.Select(e => e.Event).ToArray();
        Assert.True(Array.FindIndex(events, e => e is PaymentRecorded) < Array.FindIndex(events, e => e is BankEntryMatched), "The entry is matched after the refund is recorded.");
        Assert.Equal((BankEntryStatus.Matched, "PR-2"), (Entry(kernel, R1).Status, Entry(kernel, R1).PaymentNo));
        Assert.Equal(bank + 200.00m, Balance(kernel, BankGl));
        Assert.Equal(0m, Item(kernel, "PM-1").Remaining);
        Assert.Equal(OpenItemKinds.VendorRefund, Item(kernel, "PR-2").Item.Kind);
    }

    public static TheoryData<string, string> Rf41Cases() => new()
    {
        { "amount", BankErrors.EntryAmountMismatch },
        { "postingDate", BankErrors.EntryDateMismatch },
        { "bankAccount", BankErrors.EntryAccountMismatch },
        { "currency", BankErrors.EntryCurrencyMismatch },
        { "bankEntryId", BankErrors.EntryDirectionMismatch },
    };

    [Theory]
    [MemberData(nameof(Rf41Cases))]
    public void RF41_a_vendor_refund_that_does_not_fit_the_entry_is_refused_and_nothing_is_posted_or_drawn(string field, string code)
    {
        // [SCENARIO] RF41 (bank.md B32 for refunds): R1 is +200.00 on 20 Nov on 1020 in EUR; R2 is money out.
        var kernel = WithS7();
        Given(kernel, P, new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov1, 0.92m));
        var command = field switch
        {
            "amount" => VendorRefund(199.00m, R1),
            "postingDate" => VendorRefund(200.00m, R1, Nov21),
            "bankAccount" => VendorRefund(200.00m, R1, bankAccount: Cash),
            "currency" => VendorRefund(200.00m, R1, currency: Usd),
            _ => VendorRefund(66.00m, R2),
        };

        Refused(kernel, P, command, code, field);

        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Received)); // PR-1 of the givens only
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, R1).Status);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, R2).Status);
    }

    [Fact]
    public void RF42_a_customer_refund_matches_the_money_out_entry()
    {
        // [SCENARIO] RF42
        var kernel = WithS7();
        var bank = Balance(kernel, BankGl);

        var result = Ok(kernel, P, CustomerRefund(66.00m, R2, Apply("PR-1")));

        Assert.Equal("PM-2", Assert.Single(result.Numbers).Value);
        Assert.Equal(new BankEntryMatched(R2, "PM-2", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        Assert.Equal(BankEntryStatus.Matched, Entry(kernel, R2).Status);
        Assert.Equal(bank - 66.00m, Balance(kernel, BankGl));
        Assert.Equal(0m, Item(kernel, "PR-1").Remaining);
    }

    [Fact]
    public void RF42_a_customer_refund_cannot_record_a_money_in_entry()
    {
        var kernel = WithS7();

        Refused(kernel, P, CustomerRefund(200.00m, R1), BankErrors.EntryDirectionMismatch, "bankEntryId");

        Assert.Equal(1L, kernel.LastSequence(Company, PaymentNumberSeries.Made));
    }

    [Fact]
    public void RF43_a_matched_or_unknown_entry_cannot_record_another_refund()
    {
        // [SCENARIO] RF43
        var kernel = WithS7();
        Given(kernel, P, VendorRefund(200.00m, R1, applications: Apply("PM-1")));

        Refused(kernel, P, VendorRefund(200.00m, R1), BankErrors.EntryNotOpen, "bankEntryId");
        Refused(kernel, P, VendorRefund(200.00m, Guid.NewGuid()), BankErrors.EntryNotFound, "bankEntryId");
    }

    // --- RF44 linking, RF45 FX, RF46 reversal ---------------------------------------------------------------

    [Fact]
    public void RF44_a_recorded_vendor_refund_is_linked_to_the_money_in_entry_and_not_to_a_money_out_one()
    {
        // [SCENARIO] RF44
        var kernel = WithS7();
        Given(kernel, P, VendorRefund(200.00m, null));
        var journal = kernel.Journal.Count;

        Refused(kernel, P, new MatchBankEntryToPayment(Id(), R2, "PR-2"), BankErrors.EntryDirectionMismatch, "paymentNo");
        var result = Ok(kernel, P, new MatchBankEntryToPayment(Id(), R1, "PR-2"));

        Assert.Equal(new BankEntryMatched(R1, "PR-2", BankMatchKind.Linked), One<BankEntryMatched>(result));
        Assert.Equal(journal, kernel.Journal.Count);
    }

    [Fact]
    public void RF45_a_USD_refund_with_the_EUR_bank_amount_matches_the_EUR_credit()
    {
        // [SCENARIO] RF45 (FX22 for refunds): the vendor's over-payment PM-1 (83.57 USD open, booked 75.21) comes back as 76.00 EUR.
        var kernel = WithParties();
        Given(
            kernel,
            P,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new SetExchangeRate(Id(), Usd, Nov20, 0.95m),
            new PostPurchaseInvoice(Id(), VendorV, "INV-1116", Nov5, Nov5, [new PurchaseLine("Cloud API subscription", 1m, 1116.43m, Purchases, Localization.EE.EstonianTaxCategories.Exempt)], Currency: Usd),
            new RecordMadePayment(Id(), VendorV, Nov20, BankGl, 1200.00m, Usd, null, [Apply("PI-1")], null, 1080.00m),
            Statement("LHV-2026-11-008", 10_000.00m, Credit(76.00m, date: Nov25, bankRef: "R3", iban: null)));
        var r3 = EntryId("LHV-2026-11-008", 1);
        var bank = Balance(kernel, BankGl);

        Refused(kernel, P, VendorRefund(83.57m, r3, Nov25, currency: Usd, bankAmount: 75.99m, applications: Apply("PM-1")), BankErrors.EntryAmountMismatch, "bankAmount");
        var result = Ok(kernel, P, VendorRefund(83.57m, r3, Nov25, currency: Usd, bankAmount: 76.00m, applications: Apply("PM-1")));

        Assert.Equal(new BankEntryMatched(r3, "PR-1", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        Assert.Equal(bank + 76.00m, Balance(kernel, BankGl));
        Assert.Equal((0m, 0m), (Item(kernel, "PM-1").Remaining, Item(kernel, "PM-1").RemainingAccounting));
    }

    [Fact]
    public void RF46_reversing_a_matched_refund_opens_the_entry_again()
    {
        // [SCENARIO] RF46 (B37 for refunds)
        var kernel = WithS7();
        var refund = VendorRefund(200.00m, R1, applications: Apply("PM-1"));
        Given(kernel, P, refund, new UnapplySettlement(Id(), refund.CommandId, Nov21));

        var result = Ok(kernel, P, new ReversePayment(Id(), "PR-2", Nov21));

        Assert.Equal(new BankEntryUnmatched(R1, "PR-2", BankUnmatchReason.PaymentReversed), One<BankEntryUnmatched>(result));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, R1).Status);
    }

    // --- RF47 payment files -------------------------------------------------------------------------------

    [Fact]
    public void RF47_a_customer_refund_never_goes_in_a_payment_file_and_a_vendor_refund_is_not_a_payment_made()
    {
        // [SCENARIO] RF47
        var kernel = WithS7();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, CustomerRefund(66.00m, null, Apply("PR-1")), VendorRefund(200.00m, null, applications: Apply("PM-1")));
        var file = new Guid("6f1e0000-0000-4000-8000-0000000004f1");

        Refused(kernel, P, new CreatePaymentFile(Id(), file, Lhv, Nov20, [new PaymentFileLine("PM-2")]), BankErrors.FileNotAVendorPayment, "lines[0].paymentNo");
        Refused(kernel, P, new CreatePaymentFile(Id(), file, Lhv, Nov20, [new PaymentFileLine("PR-2")]), BankErrors.FileNotAPaymentMade, "lines[0].paymentNo");

        Assert.Null(kernel.State<PaymentFileState>(BankStreams.PaymentFile(Company, file)));
    }

    // --- RF52 the entry record's refund actions --------------------------------------------------------------

    private static string? RefundKind(RecordSnapshot? snapshot)
    {
        Assert.NotNull(snapshot);
        var view = JsonDocument.Parse(Json(snapshot.Values)).RootElement;
        return view.TryGetProperty("refundKind", out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() : null;
    }

    [Fact]
    public async Task RF52_open_entries_read_which_refund_they_can_record()
    {
        // [SCENARIO] RF52: money in can be a vendor's refund, money out a refund to a customer; cleared entries neither.
        var kernel = WithS7();

        Assert.Equal("vendor-refund", RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, R1.ToString("D"))));
        Assert.Equal("customer-refund", RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, R2.ToString("D"))));

        Given(kernel, P, VendorRefund(200.00m, R1, applications: Apply("PM-1")), Post(R2, To(OperatingExpenses)));

        Assert.Null(RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, R1.ToString("D")))); // matched
        Assert.Null(RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, R2.ToString("D")))); // posted
    }

    [Fact]
    public async Task RF52_duplicate_and_void_entries_offer_no_refund()
    {
        // [SCENARIO] RF52: a duplicate (its bank reference R1 already imported) and a void entry can never be matched, so
        // neither offers a refund, money in or out.
        var kernel = WithS7();
        Given(
            kernel,
            P,
            Statement("LHV-2026-11-011", 0m, Credit(200.00m, date: Nov20, bankRef: "R1", iban: null), Debit(5.00m, date: Nov20, bankRef: "R11")),
            Statement("LHV-2026-11-012", 0m, Credit(7.00m, date: Nov20, bankRef: "R12", iban: null), Debit(8.00m, date: Nov20, bankRef: "R13")),
            new VoidBankStatement(Id(), Lhv, "LHV-2026-11-012", "wrong file"));
        var duplicate = EntryId("LHV-2026-11-011", 1);

        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, duplicate).Status);
        Assert.Null(RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, duplicate.ToString("D"))));
        Assert.Equal("customer-refund", RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, EntryId("LHV-2026-11-011", 2).ToString("D")))); // its open neighbour
        foreach (var line in new[] { 1, 2 })
        {
            var voided = EntryId("LHV-2026-11-012", line);
            Assert.Equal(BankEntryStatus.Void, Entry(kernel, voided).Status);
            Assert.Null(RefundKind(await BankReads.ReadAsync(kernel, BankReadNames.Entry, voided.ToString("D"))));
        }
    }

    [Fact]
    public async Task RF52_a_proposed_money_in_entry_also_offers_the_vendor_refund()
    {
        // The proposal (here: rule reference, SI-2 by its reference 26) may be wrong; the person may still record a refund.
        var kernel = WithS7();
        Given(kernel, P, Si2(), Statement("LHV-2026-11-009", 0m, Credit(124.00m, reference: "26", date: Nov20, bankRef: "R9")));

        var snapshot = await BankReads.ReadAsync(kernel, BankReadNames.Entry, EntryId("LHV-2026-11-009", 1).ToString("D"));

        Assert.Equal(BankEntryListStatus.Proposed, Assert.IsType<BankEntryView>(snapshot?.Values).Status);
        Assert.Equal("vendor-refund", RefundKind(snapshot));
    }

    [Theory]
    [InlineData("payment.record-vendor-refund", "vendor-refund", "Record refund from vendor", "Registreeri hankija tagasimakse")]
    [InlineData("payment.record-customer-refund", "customer-refund", "Record refund to customer", "Registreeri tagasimakse kliendile")]
    public void RF52_the_entry_record_offers_the_refund_prefilled_from_the_entry(string command, string kind, string en, string et)
    {
        // [SCENARIO] RF52
        var record = BankReads.Record(WithParties(), BankReadNames.Entry);

        var action = Assert.Single(record.Actions, a => a.Command == command);
        Assert.Equal(("refundKind", kind), (action.WhenField, action.WhenEquals));
        Assert.Equal((en, et), (action.Labels?["en"], action.Labels?["et"]));
        Assert.Equal(
            Json(new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["amount"] = "paymentAmount", ["bankAccount"] = "glAccount", ["bankEntryId"] = "$self", ["currency"] = "currency",
                ["postingDate"] = "bookingDate", ["reference"] = "reference",
            }),
            Json(action.Prefill.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value)));
        Assert.Equal(10, record.Actions.Count); // bank-web BW34's 8 and the two refunds
    }

    // --- RF48 the control-account refusal suggests the command of the entry's sign ------------------------------

    [Theory]
    [InlineData(1, Payables, "payment.record-vendor-refund")]
    [InlineData(2, Receivables, "payment.record-customer-refund")]
    [InlineData(1, Receivables, "payment.record-received")]
    [InlineData(2, Payables, "payment.record-made")]
    public void RF48_posting_an_entry_to_a_control_account_suggests_the_payment_command_of_the_entrys_sign(int line, string account, string suggestion)
    {
        // [SCENARIO] RF48 (amends bank-web BW10): R1 is money in, R2 money out. Money in on payables is a vendor's refund,
        // money out on receivables a refund to a customer.
        var kernel = WithS7();

        var error = Refused(kernel, P, Post(EntryId(S7Id, line), To(account)), BankErrors.EntryControlAccount, "lines[0].account");

        Assert.Equal(account, error.Args!["account"]);
        Assert.Equal(suggestion, error.Suggestion?.Command);
    }

    // --- RF60 a credit note whose invoice is not in New Day ---------------------------------------------------

    [Fact]
    public void RF60_a_vendors_refund_for_a_credit_note_of_an_invoice_not_in_New_Day_is_posted_from_the_entry()
    {
        // [SCENARIO] RF60 (bank-web BW79a for reverse charge): the money in reduces the expense and the self-assessed VAT;
        // the entry is cleared and names the vendor and the credit note; V's payables do not move.
        var kernel = WithParties();
        Given(kernel, P, Statement("LHV-2026-11-010", 0m, Credit(25.00m, date: Nov20, bankRef: "R4", iban: null)));
        var r4 = EntryId("LHV-2026-11-010", 1);
        const string creditNote = "ABCD1234-0012-CN-01";

        var result = Ok(kernel, P, new PostBankEntryToAccount(Id(), r4, [To(OperatingExpenses, tax: Localization.EE.EstonianTaxCategories.ReverseChargePurchase)], VendorId: VendorV, VendorDocumentNo: creditNote));

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(
            new[] { (BankGl, 25.00m), (OperatingExpenses, -25.00m), (Localization.EE.EstonianAccounts.VatDeductible, -6.00m), (Localization.EE.EstonianAccounts.ReverseChargeVatPayable, 6.00m) },
            entry.Lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        Assert.All(entry.Lines, l => Assert.Null(l.Party));
        var posted = One<BankEntryPostedToAccount>(result);
        Assert.Equal((V, (Guid?)VendorV, creditNote), (posted.Party, posted.VendorId, posted.VendorDocumentNo));
        Assert.Equal(BankEntryStatus.Posted, Entry(kernel, r4).Status);
        Assert.Equal(0m, kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == Payables && l.Party == V).Sum(l => l.Amount.Amount));
    }
}
