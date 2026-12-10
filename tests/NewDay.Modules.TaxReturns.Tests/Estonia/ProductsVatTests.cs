using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia;

/// <summary>
/// docs/specs/ee-products-vat-mapping.md (#599), Option A, scenarios EG1–EG10 and EG14: with EE pack version 22 a
/// PRODUCTS line without a tax category resolves as a GOODS line does (EU-GOODS to an <c>eu</c> customer, EXPORT to a
/// <c>non-eu</c> one, RC-EU-GOODS on a purchase from an <c>eu</c> vendor), posts revenue through the general setups
/// EU × PRODUCTS and FOREIGN × PRODUCTS (3000), and lands on the KMD rows and the VD list of goods. Company E has the
/// inventory and orders modules (PRODUCTS exists only with inventory). Where a scenario is the GOODS behaviour the
/// spec says PRODUCTS copies, the theory runs GOODS too, as the control that passes before the change.
/// The pack-level scenarios (EG11–EG13, EG15 and "How companies get it") are in NewDay.Localization.EE.Tests.
/// </summary>
public sealed class ProductsVatTests
{
    private const string Products = EstonianPostingGroups.Products;

    private const string Goods = EstonianPostingGroups.Goods;

    private const string Vd = VdReturn.Code;

    private const string Location = "MAIN";

    private const string ItemP = "P";

    /// <summary>Customer N: posting group EU, treatment <c>eu</c>, VAT number FI12345678.</summary>
    private static readonly Guid N = new("00000000-0000-4000-8000-000000599e01");

    /// <summary>Customer X: posting group FOREIGN, treatment <c>non-eu</c>, registration number C-4471901.</summary>
    private static readonly Guid X = new("00000000-0000-4000-8000-000000599e02");

    /// <summary>Customer D: domestic.</summary>
    private static readonly Guid D = new("00000000-0000-4000-8000-000000599e03");

    /// <summary>An <c>eu</c> vendor: posting group EU, VAT number LV40003000000.</summary>
    private static readonly Guid VendorEu = new("00000000-0000-4000-8000-000000599f01");

    /// <summary>A <c>non-eu</c> vendor: posting group FOREIGN.</summary>
    private static readonly Guid VendorNonEu = new("00000000-0000-4000-8000-000000599f02");

    private const string NVat = "FI12345678";

    private const string NName = "Suomi Tuote Oy";

    /// <summary>Company E's modules: finance, sales, purchasing, tax returns, ledger, inventory and orders, the EU and EE packs, in hook order.</summary>
    private static IModule[] Modules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new TaxReturnsModule(), new LedgerModule(),
        new InventoryModule(), new OrdersModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    private static Command[] Parties() =>
    [
        new CreateCustomer(Id(), N, NName, EstonianPostingGroups.EuropeanUnion, 30, null, NVat, "Mannerheimintie 1, Helsinki", PartyVatTreatment.Eu),
        new CreateCustomer(Id(), X, "Example Inc", EstonianPostingGroups.Foreign, 30, "C-4471901", null, "1 Main St, Springfield", PartyVatTreatment.NonEu),
        new CreateCustomer(Id(), D, "Beta OÜ", EstonianPostingGroups.Domestic, 14, "10000003", "EE100000003", "Narva mnt 2, Tallinn", PartyVatTreatment.Domestic),
        new CreateVendor(Id(), VendorEu, "Rīgas Ražotne SIA", EstonianPostingGroups.EuropeanUnion, 30, null, "LV40003000000", "Brīvības iela 1, Rīga", VatTreatment: PartyVatTreatment.Eu),
        new CreateVendor(Id(), VendorNonEu, "Globex LLC", EstonianPostingGroups.Foreign, 30, null, null, "2 Elm St, Austin", VatTreatment: PartyVatTreatment.NonEu),
    ];

