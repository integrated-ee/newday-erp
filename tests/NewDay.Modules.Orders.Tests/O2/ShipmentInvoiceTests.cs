using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §7 Invoicing from shipments (O2): OR120–OR129, the per-line supply date (S1), the matched sales line
/// (S2, slot <c>sales.shipment-match</c>), the COGS entry, credit memos of shipment invoices and their reversals.
/// </summary>
public sealed class ShipmentInvoiceTests
{
    private static Command[] Shipped() => [.. GS(), Or103()];

    // --- OR120 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR120_an_invoice_from_a_shipment_posts_revenue_as_today_and_moves_the_SNI_take_to_COGS()
    {
        var result = GivenSales(Shipped()).When(Or120());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("SI-1", No(result.Executed));

        // Sales: the line's supply date defaults to the shipment's posting date, so its tax date is 5 Nov.
        var invoice = Assert.Single(Emitted<SalesInvoicePosted>(result.Executed));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((100.00m, 24.00m, Goods, Nov(5)), (line.Amount, line.TaxAmount, line.ProductGroup, line.TaxDate));
        Assert.Null(line.PersonText); // #508 IL19e: order invoicing never sets a person text
        Assert.Equal((100.00m, 24.00m, 124.00m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.All(invoice.TaxLines, t => Assert.Equal(Nov(5), t.TaxDate));

        // Orders contributor: sales.shipment-invoiced in SH-1.
        var invoiced = Assert.IsType<SalesShipmentInvoiced>(Assert.Single(result.Executed.Events, e => e.Stream == Sh("SH-1")).Event);
        Assert.Equal(("SH-1", "SI-1", Nov(6)), (invoiced.ShipmentNo, invoiced.InvoiceNo, invoiced.PostingDate));
        Assert.Equal(new[] { (1, 5m, 62.50m) }, invoiced.Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));

        // Entries SI-1 6 Nov: Sales' and the contributor's COGS entry; no stock moves.
        AssertNet(kernel, "SI-1", Nov(6),
            L(Receivables, 124.00m), L(Revenue, -100.00m), L(VatPayable, -24.00m), L(Cogs, 62.50m), L(Sni, -62.50m));
        Assert.All(Entries(kernel, "SI-1"), e => Assert.Equal(Nov(6), e.Entry.PostingDate));
        var lines = Entries(kernel, "SI-1").SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
        var cogs = Assert.Single(lines, l => l.Account == Cogs);
        Assert.Equal((PartyRef?)CustomerParty(C1), cogs.Party);
        Assert.Equal(DimensionSets.IdOf(SalesDept), cogs.Dimensions.DimensionSetId);
        Assert.StartsWith("SI-1 ", cogs.Description, StringComparison.Ordinal);
        var sni = Assert.Single(lines, l => l.Account == Sni);
        Assert.Equal((PartyRef?)CustomerParty(C1), sni.Party);
        Assert.Equal(DimensionSets.IdOf(SalesDept), sni.Dimensions.DimensionSetId);
        Assert.Empty(Emitted<StockMovementPosted>(result.Executed));

        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
        Assert.Equal(62.50m, Balance(kernel, Cogs, CustomerParty(C1)));
        Assert.Empty(await ShippedNotInvoiced(kernel));
        Assert.Equal((5m, 62.50m), Position(kernel, W, Main));

        var shipmentLine = Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines);
        Assert.Equal((0m, 0.00m), (shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue));
        Assert.Contains("SI-1", shipmentLine.Invoices);
        Assert.Equal(5m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Invoiced);
    }

