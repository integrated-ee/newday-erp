using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md "Localization", version 18 (M2): 4080 for PRODUCTS adjustment and revaluation, the
/// consumption pair (GOODS productionConsumptionAccount 4000, capitalisation 4400), and MF186 on the pack's accounts as
/// shipped. The by-nature mapping's presentation (the report lines) has no public signature yet and is checked through
/// its footing identity on account balances (SCENARIOS.md).
/// </summary>
public sealed class EstonianPackV18Tests
{
    private const string Adjustment4080 = "4080";
    private const string Capitalisation = "4400";
    private const string CostOfProductsSold = "4030";
    private const string Mat = "MAT";
    private const string Prd = "PRD";
    private const string Lab = "LAB";

    private static InMemoryKernel Applied(IModule[]? modules = null)
    {
        var kernel = EmptyKernel(modules);
        Run(kernel, new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)));
        Run(kernel, new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));
        return kernel;
    }

    [Fact]
    public void The_pack_is_at_least_version_18()
    {
        Assert.True(EstonianSetup.Version >= 18, $"Estonian pack version {EstonianSetup.Version}: the M2 content needs version 18.");
    }

    [Fact]
    public void The_inventory_step_adds_4080_and_moves_PRODUCTS_adjustment_and_revaluation_to_it()
    {
        var kernel = Applied();

        var account = kernel.State<AccountState>(FinanceStreams.Account(Company, Adjustment4080));
        Assert.NotNull(account);
        Assert.Equal(("Valmistoodangu varude korrigeerimine", AccountCategory.Expense, true), (account.Name, account.Category, account.DirectPosting));
        var products = kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Products))!;
        Assert.Equal((FinishedGoods, Adjustment4080, (string?)Ppv, (string?)Adjustment4080), (products.InventoryAccount, products.AdjustmentAccount, products.PurchasePriceVarianceAccount, products.StandardRevaluationAccount));
    }

    [Fact]
    public void The_manufacturing_step_sets_the_consumption_pair()
    {
        var kernel = Applied();

        Assert.Equal(Adjustment, kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Goods))!.ProductionConsumptionAccount);
        Assert.Equal(Capitalisation, kernel.State<ManufacturingSettingsState>(ManufacturingStreams.Settings(Company))!.CapitalisationAccount);
    }

    [Fact]
    public void Without_Manufacturing_the_pack_sets_4080_but_no_consumption_pair()
    {
        var kernel = Applied(ModulesWithoutManufacturing());

        Assert.NotNull(kernel.State<AccountState>(FinanceStreams.Account(Company, Adjustment4080)));
        Assert.Equal(Adjustment4080, kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Products))!.AdjustmentAccount);
        Assert.Null(kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, Goods))!.ProductionConsumptionAccount);
    }

    /// <summary>MF186's company: the pack's accounts as shipped, MAT and PRD, a vendor, a customer and LAB at 25.00 an hour.</summary>
    private static ManufacturingHarness Mf186Company()
    {
        var h = new ManufacturingHarness(ClockedKernel(
        [
            new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new CreateVendor(Id(), V1, "Tarnija OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new CreateCustomer(Id(), C1, "Klient AS", EstonianPostingGroups.Domestic, 14, "10000001", null, "Klient AS, Tallinn", PartyVatTreatment.Domestic),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Products, EstonianAccounts.Revenue, EstonianAccounts.Purchases),
            new CreateLocation(Id(), Plant, "Plant"),
            Item(Mat, "Material", "PCS", Goods, CostingMethod.Average),
            Item(Prd, "Product", "PCS", Products, CostingMethod.Fifo),
            new CreateWorkCenter(Id(), Lab, "Labour", Rates: [Rate(Oct(1), 25.00m)]),
            Bom(Prd, V1Code, Oct(1), Line(Mat, 5m)), Certify(Prd, V1Code),
            Routing(Prd, V1Code, Oct(1), 1m, new RoutingOperation(10, Lab, "Work", RunHours: 1m)), CertifyRouting(Prd, V1Code),
        ]), Company);
        h.Run(Po(V1, Nov(1), Plant, PoLine(Mat, 10m, 10.00m)));
        h.Run(IssuePo("PO-1"));
        h.Run(Receive("PO-1", Nov(1), RcLine(1, 10m)));
        return h;
    }

    [Fact]
    public void MF186_the_consumption_pair_makes_the_income_statement_by_nature_foot()
    {
        // [SCENARIO] MF186 (without the remnant, which needs M3's by-product)
        var h = Mf186Company();
        h.Run(new PostJournal(Id(), Nov(2), "Payroll", [new JournalLineInput(Payroll, 50.00m), new JournalLineInput(RetainedEarnings, -50.00m)]));
        var opening = Balance(h.Kernel, Wip) + Balance(h.Kernel, FinishedGoods);
        var order = OrderNo(h.Run(CreateOrder(Prd, 2m, Nov(2))));
        h.Run(Release(order, Nov(2)));

        var consumption = h.Run(Consume(order, Nov(3), Comp(1, 10m)));
        var time = h.Run(Time(order, Nov(4), Op(10, 2m)));
        var output = h.Run(Output(order, Nov(5), 2m));
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(6), Plant, [new SalesOrderLineInput(Prd, 1m, 200.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = No(h.Run(new PostSalesShipment(Id(), so, Nov(6), [new SalesShipmentLineInput(1, 1m)])), "SH");
        h.Run(new PostSalesInvoice(Id(), C1, Nov(6), [new SalesLine("Product", 1m, 200.00m, Products, null, null, ShipmentNo: shipment, ShipmentLineNo: 1)]));

        Assert.Equal(Sorted([L(Wip, 100.00m), L(InventoryAccount, -100.00m, Mat, Plant), L(Adjustment, 100.00m), L(Capitalisation, -100.00m)]), NetOf(consumption));
        Assert.Equal(Sorted([L(Wip, 50.00m), L(Capitalisation, -50.00m)]), NetOf(time));
        Assert.Equal(Sorted([L(FinishedGoods, 150.00m, Prd, Plant), L(Wip, -150.00m)]), NetOf(output));
        Assert.Equal(75.00m, Balance(h.Kernel, CostOfProductsSold));

        Assert.Equal((100.00m, 50.00m, -150.00m, 75.00m), (Balance(h.Kernel, Adjustment), Balance(h.Kernel, Payroll), Balance(h.Kernel, Capitalisation), Balance(h.Kernel, CostOfProductsSold)));
        Assert.Equal(75.00m, Balance(h.Kernel, FinishedGoods));
        // The footing: L = 4030 + 4050 + 4070 + 4080 + 44xx = −75.00; Δ(1520 + 1530) = +75.00; both lists are empty.
        var l = new[] { CostOfProductsSold, "4050", "4070", Adjustment4080 }.Sum(a => Balance(h.Kernel, a))
            + PrimaryLines(h.Kernel).Where(x => x.Account.StartsWith("44", StringComparison.Ordinal)).Sum(x => x.Amount.Amount);
        Assert.Equal(-75.00m, l);
        Assert.Equal(0m, l + (Balance(h.Kernel, Wip) + Balance(h.Kernel, FinishedGoods) - opening));
        // By nature: materials 100.00, labour 50.00, inventory change −75.00; expenses 75.00, the cost of the unit sold.
        Assert.Equal(75.00m, Balance(h.Kernel, Adjustment) + Balance(h.Kernel, Payroll) + l);
    }
}