    /// <summary>Company E (pack version 22 with inventory and orders), its parties, then <paramref name="more"/>, each committed.</summary>
    private static InMemoryKernel CompanyE(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()));
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()).Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>A sales line of product group <paramref name="group"/> (no item): 2 × 500.00 unless told otherwise.</summary>
    private static SalesLine Line(string group = Products, string? category = null, decimal quantity = 2m, decimal price = 500.00m, DateOnly? supplyDate = null) =>
        new("Product", quantity, price, group, category, SupplyDate: supplyDate);

    private static PurchaseLine PurchaseOf(string group = Products, string? category = null) =>
        new("Product", 1m, 100.00m, EstonianAccounts.Purchases, category, null, group);

    private static SalesInvoicePosted Invoice(ExecutionResult result) => OneEvent<SalesInvoicePosted>(result);

    /// <summary>The net amount per account over every journal entry of a result, without accounts that net to zero.</summary>
    private static Dictionary<string, decimal> Net(ExecutionResult result) => result.JournalEntries
        .SelectMany(e => e.Lines)
        .GroupBy(l => l.Account, StringComparer.Ordinal)
        .Select(g => (g.Key, Amount: g.Sum(l => l.Amount.Amount)))
        .Where(x => x.Amount != 0m)
        .ToDictionary(x => x.Key, x => x.Amount, StringComparer.Ordinal);

    private static string Sorted(Dictionary<string, decimal> net) => Json(net.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new { x.Key, x.Value }).ToArray());

    private static string Expect(params (string Account, decimal Amount)[] lines) =>
        Json(lines.OrderBy(x => x.Account, StringComparer.Ordinal).Select(x => new { Key = x.Account, Value = x.Amount }).ToArray());

    private static async Task<TaxReturn> KmdAsync(InMemoryKernel kernel, DateOnly period) => (await DetailAsync(kernel, Kmd, period)).Preview.Return;

    private static async Task<TaxReturn> VdAsync(InMemoryKernel kernel, DateOnly period) => (await DetailAsync(kernel, Vd, period)).Preview.Return;

    /// <summary>Asserts each named KMD box holds its amount.</summary>
    private static void Boxes(TaxReturn kmd, params (string Box, decimal Amount)[] expected)
    {
        foreach (var (box, amount) in expected)
        {
            Assert.True(Box(kmd, box) == amount, $"KMD box {box}: expected {amount}, got {Box(kmd, box)}.");
        }
    }

    private static TypedError Refusal(ExecutionResult result)
    {
        Assert.False(result.Committed);
        return Assert.Single(result.Errors);
    }

    // ---------------------------------------------------------------- EG1, EG2: a PRODUCTS sale to an EU business

    [Theory]
    [InlineData(Products)]
    [InlineData(Goods)]
    public void EG1_a_line_to_an_eu_customer_without_a_category_is_EU_GOODS_at_0_percent_on_revenue_3000(string group)
    {
        // [SCENARIO] EG1 (GOODS: the control; PRODUCTS was refused tax.no-treatment-mapping before pack v22).
        var kernel = CompanyE();

        var result = Run(kernel, Sale(N, Dec(10), Line(group)));

        var invoice = Invoice(result);
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((EstonianTaxCategories.EuGoods, 0m, 0m, 1000.00m), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.Amount));
        Assert.Equal(new TaxCategoryDefault(group, EstonianTaxCategories.Standard, PartyVatTreatment.Eu), line.TaxDefault);
        Assert.Equal((0.00m, 1000.00m, 1000.00m), (invoice.Tax, invoice.Net, invoice.Total));
        Assert.Equal(EstonianAccounts.Revenue, line.SalesAccount);
        Assert.Equal(Dec(10), line.TaxDate);

        // Receivable 1200 debit, revenue 3000 credit (EU × group), no VAT line; the entry sums to zero.
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount.Amount));
        Assert.Equal(Expect((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m)), Sorted(Net(result)));
        Assert.DoesNotContain(entry.Lines, l => l.Account is EstonianAccounts.VatPayable or EstonianAccounts.ReverseChargeVatPayable);
    }

    [Theory]
    [InlineData(Products)]
    [InlineData(Goods)]
    public void EG1_the_tax_point_is_the_15th_of_the_month_after_the_supply_when_the_invoice_is_later(string group)
    {
        // [SCENARIO] EG1, KMS §11(2): supplied 20 Nov, invoiced 20 Dec, so the tax point is 15 Dec (not the invoice date).
        var kernel = CompanyE();

        var line = Assert.Single(Invoice(Run(kernel, Sale(N, Dec(20), Line(group, supplyDate: Nov(20))))).Lines);

        Assert.Equal((EstonianTaxCategories.EuGoods, Dec(15)), (line.TaxCategory, line.TaxDate));
    }

    [Fact]
    public async Task EG2_the_December_KMD_has_the_sale_on_rows_3_3_1_and_3_1_1_and_the_VD_lists_the_buyer_with_goods()
    {
        // [SCENARIO] EG2.
        var kernel = CompanyE();
        var no = Invoice(Run(kernel, Sale(N, Dec(10), Line()))).No;

        var kmd = await KmdAsync(kernel, December);
        var vd = await VdAsync(kernel, December);

        Boxes(kmd, ("3", 1000.00m), ("3.1", 1000.00m), ("3.1.1", 1000.00m), ("1", 0.00m), ("3.2", 0.00m), ("4", 0.00m));
        Assert.Equal([(VdReturn.Goods, 1000.00m), (VdReturn.Triangular, 0.00m), (VdReturn.Services, 0.00m)], vd.Boxes.Select(b => (b.Code, b.Amount)));
        Assert.Equal(
            Json(new[]
            {
                new TaxReturnPartyRow(NVat, NName,
                [
                    new TaxReturnPartyAmount(VdReturn.Goods, 1000.00m, [new TaxReturnSource(TaxDocumentKinds.SalesInvoice, no, 1000.00m)]),
                    new TaxReturnPartyAmount(VdReturn.Triangular, 0.00m, []),
                    new TaxReturnPartyAmount(VdReturn.Services, 0.00m, []),
                ]),
            }),
            Json(Annex(vd, VdReturn.BuyersAnnex).PartyRows));
    }

    // ---------------------------------------------------------------- EG3: export

    [Theory]
    [InlineData(Products)]
    [InlineData(Goods)]
    public async Task EG3_a_line_to_a_non_eu_customer_without_a_category_is_EXPORT_on_KMD_3_and_3_2_and_not_on_the_VD(string group)
    {
        // [SCENARIO] EG3: EXPORT (goods), not OUTSIDE-SCOPE (the services category, which reaches KMD row 3 only).
        var kernel = CompanyE();

        var result = Run(kernel, Sale(X, Dec(10), Line(group)));

        var invoice = Invoice(result);
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((EstonianTaxCategories.Export, 0m, 0m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(group, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu), line.TaxDefault);
        Assert.Equal(1000.00m, invoice.Total);
        Assert.Equal(EstonianAccounts.Revenue, line.SalesAccount);
        Assert.Equal(Expect((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m)), Sorted(Net(result)));

        Boxes(await KmdAsync(kernel, December), ("3", 1000.00m), ("3.2", 1000.00m), ("3.1", 0.00m), ("3.1.1", 0.00m), ("1", 0.00m), ("4", 0.00m));
        var vd = await VdAsync(kernel, December);
        Assert.Empty(Annex(vd, VdReturn.BuyersAnnex).PartyRows!);
        Assert.All(vd.Boxes, b => Assert.Equal(0.00m, b.Amount));
    }

    // ---------------------------------------------------------------- EG4: domestic, unchanged

    [Fact]
    public async Task EG4_the_same_line_to_a_domestic_customer_is_STANDARD_24_percent_on_KMD_1_and_4()
    {
        // [SCENARIO] EG4: unchanged by the spec (DOMESTIC × PRODUCTS has existed since v17).
        var kernel = CompanyE();

        var result = Run(kernel, Sale(D, Dec(10), Line()));

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal((EstonianTaxCategories.Standard, 24m, 240.00m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(Products, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic), line.TaxDefault);
        Assert.Equal(1240.00m, Invoice(result).Total);
        Assert.Equal(Expect((EstonianAccounts.Receivables, 1240.00m), (EstonianAccounts.Revenue, -1000.00m), (EstonianAccounts.VatPayable, -240.00m)), Sorted(Net(result)));
        Boxes(await KmdAsync(kernel, December), ("1", 1000.00m), ("4", 240.00m), ("3", 0.00m));
    }

    // ---------------------------------------------------------------- EG5: shipment, then the invoice from it

    [Fact]
    public void EG5_a_shipment_of_item_P_to_N_posts_SNI_and_its_invoice_posts_EU_GOODS_revenue_and_COGS_4030()
    {
        // [SCENARIO] EG5: before v22 the shipment posted and the invoice was refused.
        var kernel = CompanyE(
            new CreateLocation(Id(), Location, "Main warehouse"),
            new CreateItem(Id(), ItemP, "Product P", "PCS", Products),
            new PostStockReceipt(Id(), Dec(1), Location, [new StockReceiptLine(ItemP, 10m, 300.00m)]));
        var order = Assert.Single(Run(kernel, new CreateSalesOrder(Id(), N, Dec(2), Location, [new SalesOrderLineInput(ItemP, 2m, 500.00m)])).Numbers, n => n.Series == EstonianNumberSeries.SalesOrder).Value;
        Run(kernel, new ReleaseSalesOrder(Id(), order));

        var shipment = Run(kernel, new PostSalesShipment(Id(), order, Dec(3), [new SalesShipmentLineInput(1, 2m)]));
        var shipmentNo = Assert.Single(shipment.Numbers, n => n.Series == EstonianNumberSeries.Shipment).Value;

        // The shipment: SNI 1510 against finished goods 1530 at cost (2 × 300.00), through the PRODUCTS setups.
        Assert.Equal(Expect((EstonianAccounts.ShippedNotInvoiced, 600.00m), (EstonianAccounts.FinishedGoods, -600.00m)), Sorted(Net(shipment)));

        var invoice = Run(kernel, new PostSalesInvoice(Id(), N, Dec(4), [new SalesLine("Product P", 2m, 500.00m, Products, null, null, ShipmentNo: shipmentNo, ShipmentLineNo: 1)]));

        var line = Assert.Single(Invoice(invoice).Lines);
        Assert.Equal((EstonianTaxCategories.EuGoods, 0m, 0m, EstonianAccounts.Revenue), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.SalesAccount));
        Assert.Equal(new TaxCategoryDefault(Products, EstonianTaxCategories.Standard, PartyVatTreatment.Eu), line.TaxDefault);
        Assert.Equal(
            Expect((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m), (EstonianAccounts.CostOfProductsSold, 600.00m), (EstonianAccounts.ShippedNotInvoiced, -600.00m)),
            Sorted(Net(invoice)));
        Assert.All(invoice.JournalEntries, e => Assert.Equal(0m, e.Lines.Sum(l => l.Amount.Amount)));
    }

    // ---------------------------------------------------------------- EG6: credit memo

    [Fact]
    public async Task EG6_the_credit_memo_reduces_KMD_3_3_1_3_1_1_and_the_VD_row_in_its_own_period()
    {
        // [SCENARIO] EG6: the invoice in November, its full credit memo in December, so each period shows its own document.
        var kernel = CompanyE();
        var invoiceNo = Invoice(Run(kernel, Sale(N, Nov(20), Line()))).No;

        var credit = OneEvent<SalesCreditMemoPosted>(Run(kernel, SalesCredit(invoiceNo, Dec(3))));

        var line = Assert.Single(credit.Lines);
        Assert.Equal((EstonianTaxCategories.EuGoods, 0m), (line.TaxCategory, line.TaxRate));
        Boxes(await KmdAsync(kernel, November), ("3", 1000.00m), ("3.1", 1000.00m), ("3.1.1", 1000.00m));
        Boxes(await KmdAsync(kernel, December), ("3", -1000.00m), ("3.1", -1000.00m), ("3.1.1", -1000.00m), ("1", 0.00m), ("3.2", 0.00m));

        var vd = await VdAsync(kernel, December);
        Assert.Equal(-1000.00m, Box(vd, VdReturn.Goods));
        var row = Assert.Single(Annex(vd, VdReturn.BuyersAnnex).PartyRows!);
        Assert.Equal(NVat, row.VatNumber);
        Assert.Equal(
            Json(new TaxReturnPartyAmount(VdReturn.Goods, -1000.00m, [new TaxReturnSource(TaxDocumentKinds.SalesCreditMemo, credit.No, -1000.00m)])),
            Json(row.Amounts.Single(a => a.Column == VdReturn.Goods)));
    }

    [Fact]
    public async Task EG6_the_credit_memo_of_an_export_reduces_KMD_3_and_3_2_in_its_own_period_and_is_not_on_the_VD()
    {
        // Spec: credit memos follow their invoice's category (EXPORT), so they reduce the same rows (EG3's).
        var kernel = CompanyE();
        var invoiceNo = Invoice(Run(kernel, Sale(X, Nov(20), Line()))).No;

        var credit = OneEvent<SalesCreditMemoPosted>(Run(kernel, SalesCredit(invoiceNo, Dec(3))));

        Assert.Equal(EstonianTaxCategories.Export, Assert.Single(credit.Lines).TaxCategory);
        Boxes(await KmdAsync(kernel, November), ("3", 1000.00m), ("3.2", 1000.00m));
        Boxes(await KmdAsync(kernel, December), ("3", -1000.00m), ("3.2", -1000.00m), ("3.1", 0.00m), ("3.1.1", 0.00m), ("1", 0.00m));
        var vd = await VdAsync(kernel, December);
        Assert.Empty(Annex(vd, VdReturn.BuyersAnnex).PartyRows!);
        Assert.All(vd.Boxes, b => Assert.Equal(0.00m, b.Amount));
    }

    // ---------------------------------------------------------------- EG7, EG8: purchases

    [Fact]
    public async Task EG7_the_purchase_credit_memo_reduces_KMD_1_6_6_1_4_and_5_in_its_own_period()
    {
        // Spec: credit memos follow their invoice's category (RC-EU-GOODS), so they reduce the same rows (EG7's).
        var kernel = CompanyE();
        var invoiceNo = OneEvent<PurchaseInvoicePosted>(Run(kernel, Purchase(VendorEu, "LV-78", Nov(20), Nov(20), PurchaseOf()))).No;

        Run(kernel, PurchaseCredit(invoiceNo, Dec(3)));

        Boxes(await KmdAsync(kernel, November), ("1", 100.00m), ("6", 100.00m), ("6.1", 100.00m), ("4", 24.00m), ("5", 24.00m));
        Boxes(await KmdAsync(kernel, December), ("1", -100.00m), ("6", -100.00m), ("6.1", -100.00m), ("4", -24.00m), ("5", -24.00m));
    }

    [Theory]
    [InlineData(Products)]
    [InlineData(Goods)]
    public async Task EG7_a_purchase_from_an_eu_vendor_without_a_category_is_RC_EU_GOODS_self_assessed_and_deducted(string group)
    {
        // [SCENARIO] EG7 (open question 3: mapped as GOODS).
        var kernel = CompanyE();

        var result = Run(kernel, Purchase(VendorEu, "LV-77", Dec(5), Dec(5), PurchaseOf(group)));

        var posted = OneEvent<PurchaseInvoicePosted>(result);
        var line = Assert.Single(posted.Lines);
        Assert.Equal((EstonianTaxCategories.ReverseChargeEuGoods, 24m, 0m, 24.00m), (line.TaxCategory, line.TaxRate, line.ChargedTax, line.SelfAssessedTax));
        Assert.Equal(new TaxCategoryDefault(group, EstonianTaxCategories.Standard, PartyVatTreatment.Eu), line.TaxDefault);
        Assert.Equal(100.00m, posted.Total);
        Assert.Equal(
            Expect((EstonianAccounts.Purchases, 100.00m), (EstonianAccounts.VatDeductible, 24.00m), (EstonianAccounts.ReverseChargeVatPayable, -24.00m), (EstonianAccounts.Payables, -100.00m)),
            Sorted(Net(result)));

        Boxes(await KmdAsync(kernel, December), ("1", 100.00m), ("6", 100.00m), ("6.1", 100.00m), ("4", 24.00m), ("5", 24.00m), ("3", 0.00m));
    }

    [Fact]
    public void EG8_a_PRODUCTS_purchase_from_a_non_eu_vendor_without_a_category_stays_refused()
    {
        // [SCENARIO] EG8: unchanged; import VAT is on the customs declaration, so no non-eu purchase row for PRODUCTS.
        var kernel = CompanyE();

        var error = Refusal(Try(kernel, Purchase(VendorNonEu, "G-99", Dec(5), Dec(5), PurchaseOf())));

        Assert.Equal((FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory"), (error.Code, error.Field));
        Assert.Equal("tax.set-treatment-mapping", error.Suggestion?.Command);
    }

    // ---------------------------------------------------------------- EG9: a named category is never mapped

    [Fact]
    public async Task EG9_a_PRODUCTS_line_to_N_naming_STANDARD_is_taxed_24_percent_without_a_default()
    {
        // [SCENARIO] EG9: the named category is final; revenue still needs EU × PRODUCTS.
        var kernel = CompanyE();

        var result = Run(kernel, Sale(N, Dec(10), Line(category: EstonianTaxCategories.Standard)));

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal((EstonianTaxCategories.Standard, 24m, 240.00m, EstonianAccounts.Revenue), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.SalesAccount));
        Assert.Null(line.TaxDefault);
        Boxes(await KmdAsync(kernel, December), ("1", 1000.00m), ("4", 240.00m), ("3", 0.00m), ("3.1", 0.00m), ("3.1.1", 0.00m));
    }

    [Fact]
    public async Task EG9_a_PRODUCTS_line_to_X_naming_ZERO_is_0_percent_on_KMD_3_only_without_a_default()
    {
        // [SCENARIO] EG9: ZERO is reported on row 3 and on neither 3.1 nor 3.2; revenue needs FOREIGN × PRODUCTS.
        var kernel = CompanyE();

        var result = Run(kernel, Sale(X, Dec(10), Line(category: EstonianTaxCategories.Zero)));

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal((EstonianTaxCategories.Zero, 0m, 0m, EstonianAccounts.Revenue), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.SalesAccount));
        Assert.Null(line.TaxDefault);
        Boxes(await KmdAsync(kernel, December), ("3", 1000.00m), ("3.1", 0.00m), ("3.1.1", 0.00m), ("3.2", 0.00m), ("1", 0.00m));
    }

    // ---------------------------------------------------------------- EG10: no group-less row

    [Fact]
    public void EG10_a_company_made_group_to_N_without_a_category_is_still_refused()
    {
        // [SCENARIO] EG10: Option B (a row for any group) is not taken, so CONSULTING, which has setups for every customer
        // group, is not silently mapped to EU-GOODS (or any 0 % category).
        const string consulting = "CONSULTING";
        var kernel = CompanyE(
            new CreateProductPostingGroup(Id(), consulting, "Konsultatsioonid", EstonianTaxCategories.Standard),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, consulting, EstonianAccounts.Revenue, EstonianAccounts.Purchases),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.EuropeanUnion, consulting, EstonianAccounts.Revenue, EstonianAccounts.Purchases),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Foreign, consulting, EstonianAccounts.Revenue, EstonianAccounts.Purchases));

        foreach (var customer in new[] { N, X })
        {
            var error = Refusal(Try(kernel, Sale(customer, Dec(10), Line(consulting))));
            Assert.Equal((FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory"), (error.Code, error.Field));
        }

        // The control: the setups are in place, so the same line naming its category posts.
        Run(kernel, Sale(N, Dec(10), Line(consulting, EstonianTaxCategories.EuServices)));

        // No mapping row of the pack applies to every group.
        foreach (var treatment in new[] { PartyVatTreatment.Eu, PartyVatTreatment.NonEu })
        {
            var mapping = kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment))!;
            Assert.All(mapping.Rows, r => Assert.False(r.ProductGroup is null, $"{treatment}: a row without a product group ({r.Direction} {r.Category} → {r.EffectiveCategory})."));
        }
    }

    // ---------------------------------------------------------------- EG14: simulate equals commit

    [Fact]
    public void EG14_simulating_the_EG1_invoice_writes_nothing_and_gives_the_lines_category_tax_and_entry_of_the_commit()
    {
        // [SCENARIO] EG14.
        var kernel = CompanyE();
        var command = Sale(N, Dec(10), Line());

        var simulated = Simulate(kernel, command);

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        var line = Assert.Single(Invoice(simulated).Lines);
        Assert.Equal((EstonianTaxCategories.EuGoods, 0m, 0m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(Products, EstonianTaxCategories.Standard, PartyVatTreatment.Eu), line.TaxDefault);
        Assert.Null(kernel.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, PartyVatTreatment.Domestic)));

        var executed = Run(kernel, command);

        Assert.Equal(Json(Invoice(simulated)), Json(Invoice(executed)));
        Assert.Equal(Json(simulated.JournalEntries), Json(executed.JournalEntries));
    }

    // ---------------------------------------------------------------- PRODUCTS and GOODS give the same return (property)

    public static TheoryData<int> Seeds() => new(Enumerable.Range(1, 12));

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Property_a_mix_of_sales_gives_the_same_KMD_and_VD_with_PRODUCTS_as_with_GOODS(int seed)
    {
        // Option A, "PRODUCTS behaves exactly like GOODS": random sales without a category to N, X and D in December, some
        // credited; the same documents with every PRODUCTS line made a GOODS line give the same boxes and VD rows.
        var random = new Random(seed);
        var documents = Enumerable.Range(0, random.Next(1, 6)).Select(_ => (
            Customer: new[] { N, X, D }[random.Next(3)],
            Day: random.Next(1, 20),
            Lines: Enumerable.Range(0, random.Next(1, 4)).Select(_ => (Products: random.Next(2) == 0, Quantity: (decimal)random.Next(1, 5), Price: random.Next(100, 100_000) / 100m)).ToArray(),
            Credit: random.Next(4) == 0)).ToArray();

        // At least one PRODUCTS line to an EU and one to a non-EU customer, so the property never holds vacuously.
        documents[0] = documents[0] with { Customer = N, Lines = [(true, 2m, 500.00m), .. documents[0].Lines] };
        documents = [.. documents, (X, 19, [(true, 1m, 250.00m)], false)];

        async Task<(string Kmd, string Vd)> Returns(bool asGoods)
        {
            var kernel = CompanyE();
            foreach (var d in documents)
            {
                var no = Invoice(Run(kernel, Sale(d.Customer, Dec(d.Day), [.. d.Lines.Select(l => Line(l.Products && !asGoods ? Products : Goods, quantity: l.Quantity, price: l.Price))]))).No;
                if (d.Credit)
                {
                    Run(kernel, SalesCredit(no, Dec(d.Day + 5)));
                }
            }

            var kmd = await KmdAsync(kernel, December);
            var vd = await VdAsync(kernel, December);
            return (Json(kmd.Boxes.Select(b => new { b.Code, b.Amount })), Json(new { Boxes = vd.Boxes.Select(b => new { b.Code, b.Amount }), Rows = Annex(vd, VdReturn.BuyersAnnex).PartyRows!.Select(r => new { r.VatNumber, Amounts = r.Amounts.Select(a => new { a.Column, a.Amount }) }) }));
        }

        var withProducts = await Returns(asGoods: false);
        var withGoods = await Returns(asGoods: true);

        Assert.Equal(withGoods.Kmd, withProducts.Kmd);
        Assert.Equal(withGoods.Vd, withProducts.Vd);
    }
}