    [Fact]
    public async Task OR120_a_partial_invoice_takes_its_share_of_the_line_and_leaves_the_rest_shipped_not_invoiced()
    {
        var kernel = NewSalesKernel(Shipped());

        var result = Run(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 2m, 20.00m, SalesDept)));

        Assert.Equal(25.00m, Assert.Single(Assert.Single(Emitted<SalesShipmentInvoiced>(result)).Lines).Value);
        Assert.Equal(37.50m, Balance(kernel, Sni));
        Assert.Equal(25.00m, Balance(kernel, Cogs));
        var row = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal((3m, 37.50m), (row.Quantity, row.Value));
    }

    [Fact]
    public void OR120_unmatched_lines_on_the_same_invoice_post_as_today_and_carry_no_COGS()
    {
        var kernel = NewSalesKernel(Shipped());

        var result = Run(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 20.00m, SalesDept), PlainLine("Delivery", 1m, 10.00m)));

        Assert.Single(Assert.Single(Emitted<SalesShipmentInvoiced>(result)).Lines);
        AssertNet(kernel, "SI-1", Nov(6),
            L(Receivables, 136.40m), L(Revenue, -110.00m), L(VatPayable, -26.40m), L(Cogs, 62.50m), L(Sni, -62.50m));
        var invoice = Assert.Single(Emitted<SalesInvoicePosted>(result));
        Assert.Equal(new[] { Nov(5), Nov(6) }, invoice.Lines.Select(l => l.TaxDate));
    }

    [Fact]
    public void OR120_the_SNI_credit_carries_the_shipment_lines_dimensions_and_revenue_and_COGS_the_invoice_lines()
    {
        // #194 O2 decision 6: SH-1 line 1 is DEPT SALES; the invoice line says DEPT OPS.
        var kernel = NewSalesKernel(Shipped());

        Run(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 20.00m, DeptOf("OPS"))));

        var lines = Entries(kernel, "SI-1").SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(DimensionSets.IdOf(SalesDept), Assert.Single(lines, l => l.Account == Sni).Dimensions.DimensionSetId);
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(lines, l => l.Account == Revenue).Dimensions.DimensionSetId);
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(lines, l => l.Account == Cogs).Dimensions.DimensionSetId);

        // SNI nets to zero per dimension set, not only in total.
        var sniBySet = PrimaryLines(kernel).Where(l => l.Account == Sni).GroupBy(l => l.Dimensions.DimensionSetId).Select(g => g.Sum(l => l.Amount.Amount));
        Assert.All(sniBySet, total => Assert.Equal(0.00m, total));
    }

    [Fact]
    public void A_standalone_credit_memo_line_with_a_shipment_reference_is_refused_until_returns()
    {
        // #194 O2 decision 8, as purchase SCM61.
        var kernel = NewSalesKernel(Shipped());

        var result = Refuse(kernel, new PostStandaloneSalesCreditMemo(Id(), C1, Nov(7), "OLD-1", [PlainLine("Widget", 1m, 20.00m), FromShipment("SH-1", 1, 1m, 20.00m)]));

        Error(result, "sales.shipment-matching-unavailable", "lines[1].shipmentNo");
        Assert.Equal(62.50m, Balance(kernel, Sni));
    }

    // --- OR121 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR121_three_invoices_of_one_unit_take_3_33_3_34_3_33_and_SNI_ends_at_exactly_zero()
    {
        // A shipment of W 3 valued 10.00: W/SHOP holds 3 at round(3 × 3.333333, 2) = 10.00.
        var kernel = NewSalesKernel(
            StockIn(Nov(2), Shop, W, 3m, 3.333333m),
            CreateSo(C1, Nov(3), Shop, SoLine(W, 3m, 5.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 3m)));
        Assert.Equal(10.00m, Balance(kernel, Sni));

        var takes = new List<decimal>();
        for (var day = 5; day <= 7; day++)
        {
            var result = Run(kernel, SalesInvoice(C1, Nov(day), FromShipment("SH-1", 1, 1m, 5.00m)));
            var take = Assert.Single(Assert.Single(Emitted<SalesShipmentInvoiced>(result)).Lines).Value;
            takes.Add(take);
            AssertNet(kernel, No(result), Nov(day), L(Receivables, 6.20m), L(Revenue, -5.00m), L(VatPayable, -1.20m), L(Cogs, take), L(Sni, -take));
        }

        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, takes);
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(10.00m, Balance(kernel, Cogs));
        Assert.Empty(await ShippedNotInvoiced(kernel));
    }

    // --- OR122 --------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Or122Cases() => new()
    {
        { "over", "sales.shipment-over-invoiced", "lines[0].quantity" },
        { "add-up", "sales.shipment-over-invoiced", "lines[1].quantity" },
        { "customer", "sales.shipment-customer-mismatch", "lines[0].shipmentNo" },
        { "currency", "sales.shipment-currency-mismatch", "lines[0].shipmentNo" },
        { "group", "sales.shipment-product-group-mismatch", "lines[0].productGroup" },
        { "reversed", "sales.shipment-reversed", "lines[0].shipmentNo" },
        { "not-found", "sales.shipment-not-found", "lines[0].shipmentNo" },
        { "line-not-found", "sales.shipment-line-not-found", "lines[0].shipmentLineNo" },
    };

    [Theory]
    [MemberData(nameof(Or122Cases))]
    public void OR122_a_matched_line_must_fit_its_shipment(string @case, string code, string field)
    {
        // SH-2 (W 1 more of SO-1) is shipped and reversed.
        var kernel = NewSalesKernel([.. Shipped(), Ship("SO-1", Nov(5), ShLine(1, 1m, A01)), ReverseShipment("SH-2", Nov(6))]);
        var date = Nov(10);
        var command = @case switch
        {
            "over" => SalesInvoice(C1, date, FromShipment("SH-1", 1, 6m, 20.00m)),
            "add-up" => SalesInvoice(C1, date, FromShipment("SH-1", 1, 3m, 20.00m), FromShipment("SH-1", 1, 3m, 20.00m)),
            "customer" => SalesInvoice(C2, date, FromShipment("SH-1", 1, 5m, 20.00m)),
            "currency" => SalesInvoiceIn(Usd, C1, date, FromShipment("SH-1", 1, 5m, 20.00m)),
            "group" => SalesInvoice(C1, date, FromShipment("SH-1", 1, 5m, 20.00m, productGroup: EstonianPostingGroups.Services)),
            "reversed" => SalesInvoice(C1, date, FromShipment("SH-2", 1, 1m, 20.00m)),
            "not-found" => SalesInvoice(C1, date, FromShipment("SH-99", 1, 1m, 20.00m)),
            _ => SalesInvoice(C1, date, FromShipment("SH-1", 7, 1m, 20.00m)),
        };

        var error = Error(Refuse(kernel, command), code, field);

        if (@case == "over")
        {
            Assert.Equal((5m, 6m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        }

        if (@case == "add-up")
        {
            Assert.Equal((2m, 3m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        }

        Assert.Equal(62.50m, Balance(kernel, Sni));
        Assert.Equal(0L, kernel.LastSequence(Company, SalesInvoiceSeries));
    }

    // --- OR123 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR123_the_invoice_price_is_the_price_and_COGS_is_the_shipments_cost()
    {
        var kernel = NewSalesKernel(Shipped());

        Run(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 19.00m, SalesDept)));

        AssertNet(kernel, "SI-1", Nov(6),
            L(Receivables, 117.80m), L(Revenue, -95.00m), L(VatPayable, -22.80m), L(Cogs, 62.50m), L(Sni, -62.50m));
    }

    // --- OR124 and S1 -------------------------------------------------------------------------------------------------

    [Fact]
    public void OR124_each_matched_line_takes_its_own_shipments_date_as_its_supply_and_tax_date()
    {
        var kernel = NewSalesKernel([.. GS(), Ship("SO-1", Nov(28), ShLine(1, 2m, A01)), Ship("SO-1", December(2), ShLine(1, 3m, A01))]);

        var result = Run(kernel, SalesInvoice(C1, December(3), FromShipment("SH-1", 1, 2m, 20.00m, SalesDept), FromShipment("SH-2", 1, 3m, 20.00m, SalesDept)));

        var invoice = Assert.Single(Emitted<SalesInvoicePosted>(result));
        Assert.Equal(new[] { Nov(28), December(2) }, invoice.Lines.OrderBy(l => l.LineNo).Select(l => l.TaxDate));

        // Line 1 belongs to the November return, line 2 to December: the tax lines are split by tax date.
        var byDate = invoice.TaxLines.GroupBy(t => t.TaxDate).ToDictionary(g => g.Key, g => (Base: g.Sum(t => t.Base), Amount: g.Sum(t => t.Amount)));
        Assert.Equal(new[] { Nov(28), December(2) }, byDate.Keys.Order());
        Assert.Equal((40.00m, 9.60m), byDate[Nov(28)]);
        Assert.Equal((60.00m, 14.40m), byDate[December(2)]);

        // COGS: SH-1 took 25.00 (2 of 10 at 125.00), SH-2 37.50 (3 of 8 at 100.00).
        Assert.Equal(
            new[] { ("SH-1", 25.00m), ("SH-2", 37.50m) },
            Emitted<SalesShipmentInvoiced>(result).Select(e => (e.ShipmentNo, Assert.Single(e.Lines).Value)).OrderBy(x => x.ShipmentNo));
        AssertNet(kernel, "SI-1", December(3),
            L(Receivables, 124.00m), L(Revenue, -100.00m), L(VatPayable, -24.00m), L(Cogs, 62.50m), L(Sni, -62.50m));
        Assert.Equal(0.00m, Balance(kernel, Sni));
    }

    [Fact]
    public void S1_a_lines_own_supply_date_goes_ahead_of_the_invoices()
    {
        var kernel = NewSalesKernel();

        var result = Run(kernel, SalesInvoice(C1, Nov(6), PlainLine("Goods delivered earlier", 1m, 10.00m, supplyDate: Nov(3)), PlainLine("Goods today", 1m, 10.00m)));

        var invoice = Assert.Single(Emitted<SalesInvoicePosted>(result));
        Assert.Equal(new[] { Nov(3), Nov(6) }, invoice.Lines.OrderBy(l => l.LineNo).Select(l => l.TaxDate));
    }

    [Fact]
    public void S1_an_explicit_supply_date_on_a_matched_line_is_kept()
    {
        var kernel = NewSalesKernel(Shipped());

        var result = Run(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 20.00m, SalesDept, supplyDate: Nov(6))));

        Assert.Equal(Nov(6), Assert.Single(Assert.Single(Emitted<SalesInvoicePosted>(result)).Lines).TaxDate);
    }

    // --- OR125 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR125_a_credit_memo_gives_the_shipment_line_back_its_uninvoiced_quantity_and_value_and_reverses_COGS()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120()]);

        var result = Run(kernel, SalesCreditMemo("SI-1", Nov(10)));

        Assert.Equal("SC-1", No(result));
        var credited = Assert.IsType<SalesShipmentInvoiceCredited>(Assert.Single(result.Events, e => e.Stream == Sh("SH-1")).Event);
        Assert.Equal(("SH-1", "SI-1", "SC-1", Nov(10)), (credited.ShipmentNo, credited.InvoiceNo, credited.CreditMemoNo, credited.PostingDate));
        Assert.Equal(new[] { (1, 5m, 62.50m) }, credited.Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));

        AssertNet(kernel, "SC-1", Nov(10),
            L(Receivables, -124.00m), L(Revenue, 100.00m), L(VatPayable, 24.00m), L(Sni, 62.50m), L(Cogs, -62.50m));
        var lines = Entries(kernel, "SC-1").SelectMany(e => e.Entry.Lines).Where(l => l.Account == Sni || l.Account == Cogs).ToArray();
        Assert.All(lines, l => Assert.Equal((PartyRef?)CustomerParty(C1), l.Party));
        Assert.All(lines, l => Assert.Equal(DimensionSets.IdOf(SalesDept), l.Dimensions.DimensionSetId));
        Assert.Empty(Emitted<StockMovementPosted>(result));

        Assert.Equal(62.50m, Balance(kernel, Sni));
        Assert.Equal(0.00m, Balance(kernel, Cogs));
        var row = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal(("SH-1", 5m, 62.50m), (row.ShipmentNo, row.Quantity, row.Value));
        Assert.Equal(0m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Invoiced);

        // Now SH-1 can be invoiced again.
        Run(kernel, SalesInvoice(C1, Nov(11), FromShipment("SH-1", 1, 5m, 21.00m, SalesDept)));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
    }

    [Fact]
    public async Task OR125_once_its_invoice_is_credited_the_shipment_can_be_reversed()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10))]);

        Run(kernel, ReverseShipment("SH-1", Nov(10)));

        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(0.00m, Balance(kernel, Cogs));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(8m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Outstanding);
    }

    // --- OR126 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR126_reversing_the_credit_memo_matches_the_shipment_again_on_its_own_date()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10))]);
        var before = LastEntrySequence(kernel);

        var result = Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));

        var again = Assert.Single(Emitted<SalesShipmentInvoiced>(result));
        Assert.Equal(("SH-1", "SI-1", Nov(11)), (again.ShipmentNo, again.InvoiceNo, again.PostingDate));
        Assert.Equal(new[] { (1, 5m, 62.50m) }, again.Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));
        Assert.Equal(
            Sorted([L(Receivables, 124.00m), L(Revenue, -100.00m), L(VatPayable, -24.00m), L(Cogs, 62.50m), L(Sni, -62.50m)]),
            NetOn(kernel, Nov(11), before));

        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
        Assert.Equal(0m, Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines).NotInvoicedQuantity);
        Error(Refuse(kernel, ReverseShipment("SH-1", Nov(12))), "sales.shipment-invoiced", "shipmentNo");
    }

    [Fact]
    public void OR126_reversing_the_credit_memo_after_the_shipment_was_invoiced_again_is_refused()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10)), SalesInvoice(C1, Nov(10), FromShipment("SH-1", 1, 5m, 20.00m, SalesDept))]);

        var error = Error(Refuse(kernel, ReverseSalesMemo("SC-1", Nov(11))), "sales.shipment-over-invoiced", "creditMemoNo");

        Assert.Equal((0m, 5m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
    }

    [Fact]
    public void OR126_reversing_the_credit_memo_of_a_shipment_since_reversed_is_refused()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10)), ReverseShipment("SH-1", Nov(10))]);
        Error(Refuse(kernel, ReverseSalesMemo("SC-1", Nov(11))), "sales.shipment-reversed");
    }

    // --- OR127 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR127_an_invoiced_shipment_cannot_be_reversed_credit_the_invoice_first()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120()]);

        var error = Error(Refuse(kernel, ReverseShipment("SH-1", Nov(7))), "sales.shipment-invoiced", "shipmentNo");

        Assert.Equal("SI-1", Arg(error, "invoices"));
        Assert.Equal("sales.post-credit-memo", error.Suggestion?.Command);
    }

    [Fact]
    public void OR127_a_partly_invoiced_shipment_cannot_be_reversed_either()
    {
        var kernel = NewSalesKernel([.. Shipped(), SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 1m, 20.00m))]);
        Error(Refuse(kernel, ReverseShipment("SH-1", Nov(7))), "sales.shipment-invoiced", "shipmentNo");
    }

    // --- OR128 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR128_without_the_orders_module_a_shipment_reference_is_refused()
    {
        var kernel = EmptyKernel(ModulesWithoutOrders());
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewCustomer(C1, C1Name, "10000001") })
        {
            Run(kernel, command);
        }

        var result = Refuse(kernel, SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 5m, 20.00m)));

        Error(result, "sales.shipment-matching-unavailable", "lines[0].shipmentNo");

        // An invoice without a shipment reference posts as today.
        Run(kernel, SalesInvoice(C1, Nov(6), PlainLine("Widget", 1m, 20.00m)));
    }

    // --- OR129 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR129_simulating_the_invoice_shows_the_sales_entry_the_contributors_event_and_COGS_entry_and_writes_nothing()
    {
        var kernel = NewSalesKernel(Shipped());
        var command = Or120();
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("SI-1", No(simulated));
        Assert.Single(Emitted<SalesInvoicePosted>(simulated));
        Assert.Equal(62.50m, Assert.Single(Assert.Single(Emitted<SalesShipmentInvoiced>(simulated)).Lines).Value);
        var simulatedLines = simulated.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null).ToArray();
        Assert.Equal(62.50m, simulatedLines.Where(l => l.Account == Cogs).Sum(l => l.Amount.Amount));
        Assert.Equal(-62.50m, simulatedLines.Where(l => l.Account == Sni).Sum(l => l.Amount.Amount));
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Equal(0L, kernel.LastSequence(Company, SalesInvoiceSeries));
        Assert.Equal(5m, Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines).NotInvoicedQuantity);

        Assert.Equal(Describe(simulated), Describe(Run(kernel, command)));
    }

    [Fact]
    public void OR129_a_retried_invoice_is_a_duplicate_and_takes_SNI_once()
    {
        var kernel = NewSalesKernel(Shipped());
        var command = Or120();
        Run(kernel, command);

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Duplicate);
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
        Assert.Equal(1L, kernel.LastSequence(Company, SalesInvoiceSeries));
    }
}
