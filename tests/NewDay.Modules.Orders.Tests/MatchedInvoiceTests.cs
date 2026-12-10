using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §4 Purchase invoices matched to receipts (O1): OR50–OR64. G-PR is G-PO, OR30 and OR31: W/MAIN
/// 10 / 125.00, W/SHOP 4 / 40.00, GRNI −165.00.
/// <para>
/// The spec gives the Purchasing entry and the contributor's entry separately. Where both are dated the invoice's date, it
/// also says a price-difference line netting to zero is left out, so the tests compare the net per account and stock
/// reference of all entries of the document on a date (<see cref="OrdersTestData.Net"/>), plus every entry balancing.
/// </para>
/// </summary>
public sealed class MatchedInvoiceTests
{
    private static StreamId Pr(string no) => OrderStreams.PurchaseReceipt(Company, no);

    private static void EveryEntryBalances(InMemoryKernel kernel, string documentNo) =>
        Assert.All(Entries(kernel, documentNo), e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));

    // --- OR50 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR50_a_matched_invoice_clears_GRNI_at_the_receipt_value_and_moves_the_price_difference_to_stock_on_hand()
    {
        var result = Given(GPr()).When(Or50());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("PI-1", No(result.Executed));

        // Purchasing: amount 78.00, VAT 18.72, total 96.72; the posted line records the match.
        var invoice = Assert.Single(Emitted<PurchaseInvoicePosted>(result.Executed));
        Assert.Equal((78.00m, 18.72m, 96.72m), (invoice.Net, invoice.Tax, invoice.Total));
        var posted = Assert.Single(invoice.Lines);
        Assert.NotNull(posted.Receipt);
        Assert.Equal(("GR-1", 1, 6m, 75.00m, 3.00m), (posted.Receipt.ReceiptNo, posted.Receipt.LineNo, posted.Receipt.Quantity, posted.Receipt.Cleared, posted.Receipt.Difference));

        // Entries of PI-1 on 5 Nov: payables, GRNI cleared C, VAT, and the price difference on stock; 4020 nets to 0.
        AssertNet(kernel, "PI-1", Nov(5), L(Payables, -96.72m), L(Grni, 75.00m), L(VatDeductible, 18.72m), L(InventoryAccount, 3.00m, W, Main));
        EveryEntryBalances(kernel, "PI-1");
        var lines = Entries(kernel, "PI-1").SelectMany(e => e.Entry.Lines).ToArray();
        Assert.Equal(Party(V1), Assert.Single(lines, l => l.Account == Grni).Party);
        Assert.All(lines.Where(l => l.Account == PriceDifference), l => Assert.Equal(Party(V1), l.Party));

        // The contributor: purchase.receipt-invoiced in GR-1.
        var invoiced = Assert.IsType<PurchaseReceiptInvoiced>(Assert.Single(result.Executed.Events, e => e.Stream == Pr("GR-1")).Event);
        Assert.Equal(("GR-1", "PI-1"), (invoiced.ReceiptNo, invoiced.InvoiceNo));
        var il = Assert.Single(invoiced.Lines);
        Assert.Equal((1, 6m, 75.00m, 78.00m, 3.00m, 3.00m), (il.LineNo, il.Quantity, il.Cleared, il.Amount, il.Difference, il.Share));

        // The price-difference movement: W/MAIN version 3, quantity 0, +3.00, revalue of version 1 line 1, party V1.
        var movement = Assert.IsType<StockMovementPosted>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Stock(Company, W, Main)).Event);
        Assert.Equal(("PI-1", StockMovementKind.PriceDifference, Nov(5), 3L), (movement.DocumentNo, movement.Kind, movement.PostingDate, movement.Version));
        var line = Assert.Single(Movement(kernel, W, Main, 3)!.Lines);
        Assert.Equal((0m, 3.00m, StockValuation.Revalue), (line.Quantity, line.Value, line.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 1, 1), line.Paired);
        Assert.Equal(Party(V1), line.Party);

        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        Assert.Equal(128.00m, StockBalance(kernel, W, Main));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        Assert.Equal((4m, 40.00m), Position(kernel, W, Shop));

        var receipt = await ReceiptView(kernel, "GR-1");
        var rl = Assert.Single(receipt.Lines);
        Assert.Equal((0m, 0.00m), (rl.NotInvoicedQuantity, rl.NotInvoicedValue));
        Assert.Equal(new[] { "PI-1" }, rl.Invoices);
        Assert.Equal(6m, Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced);
    }

    // --- OR51 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR51_no_difference_means_no_price_difference_line_and_no_movement()
    {
        var kernel = NewKernel(GPr());
        var shopVersion = StockVersion(kernel, W, Shop);

        var result = Run(kernel, Invoice(V1, "A-78", Nov(5), Matched("GR-2", 2, 4m, 10.00m)));

        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.DoesNotContain(result.JournalEntries.SelectMany(e => e.Lines), l => l.Account == PriceDifference);
        Assert.Equal(shopVersion, StockVersion(kernel, W, Shop));
        var invoiced = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(result)).Lines);
        Assert.Equal((40.00m, 0.00m, 0.00m), (invoiced.Cleared, invoiced.Difference, invoiced.Share));
        var line = Assert.Single((await ReceiptView(kernel, "GR-2")).Lines, l => l.LineNo == 2);
        Assert.Equal(0m, line.NotInvoicedQuantity);
    }

    // --- OR52 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR52_partial_takes_never_strand_a_cent_and_the_last_take_clears_exactly_the_rest()
    {
        var kernel = NewKernel(CreatePo(V1, Nov(1), Shop, PoLine(W, 3m, 3.333333m)), Issue("PO-1"), Receive("PO-1", Nov(3), RcLine(1, 3m)));
        Assert.Equal(10.00m, StockBalance(kernel, W, Shop));

        var cleared = new List<decimal>();
        var differences = new List<decimal>();
        for (var i = 0; i < 3; i++)
        {
            var result = Run(kernel, Invoice(V1, $"T-{i}", Nov(5), Matched("GR-1", 1, 1m, 3.333333m)));
            var line = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(result)).Lines);
            Assert.Equal(3.33m, line.Amount);
            cleared.Add(line.Cleared);
            differences.Add(line.Difference);
        }

        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, cleared);
        Assert.Equal(new[] { 0.00m, -0.01m, 0.00m }, differences);

        // The second invoice's −0.01 goes to stock (Q 3, q 1): 1500 −0.01 against 4020 +0.01.
        AssertNet(kernel, "PI-2", Nov(5), L(Payables, -4.13m), L(Grni, 3.34m), L(VatDeductible, 0.80m), L(InventoryAccount, -0.01m, W, Shop));
        Assert.Equal(0.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        Assert.Equal((3m, 9.99m), Position(kernel, W, Shop));
        Assert.Equal(9.99m, StockBalance(kernel, W, Shop));
    }

    // --- OR53 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR53_a_line_cannot_invoice_more_than_is_not_yet_invoiced_and_lines_of_one_invoice_add_up()
    {
        var kernel = NewKernel(GPr());

        var over = Error(Refuse(kernel, Invoice(V1, "X-1", Nov(5), Matched("GR-2", 1, 5m, 12.50m))), "purchase.receipt-over-invoiced", "lines[0].quantity");
        Assert.Equal((4m, 5m), (NumberArg(over, "notInvoiced"), NumberArg(over, "requested")));

        var added = Error(Refuse(kernel, Invoice(V1, "X-2", Nov(5), Matched("GR-2", 1, 3m, 12.50m), Matched("GR-2", 1, 2m, 12.50m))), "purchase.receipt-over-invoiced", "lines[1].quantity");
        Assert.Equal((1m, 2m), (NumberArg(added, "notInvoiced"), NumberArg(added, "requested")));

        // Exactly what is left is allowed, in two lines.
        Run(kernel, Invoice(V1, "X-3", Nov(5), Matched("GR-2", 1, 3m, 12.50m), Matched("GR-2", 1, 1m, 12.50m)));
        Assert.Equal(-115.00m, Balance(kernel, Grni));
    }

    // --- OR54 ---------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Or54Cases() => new()
    {
        { "receipt-99", "purchase.receipt-not-found", "lines[0].receiptNo" },
        { "line-7", "purchase.receipt-line-not-found", "lines[0].receiptLineNo" },
        { "other-vendor", "purchase.receipt-vendor-mismatch", "lines[0].receiptNo" },
        { "other-currency", "purchase.receipt-currency-mismatch", "lines[0].receiptNo" },
        { "matched-with-account", "purchase.receipt-line-account", "lines[0].account" },
        { "unmatched-without-account", "purchase-invoice.account-required", "lines[0].account" },
    };

    [Theory]
    [MemberData(nameof(Or54Cases))]
    public void OR54_the_slot_checks_each_matched_line(string @case, string code, string field)
    {
        var kernel = NewKernel([.. GPr(), UsdOrder(), Issue("PO-2"), Receive("PO-2", Nov(10), RcLine(1, 10m))]);
        var command = @case switch
        {
            "receipt-99" => Invoice(V1, "E-1", Nov(20), Matched("GR-99", 1, 1m, 1m)),
            "line-7" => Invoice(V1, "E-1", Nov(20), Matched("GR-1", 7, 1m, 1m)),
            "other-vendor" => Invoice(V2, "E-1", Nov(20), Matched("GR-1", 1, 1m, 1m)),
            "other-currency" => InvoiceIn(Usd, V1, "E-1", Nov(20), Matched("GR-1", 1, 1m, 1m)),
            "matched-with-account" => Invoice(V1, "E-1", Nov(20), new PurchaseLine("Widget", 1m, 1m, Adjustment, ReceiptNo: "GR-1", ReceiptLineNo: 1)),
            _ => Invoice(V1, "E-1", Nov(20), new PurchaseLine("Freight", 1m, 15m, Account: null, TaxCategory: EstonianTaxCategories.Standard)),
        };

        var error = Error(Refuse(kernel, command), code, field);

        if (code == "purchase.receipt-vendor-mismatch")
        {
            Assert.Contains(Arg(error, "vendor"), new[] { V1.ToString("D"), V1Name });
        }

        if (code == "purchase.receipt-currency-mismatch")
        {
            Assert.Equal("EUR", Arg(error, "currency"));
        }
    }

    [Fact]
    public void OR54_a_USD_receipt_matched_by_a_EUR_invoice_names_USD()
    {
        var kernel = NewKernel(UsdOrder(), Issue("PO-1"), Receive("PO-1", Nov(10), RcLine(1, 10m)));
        var error = Error(Refuse(kernel, Invoice(V2, "E-2", Nov(20), Matched("GR-1", 1, 10m, 3.00m))), "purchase.receipt-currency-mismatch", "lines[0].receiptNo");
        Assert.Equal(Usd, Arg(error, "currency"));
    }

    // --- OR55 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR55_a_reversed_receipt_cannot_be_invoiced()
    {
        var kernel = NewKernel([.. GPr(), ReverseReceipt("GR-1", Nov(5))]);
        Error(Refuse(kernel, Or50()), "purchase.receipt-reversed", "lines[0].receiptNo");
    }

    // --- OR56 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR56_an_unmatched_freight_line_posts_as_today_and_is_not_inventory_cost()
    {
        var kernel = NewKernel(GPr());

        var result = Run(kernel, Invoice(V1, "A-79", Nov(5), Matched("GR-1", 1, 6m, 12.50m), Unmatched("Freight", 1m, 15.00m, OtherExpense)));

        Assert.Empty(Emitted<StockMovementPosted>(result));
        AssertNet(kernel, "PI-1", Nov(5), L(Payables, -111.60m), L(Grni, 75.00m), L(OtherExpense, 15.00m), L(VatDeductible, 21.60m));
        Assert.DoesNotContain(Entries(kernel, "PI-1").SelectMany(e => e.Entry.Lines), l => l.Account == PriceDifference);
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        var unmatched = Assert.Single(Assert.Single(Emitted<PurchaseInvoicePosted>(result)).Lines, l => l.Description == "Freight");
        Assert.Null(unmatched.Receipt);
    }

    // --- OR57 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR57_a_matched_line_takes_the_items_product_group_and_its_tax_default()
    {
        var kernel = NewKernel(GPr());
        var result = Run(kernel, Or50());

        var invoice = Assert.Single(Emitted<PurchaseInvoicePosted>(result));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((Goods, EstonianTaxCategories.Standard, 24m), (line.ProductGroup, line.TaxCategory, line.TaxRate));
        Assert.Equal(invoice.VatDate, line.TaxDate);
    }

    // --- OR58, OR59 ---------------------------------------------------------------------------------------------------

    private static Command[] Po5(decimal issued) =>
    [
        CreatePo(V1, Nov(1), Shop, PoLine(W, 10m, 10.00m)),
        Issue("PO-1"),
        Receive("PO-1", Nov(2), RcLine(1, 10m)),
        StockIssue(Nov(3), Shop, IssueLine(W, issued)),
    ];

    [Fact]
    public void OR58_only_the_share_of_units_still_on_hand_moves_to_stock_the_rest_stays_on_price_difference()
    {
        var kernel = NewKernel(Po5(8m));
        Assert.Equal((2m, 20.00m), Position(kernel, W, Shop));

        var result = Run(kernel, Invoice(V1, "A-80", Nov(5), Matched("GR-1", 1, 10m, 11.00m)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(result)).Lines);
        Assert.Equal((100.00m, 110.00m, 10.00m, 2.00m), (line.Cleared, line.Amount, line.Difference, line.Share));
        AssertNet(kernel, "PI-1", Nov(5), L(Payables, -136.40m), L(Grni, 100.00m), L(PriceDifference, 8.00m), L(VatDeductible, 26.40m), L(InventoryAccount, 2.00m, W, Shop));
        Assert.Equal((2m, 22.00m), Position(kernel, W, Shop));
        Assert.Equal(22.00m, StockBalance(kernel, W, Shop));
        Assert.Equal(8.00m, Balance(kernel, PriceDifference));
        Assert.Equal(8.00m, Balance(kernel, PriceDifference, Party(V1)));
        Assert.Equal(0.00m, Balance(kernel, Grni));
    }

    [Fact]
    public void OR59_with_nothing_left_on_hand_there_is_no_movement_and_the_whole_difference_stays()
    {
        var kernel = NewKernel(Po5(10m));
        var version = StockVersion(kernel, W, Shop);

        var result = Run(kernel, Invoice(V1, "A-80", Nov(5), Matched("GR-1", 1, 10m, 11.00m)));

        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Equal(version, StockVersion(kernel, W, Shop));
        Assert.Equal(0.00m, Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(result)).Lines).Share);
        Assert.Equal(10.00m, Balance(kernel, PriceDifference));
        Assert.DoesNotContain(Entries(kernel, "PI-1").SelectMany(e => e.Entry.Lines), l => l.Account == InventoryAccount);
    }

    // --- OR60 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR60_the_price_difference_movement_is_never_backdated_it_waits_for_the_streams_last_date()
    {
        var kernel = NewKernel([.. GPr(), StockIssue(Nov(8), Main, IssueLine(W, 1m, A01))]);

        var result = Run(kernel, Or50(Nov(6)));

        Assert.DoesNotContain(result.Errors, e => e.Code == "stock.backdated");
        AssertNet(kernel, "PI-1", Nov(6), L(Payables, -96.72m), L(Grni, 75.00m), L(PriceDifference, 3.00m), L(VatDeductible, 18.72m));
        AssertNet(kernel, "PI-1", Nov(8), L(InventoryAccount, 3.00m, W, Main), L(PriceDifference, -3.00m));
        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((Nov(8), StockMovementKind.PriceDifference), (movement.PostingDate, movement.Kind));

        Assert.Equal(3.00m, BalanceAsOf(kernel, PriceDifference, Nov(6)));
        Assert.Equal(3.00m, BalanceAsOf(kernel, PriceDifference, Nov(7)));
        Assert.Equal(0.00m, BalanceAsOf(kernel, PriceDifference, Nov(8)));

        // GRNI is exact on every date: −165.00 before the invoice, −90.00 from its date.
        Assert.Equal(-165.00m, BalanceAsOf(kernel, Grni, Nov(5)));
        Assert.Equal(-90.00m, BalanceAsOf(kernel, Grni, Nov(6)));
    }

    // --- OR61 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR61_the_invoices_exchange_rate_decides_the_cost_and_the_difference_goes_to_stock()
    {
        var kernel = NewKernel(UsdOrder(), Issue("PO-1"), Receive("PO-1", Nov(10), RcLine(1, 10m)));
        Assert.Equal(27.00m, StockBalance(kernel, W, Shop));

        var result = Run(kernel, InvoiceIn(Usd, V2, "US-9", Nov(20), new PurchaseLine("Widget", 10m, 3.00m, Account: null, TaxCategory: EstonianTaxCategories.Standard, ReceiptNo: "GR-1", ReceiptLineNo: 1)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(result)).Lines);
        Assert.Equal((27.60m, 27.00m, 0.60m, 0.60m), (line.Amount, line.Cleared, line.Difference, line.Share));
        Assert.Equal((10m, 27.60m), Position(kernel, W, Shop));
        Assert.Equal(27.60m, StockBalance(kernel, W, Shop));
        Assert.Equal(0.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
    }

    // --- OR62 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR62_simulating_the_matched_invoice_shows_everything_execute_would_write_and_writes_nothing()
    {
        var kernel = NewKernel(GPr());
        var command = Or50();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("PI-1", No(simulated));
        Assert.Single(Emitted<PurchaseInvoicePosted>(simulated));
        Assert.Equal(3.00m, Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(simulated)).Lines).Share);
        Assert.Equal(StockMovementKind.PriceDifference, Assert.Single(Emitted<StockMovementPosted>(simulated)).Kind);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(6m, Assert.Single((await ReceiptView(kernel, "GR-1")).Lines).NotInvoicedQuantity);
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(-165.00m, Balance(kernel, Grni));

        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));
    }

    // --- OR63 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR63_without_the_orders_module_a_receipt_reference_is_refused()
    {
        var kernel = EmptyKernel(ModulesWithoutOrders());
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), Vendor(V1, V1Name) })
        {
            Run(kernel, command);
        }

        var result = Refuse(kernel, Invoice(V1, "A-77", Nov(5), Matched("GR-1", 1, 6m, 13.00m)));

        Error(result, "purchase.receipt-matching-unavailable", "lines[0].receiptNo");
    }

    // --- OR64 ---------------------------------------------------------------------------------------------------------

    private static readonly DateTimeOffset At = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At;
    }

    [Fact]
    public void OR64_an_agents_matched_invoice_held_for_approval_shows_C_D_and_the_share_and_commits_unchanged_when_approved()
    {
        // Decision 10: the derived fact invoice.maxPriceVariancePct comes when the kernel's policy context allows it; until
        // then the rule is unconditional for agents. The held plan must show C, D and the share, and approval must commit
        // exactly what was simulated.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()), new FixedClock());
        foreach (var command in Givens().Concat(GPr()))
        {
            Run(kernel, command);
        }

        var ann = TestContexts.Default with { Actor = new Actor("ann", ActorKind.Person), OnBehalfOf = null, SignedInAt = At };
        var ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), OnBehalfOf = null, SignedInAt = At };
        var agent = TestContexts.Default with { Actor = new Actor("agent-1", ActorKind.Agent), OnBehalfOf = ann.Actor, Provenance = new Provenance(TestContexts.Reason) };
        Run(kernel, new UpdatePolicy(Id(), [new PolicyRule("invoices", ActorKind.Agent, "purchase.post-invoice", AutonomyLevel.ApprovalRequired)]), ann);

        var invoice = Or50();
        var held = kernel.Execute(agent, CommandPlan.Of(invoice));

        Assert.False(held.Committed);
        Assert.Equal(AutonomyLevel.ApprovalRequired, held.Policy?.Level);
        var simulated = kernel.Simulate(agent, CommandPlan.Of(invoice));
        var shown = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiced>(simulated)).Lines);
        Assert.Equal((75.00m, 3.00m, 3.00m), (shown.Cleared, shown.Difference, shown.Share));
        Assert.Equal(-165.00m, Balance(kernel, Grni));

        var approved = kernel.Execute(ben, CommandPlan.Of(new ApproveApproval(Id(), held.Policy!.ApprovalId!.Value)));

        Assert.True(approved.Committed, Json(approved.Errors));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        Assert.Single(kernel.Log.Select(e => e.Event).OfType<PurchaseReceiptInvoiced>());
    }
}
