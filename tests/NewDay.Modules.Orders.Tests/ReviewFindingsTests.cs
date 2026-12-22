using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The review findings on PR #464 (orders O1), with the decisions logged on #194: B1 (reversing a capped opening
/// receipt), B2 (OR75 with Payments' automatic settlement), B3 (a reversed credit memo that re-matches at a different C,
/// then a second credit), M1 (a credit memo never moves more out of stock than the invoice's share), M2 (closing a
/// draft order), and the minor findings (one invoice's lines share the units on hand, a blocked price-difference
/// account, the EE pack's order setup guard on 2110).
/// </summary>
public sealed class ReviewFindingsTests
{
    private static OpenItemState OpenItem(InMemoryKernel kernel, string documentNo)
    {
        var state = kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo));
        Assert.NotNull(state);
        return state;
    }

    // --- B1: reversing an opening receipt whose value was capped by average cost ---------------------------------------

    private const string Spares = "SPARES";
    private const string SparesGrni = "2120";
    private const string SparesSni = "1550";
    private const string SparesInventory = "1540";

    /// <summary>
    /// SPARES with GRNI 2120 and inventory 1540, created allowing direct posting; a migration journal on 1 Nov puts the
    /// legacy 100.00 on both; then both turn to no direct posting (the OR4/OR40 pattern, for 10 units at 10.00).
    /// </summary>
    private static Command[] LegacySpares() =>
    [
        new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
        new CreateAccount(Id(), SparesGrni, "Spare parts received not invoiced", AccountCategory.Liability, DirectPosting: true),
        new CreateAccount(Id(), SparesSni, "Spare parts shipped not invoiced", AccountCategory.Asset, DirectPosting: false),
        new CreateAccount(Id(), SparesInventory, "Spare parts stock", AccountCategory.Asset, DirectPosting: true),
        new PostJournal(Id(), Nov(1), "Migration", [new JournalLineInput(SparesInventory, 100.00m), new JournalLineInput(SparesGrni, -100.00m)]),
        new UpdateAccount(Id(), SparesGrni, DirectPosting: false),
        new UpdateAccount(Id(), SparesInventory, DirectPosting: false),
        new SetInventoryPostingSetup(Id(), Spares, SparesInventory, Adjustment),
        Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference),
        Item("X", "Spare part X", "PCS", group: Spares),
    ];

    [Fact]
    public void B1_reversing_a_capped_opening_receipt_offsets_at_the_receipt_value_and_sends_the_cap_to_the_adjustment_account()
    {
        // Opening GR-1: X 10 at 10.00 (V 100.00); GR-2: X 10 at 5.00; issue 10 at the average 7.50, so X/SHOP holds
        // 10 at 75.00 and the opening receipt's stock can leave only at 75.00 (the cap).
        var kernel = NewKernel([
            .. LegacySpares(),
            CreatePo(V1, Nov(1), Shop, PoLine("X", 10m, 10.00m), PoLine("X", 10m, 5.00m)),
            Issue("PO-1"),
            new PostPurchaseReceipt(Id(), "PO-1", Nov(1), [RcLine(1, 10m)], Opening: true),
            Receive("PO-1", Nov(2), RcLine(2, 10m)),
            StockIssue(Nov(3), Shop, IssueLine("X", 10m))]);
        Assert.Equal((10m, 75.00m), Position(kernel, "X", Shop));

        var result = Run(kernel, ReverseReceipt("GR-1", Nov(4)));

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(("GR-1", Nov(4)), (entry.DocumentNo, entry.PostingDate));
        Assert.Equal(0m, entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));

        // The stock leaves at the cap; the unreferenced inventory and GRNI offsets use the receipt value V = 100.00, as
        // the opening receipt did; the referenced GRNI is debited V; the cap (25.00) goes to the adjustment account.
        AssertLines(
            entry,
            L(SparesInventory, -75.00m, "X", Shop),
            L(SparesInventory, 100.00m),
            L(SparesGrni, 100.00m),
            L(SparesGrni, -100.00m),
            L(Adjustment, -25.00m));
        var referenced = Assert.Single(entry.Lines, l => l.Account == SparesGrni && l.Amount.Amount == 100.00m);
        Assert.Equal(Party(V1), referenced.Party);
        var unreferenced = Assert.Single(entry.Lines, l => l.Account == SparesGrni && l.Amount.Amount == -100.00m);
        Assert.NotEqual(Party(V1), unreferenced.Party);
        Assert.Null(Assert.Single(entry.Lines, l => l.Account == SparesInventory && l.Amount.Amount == 100.00m).Stock);

        // The legacy balances are back where the migration left them; V1's GRNI is GR-2's 50.00 only.
        Assert.Equal((0m, 0.00m), Position(kernel, "X", Shop));
        Assert.Equal(0.00m, PrimaryLines(kernel).Where(l => l.Account == SparesInventory && l.Stock == new StockRef("X", Shop)).Sum(l => l.Amount.Amount));
        Assert.Equal(-50.00m, Balance(kernel, SparesGrni, Party(V1)));
        Assert.Equal(-100.00m, PrimaryLines(kernel).Where(l => l.Account == SparesGrni && l.Party != Party(V1)).Sum(l => l.Amount.Amount));
        Assert.Equal(100.00m, PrimaryLines(kernel).Where(l => l.Account == SparesInventory && l.Stock is null).Sum(l => l.Amount.Amount));
        LedgerAssert.Balanced(kernel);
    }

    // --- B2: OR75 with Payments loaded ---------------------------------------------------------------------------------

    /// <summary>
    /// The shared test modules, which load Payments' purchase side (<see cref="PurchasePaymentsModule"/>) as the shipped
    /// distribution does: purchase invoices and credit memos open items, and a credit memo applies itself to its invoice.
    /// </summary>
    private static InMemoryKernel PaymentsKernel(params Command[] more)
    {
        Assert.Contains(TestModules(), m => m is PurchasePaymentsModule);
        return NewKernel(more);
    }

    [Fact]
    public void B2_OR75_reversing_the_credit_memo_undoes_its_automatic_settlement_with_the_invoice_in_the_same_commit()
    {
        var kernel = PaymentsKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10))]);

        // PC-1 applied itself to PI-1 when it was posted: both items closed by one settlement.
        var settlement = Assert.Single(OpenItem(kernel, "PI-1").Settlements);
        Assert.Null(settlement.UnappliedOn);
        Assert.Equal((0m, 0m), (OpenItem(kernel, "PI-1").Remaining, OpenItem(kernel, "PC-1").Remaining));

        var result = Run(kernel, ReverseCreditMemo("PC-1", Nov(11)));

        // The same commit unapplies that settlement, gives PI-1 back its 96.72 and reverses PC-1's item.
        var unapplied = Assert.IsType<SettlementUnapplied>(Assert.Single(result.Events, e => e.Event is SettlementUnapplied).Event);
        Assert.Equal((settlement.SettlementId, Nov(11)), (unapplied.SettlementId, unapplied.PostingDate));
        Assert.Equal(Nov(11), kernel.State<SettlementState>(PaymentStreams.Settlement(Company, settlement.SettlementId))!.UnappliedOn);
        Assert.Equal((-96.72m, -96.72m), (OpenItem(kernel, "PI-1").Remaining, OpenItem(kernel, "PI-1").RemainingAccounting));
        Assert.Equal(Nov(11), OpenItem(kernel, "PC-1").ReversedOn);
        Assert.Equal(0m, OpenItem(kernel, "PC-1").Remaining);
        Assert.Equal(-96.72m, Balance(kernel, Payables, Party(V1)));

        // OR75 itself still holds: the matching is back.
        Assert.Single(Emitted<PurchaseReceiptInvoiced>(result));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void B2_a_credit_memo_with_any_other_settlement_is_still_refused_open_item_applied()
    {
        // PI-1 (96.72) is paid 50.00, so PC-1 applies itself to PI-1's 46.72 only; its other 50.00 is then applied to PI-2.
        var kernel = PaymentsKernel([
            .. GPr(),
            Or50(),
            new RecordMadePayment(Id(), V1, Nov(6), EstonianAccounts.Bank, 50.00m, Applications: [new PaymentApplication("PI-1", 50.00m)]),
            CreditMemo("PI-1", Nov(10)),
            Invoice(V1, "B-1", Nov(10), Unmatched("Services", 1m, 100.00m, OtherExpense)),
            new ApplyCreditMemo(Id(), "PC-1", Nov(10), [new PaymentApplication("PI-2")])]);
        Assert.Equal(0m, OpenItem(kernel, "PC-1").Remaining);

        var error = Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), "open-item.applied");

        Assert.Equal("creditMemoNo", error.Field);
        Assert.Equal("settlement.unapply", error.Suggestion?.Command);
    }

    [Fact]
    public void B2_a_settlement_applied_by_hand_is_not_undone_by_the_reversal_it_is_refused_open_item_applied()
    {
        // PI-1 is fully paid, so posting PC-1 makes no automatic settlement. The payment is then unapplied and the user
        // applies PC-1 to PI-1 by hand, on PC-1's own date. Only the settlement made when PC-1 was posted may be undone
        // by the reversal; this one is the user's, so SCM35 holds: unapply it first.
        var payment = new RecordMadePayment(Id(), V1, Nov(6), EstonianAccounts.Bank, 96.72m, Applications: [new PaymentApplication("PI-1")]);
        var kernel = PaymentsKernel([.. GPr(), Or50(), payment, CreditMemo("PI-1", Nov(10))]);
        Assert.Equal(0m, OpenItem(kernel, "PI-1").Remaining);
        Assert.Empty(OpenItem(kernel, "PC-1").Settlements);

        Run(kernel, new UnapplySettlement(Id(), payment.CommandId, Nov(10)));
        var byHand = new ApplyCreditMemo(Id(), "PC-1", Nov(10), [new PaymentApplication("PI-1")]);
        Run(kernel, byHand);
        Assert.Equal((0m, 0m), (OpenItem(kernel, "PI-1").Remaining, OpenItem(kernel, "PC-1").Remaining));

        var error = Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), "open-item.applied");

        Assert.Equal("creditMemoNo", error.Field);
        Assert.Equal("settlement.unapply", error.Suggestion?.Command);
        Assert.Null(kernel.State<SettlementState>(PaymentStreams.Settlement(Company, byHand.CommandId))!.UnappliedOn);
    }

    // --- B3: a C correction, then a second credit -------------------------------------------------------------------

    [Fact]
    public void B3_GRNI_equals_receipts_not_invoiced_through_a_C_correction_and_a_second_credit_and_ends_at_zero()
    {
        // Receipt line Q 3, V 10.00 (W 3 × 3.333333 at SHOP).
        var kernel = NewKernel(CreatePo(V1, Nov(1), Shop, PoLine(W, 3m, 3.333333m)), Issue("PO-1"), Receive("PO-1", Nov(2), RcLine(1, 3m)));
        void Step(Command command, decimal grni)
        {
            Run(kernel, command);
            OrdersPropertyTests.AllInvariants(kernel);
            Assert.True(grni == Balance(kernel, Grni), $"After {ContractNameAttribute.Of(command.GetType())}: GRNI {Balance(kernel, Grni)}, expected {grni}.");
            Assert.Equal(-grni, Sync(NotInvoiced(kernel)).Sum(r => r.Value));
        }

        Assert.Equal(-10.00m, Balance(kernel, Grni));
        Step(Invoice(V1, "B3-1", Nov(5), Matched("GR-1", 1, 1m, 3.333333m)), -6.67m);   // 1. PI-1 clears round(10.00 / 3) = 3.33
        Step(Invoice(V1, "B3-2", Nov(6), Matched("GR-1", 1, 1m, 3.333333m)), -3.33m);   // 2. PI-2 clears round(6.67 / 2) = 3.34
        Step(CreditMemo("PI-2", Nov(7)), -6.67m);                                        // 3. PC-1 gives back PI-2's 3.34
        Step(Invoice(V1, "B3-3", Nov(8), Matched("GR-1", 1, 1m, 3.333333m)), -3.33m);   // 4. PI-3 clears round(6.67 / 2) = 3.34

        // 5. Reversing PC-1 matches PI-2 again, now for the last unit: it clears exactly the 3.33 left, not PI-2's
        //    original 3.34. GRNI goes to exactly 0.00 (a C correction of −0.01).
        var reversal = Run(kernel, ReverseCreditMemo("PC-1", Nov(9)));
        OrdersPropertyTests.AllInvariants(kernel);
        Assert.Equal(3.33m, Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(reversal)).Lines).Cleared);
        Assert.Equal(0.00m, Balance(kernel, Grni));

        Step(CreditMemo("PI-2", Nov(10)), -3.33m);                                       // 6. PC-2 gives back the corrected 3.33
        Step(CreditMemo("PI-1", Nov(11)), -6.66m);                                       //    PC-3 gives back 3.33
        Step(CreditMemo("PI-3", Nov(12)), -10.00m);                                      //    PC-4 gives back 3.34: V again
        Step(ReverseReceipt("GR-1", Nov(13)), 0.00m);                                    // 7. the receipt's GRNI is gone

        Assert.Equal(0.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, Grni, Party(V1)));
        LedgerAssert.Balanced(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    private static readonly decimal[] OddPrices = [3.333333m, 1.01m, 0.125m, 2.857143m, 12.50m, 0.07m];
    private static readonly decimal[] Factors = [1m, 1.1m, 0.9m, 1.333333m, 0.5m];

    [Fact]
    public void B3_property_a_reversed_credit_memo_with_a_C_correction_then_a_second_credit_keeps_GRNI_exact()
    {
        // The generator builds the B3 shape at random: a receipt line of Q at an odd price, PI-1 takes a, PI-2 takes b,
        // PC-1 credits PI-2, PI-3 takes c, PC-1 is reversed (re-matching b of what is left, so its C often differs from
        // PI-2's original: a C correction), then PI-2, PI-1 and PI-3 are credited and the receipt reversed. Every
        // invariant holds after every step; GRNI ends at zero. The generator must reach a nonzero correction.
        var corrections = 0;
        Gen.Select(Gen.Int[3, 7], Gen.Int[0, OddPrices.Length - 1], Gen.Int[0, Factors.Length - 1], Gen.Int[0, 99], Gen.Int[0, 99], Gen.Int[0, 99]).Sample(
            sample =>
            {
                var (q, priceIndex, factorIndex, ra, rb, rc) = sample;
                var price = OddPrices[priceIndex];
                var invoicePrice = Math.Round(price * Factors[factorIndex], 6, MidpointRounding.AwayFromZero);
                var a = 1 + (ra % (q - 2));
                var b = 1 + (rb % (q - a - 1));
                var c = 1 + (rc % (q - a));
                var kernel = NewKernel(CreatePo(V1, Nov(1), Shop, PoLine(W, q, price)), Issue("PO-1"), Receive("PO-1", Nov(2), RcLine(1, q)));
                var day = 3;
                void Ok(Command command)
                {
                    Run(kernel, command);
                    OrdersPropertyTests.AllInvariants(kernel);
                }

                Ok(Invoice(V1, "P-1", Nov(day++), Matched("GR-1", 1, a, invoicePrice)));
                var pi2 = Run(kernel, Invoice(V1, "P-2", Nov(day++), Matched("GR-1", 1, b, invoicePrice)));
                OrdersPropertyTests.AllInvariants(kernel);
                var original = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(pi2)).Lines).Cleared;
                Ok(CreditMemo("PI-2", Nov(day++)));
                Ok(Invoice(V1, "P-3", Nov(day++), Matched("GR-1", 1, c, invoicePrice)));

                var reverse = kernel.Execute(TestContexts.Default, CommandPlan.Of(ReverseCreditMemo("PC-1", Nov(day++))));
                OrdersPropertyTests.AllInvariants(kernel);
                var memos = new List<string> { "PI-1", "PI-3" };
                if (b <= q - a - c)
                {
                    Assert.True(reverse.Committed, Json(reverse.Errors));
                    if (Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(reverse)).Lines).Cleared != original)
                    {
                        corrections++;
                    }

                    memos.Insert(0, "PI-2");
                }
                else
                {
                    Assert.False(reverse.Committed);
                    Assert.Contains(reverse.Errors, e => e.Code == "purchase.receipt-over-invoiced");
                }

                foreach (var invoice in memos)
                {
                    Ok(CreditMemo(invoice, Nov(day++)));
                }

                Assert.Equal(-ModelValue(kernel), Balance(kernel, Grni));
                Ok(ReverseReceipt("GR-1", Nov(day)));
                Assert.Equal(0.00m, Balance(kernel, Grni));
                LedgerAssert.Balanced(kernel);
            },
            iter: 40,
            threads: 1,
            print: sample => Print(sample));

        Assert.True(corrections > 0, "The generator never produced a nonzero C correction; widen it.");
    }

    private static decimal ModelValue(InMemoryKernel kernel) => OrdersModel.From(kernel.Log.Select(e => e.Event)).NotInvoiced();

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    // --- M1: a credit memo never moves more out of stock than the invoice's share ---------------------------------------

    [Fact]
    public void M1_after_OR59_and_new_stock_the_credit_memo_moves_no_value_out_of_stock()
    {
        // OR59: everything issued, so PI-1's share is 0 and its whole 10.00 stays on 4020. Then 10 new units arrive.
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Shop, PoLine(W, 10m, 10.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(2), RcLine(1, 10m)),
            StockIssue(Nov(3), Shop, IssueLine(W, 10m)),
            Invoice(V1, "A-80", Nov(5), Matched("GR-1", 1, 10m, 11.00m)),
            CreatePo(V1, Nov(6), Shop, PoLine(W, 10m, 10.00m)),
            Issue("PO-2"),
            Receive("PO-2", Nov(7), RcLine(1, 10m)));
        Assert.Equal(10.00m, Balance(kernel, PriceDifference));
        Assert.Equal((10m, 100.00m), Position(kernel, W, Shop));
        var version = StockVersion(kernel, W, Shop);

        var result = Run(kernel, CreditMemo("PI-1", Nov(10)));

        // The credit's share is bounded by the invoice's share (0) with the same sign: nothing leaves stock.
        Assert.Equal(0.00m, Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiceCredited>(result)).Lines).Share);
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Equal(version, StockVersion(kernel, W, Shop));
        Assert.Equal((10m, 100.00m), Position(kernel, W, Shop));
        Assert.Equal(100.00m, StockBalance(kernel, W, Shop));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        Assert.Equal(-200.00m, Balance(kernel, Grni));
        OrdersPropertyTests.AllInvariants(kernel);
    }

    // --- M2: closing a draft order ---------------------------------------------------------------------------------

    [Fact]
    public void M2_closing_a_draft_order_is_refused_not_issued_suggesting_cancel()
    {
        var kernel = NewKernel(Or10());

        var error = Error(Refuse(kernel, new ClosePurchaseOrder(Id(), "PO-1")), "purchase.order-not-issued", "orderNo");

        Assert.Equal("purchase.cancel-order", error.Suggestion?.Command);
        Assert.Equal(PurchaseOrderStatus.Draft, ModelStatus(kernel, "PO-1"));
    }

    private static PurchaseOrderStatus ModelStatus(InMemoryKernel kernel, string no) =>
        OrdersModel.From(kernel.Log.Select(e => e.Event)).Orders[no].Status;

    // --- minor findings ------------------------------------------------------------------------------------------------

    [Fact]
    public void Minor_two_matched_lines_of_one_invoice_on_the_same_stock_capitalise_the_difference_for_at_most_the_units_on_hand()
    {
        // GR-1: W 3 + W 3 at SHOP, 10.00 each (60.00); 2 issued, so 4 on hand at 40.00. One invoice matches both lines,
        // q 3 each at 11.00: D 3.00 per line, 1.00 per unit. Only 4 units are on hand, so at most 4.00 reaches stock.
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Shop, PoLine(W, 3m, 10.00m), PoLine(W, 3m, 10.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(2), RcLine(1, 3m), RcLine(2, 3m)),
            StockIssue(Nov(3), Shop, IssueLine(W, 2m)));
        Assert.Equal((4m, 40.00m), Position(kernel, W, Shop));

        var result = Run(kernel, Invoice(V1, "A-81", Nov(5), Matched("GR-1", 1, 3m, 11.00m), Matched("GR-1", 2, 3m, 11.00m)));

        var lines = Emitted<PurchaseReceiptInvoiced>(result).SelectMany(e => e.Lines).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(6.00m, lines.Sum(l => l.Difference));
        Assert.Equal(4.00m, lines.Sum(l => l.Share));
        Assert.Equal((4m, 44.00m), Position(kernel, W, Shop));
        Assert.Equal(44.00m, StockBalance(kernel, W, Shop));
        Assert.Equal(2.00m, Balance(kernel, PriceDifference));
        OrdersPropertyTests.AllInvariants(kernel);
    }

    [Fact]
    public void Minor_a_matched_line_whose_price_difference_account_is_blocked_is_refused_on_its_receipt()
    {
        var kernel = NewKernel([.. GPr(), new UpdateAccount(Id(), PriceDifference, Blocked: true)]);

        var result = Refuse(kernel, Invoice(V1, "A-77", Nov(5), Unmatched("Freight", 1m, 15.00m, OtherExpense), Matched("GR-1", 1, 6m, 13.00m)));

        var error = Error(result, "account.blocked", "lines[1].receiptNo");
        Assert.Equal(PriceDifference, Arg(error, "account"));
    }

    public static TheoryData<string, string, AccountCategory, bool> Existing2110 => new()
    {
        { "as the pack makes it", GrniName, AccountCategory.Liability, true },
        { "another name", "Muud lühiajalised kohustised", AccountCategory.Liability, false },
        { "another category", GrniName, AccountCategory.Expense, false },
    };

    [Theory]
    [MemberData(nameof(Existing2110))]
    public void Minor_EE_pack_13_skips_the_GOODS_order_setup_when_an_existing_2110_is_not_as_the_pack_makes_it(string @case, string name, AccountCategory category, bool setUp)
    {
        _ = @case;
        var kernel = EmptyKernel();
        Run(kernel, NewCompany());
        Run(kernel, new CreateAccount(Id(), Grni, name, category, DirectPosting: false));

        Run(kernel, ApplyPack());

        var setup = kernel.State<OrderPostingSetupState>(OrderStreams.PostingSetup(Company, Goods));
        if (setUp)
        {
            Assert.NotNull(setup);
            Assert.Equal(Grni, setup.GrniAccount);
        }
        else
        {
            Assert.Null(setup);
        }

        // Whatever the guard decides, the company's own 2110 is left as it was.
        var account = kernel.State<AccountState>(FinanceStreams.Account(Company, Grni));
        Assert.NotNull(account);
        Assert.Equal((name, category), (account.Name, account.Category));
    }
}
