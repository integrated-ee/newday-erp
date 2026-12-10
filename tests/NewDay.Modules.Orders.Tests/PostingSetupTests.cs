using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §1 Order posting setup (O1): OR1–OR7, and decision 9 (the Estonian pack's GOODS row).
/// <para>
/// The pack (decision 9) already writes GOODS → 2110 / 1510 / 4000 / 4000, so "givens without an order setup" (OR1) is
/// proved on a fresh group SPARES with fresh accounts; the GOODS change to the scenarios' 4010 / 4020 is one more version.
/// OR4 and OR40 need a GRNI account that once allowed direct posting; the pack's 2110 never did, so they use SPARES with
/// accounts created allowing direct posting and turned off after a migration journal (see the report's open questions).
/// </para>
/// </summary>
public sealed class PostingSetupTests
{
    private const string Spares = "SPARES";
    private const string SparesGrni = "2120";
    private const string SparesSni = "1550";
    private const string SparesInventory = "1540";

    private static OrderPostingSetupState? SetupOf(InMemoryKernel kernel, string group) =>
        kernel.State<OrderPostingSetupState>(OrderStreams.PostingSetup(Company, group));

    /// <summary>Group SPARES with a GRNI and an SNI account that allow no direct posting.</summary>
    private static Command[] SparesGroup() =>
    [
        new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
        new CreateAccount(Id(), SparesGrni, "Spare parts received not invoiced", AccountCategory.Liability, DirectPosting: false),
        new CreateAccount(Id(), SparesSni, "Spare parts shipped not invoiced", AccountCategory.Asset, DirectPosting: false),
    ];

    // --- OR1 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR1_a_valid_setup_of_a_group_without_one_is_its_record_version_1()
    {
        var result = Scenario.For(TestModules()).GivenExecuted([.. Books(), .. SparesGroup()])
            .When(Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));

        var stream = OrderStreams.PostingSetup(Company, Spares);
        Assert.Equal(Company.Value.ToString("D") + ":" + Spares, stream.Key);
        Assert.Equal(1L, result.Kernel.Load(stream).Version);
        var state = SetupOf(result.Kernel, Spares);
        Assert.NotNull(state);
        Assert.Equal((Spares, SparesGrni, SparesSni, Cogs, PriceDifference),
            (state.ProductGroup, state.GrniAccount, state.ShippedNotInvoicedAccount, state.CogsAccount, state.PriceDifferenceAccount));
        Assert.Single(Emitted<OrderPostingSetupSet>(result.Executed));
        Assert.Empty(result.Executed.JournalEntries);
    }

    [Fact]
    public void OR1_the_scenarios_GOODS_setup_2110_1510_4010_4020_commits_over_the_packs_row()
    {
        var kernel = BooksKernel();
        var stream = OrderStreams.PostingSetup(Company, Goods);
        var before = kernel.Load(stream).Version;

        Run(kernel, Setup(Goods, Grni, Sni, Cogs, PriceDifference));

        Assert.Equal(before + 1, kernel.Load(stream).Version);
        var state = SetupOf(kernel, Goods)!;
        Assert.Equal((Grni, Sni, Cogs, PriceDifference), (state.GrniAccount, state.ShippedNotInvoicedAccount, state.CogsAccount, state.PriceDifferenceAccount));
    }

    // --- OR2 ----------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string, string, string, string, string> Or2Cases() => new()
    {
        // group, GRNI, SNI, COGS, price difference → code, field
        { Spares, "2130", SparesSni, Cogs, PriceDifference, "order.account-allows-direct-posting", "grniAccount" },
        { Spares, SparesGrni, InventoryAccount, Cogs, PriceDifference, "account.in-use", "shippedNotInvoicedAccount" },
        { Spares, Payables, SparesSni, Cogs, PriceDifference, "account.in-use", "grniAccount" },
        { Spares, SparesGrni, SparesGrni, Cogs, PriceDifference, "order.accounts-same", "shippedNotInvoicedAccount" },
        { Spares, SparesGrni, SparesSni, "2111", PriceDifference, "account.no-direct-posting", "cogsAccount" },
        { Spares, SparesGrni, SparesSni, Cogs, "9999", "account.not-found", "priceDifferenceAccount" },
        { "NOPE", SparesGrni, SparesSni, Cogs, PriceDifference, "posting.group-not-found", "productGroup" },
        { Spares, "9998", SparesSni, Cogs, PriceDifference, "account.not-found", "grniAccount" },
        { Spares, SparesGrni, SparesSni, Cogs, "2111", "account.no-direct-posting", "priceDifferenceAccount" },
    };

    [Theory]
    [MemberData(nameof(Or2Cases))]
    public void OR2_unsuitable_accounts_and_an_unknown_group_are_refused_on_their_field(string group, string grni, string sni, string cogs, string pd, string code, string field)
    {
        var kernel = BooksKernel([
            .. SparesGroup(),
            new CreateAccount(Id(), "2130", "Direct GRNI", AccountCategory.Liability, DirectPosting: true),
            new CreateAccount(Id(), "2111", "No direct posting", AccountCategory.Liability, DirectPosting: false)]);

        var result = Refuse(kernel, Setup(group, grni, sni, cogs, pd));

        var error = Error(result, code, field);
        Assert.Null(SetupOf(kernel, group));
        switch (code)
        {
            case "order.account-allows-direct-posting":
                Assert.Equal("account.update", error.Suggestion?.Command);
                break;
            case "account.in-use" when field == "shippedNotInvoicedAccount":
                Assert.Equal(("inventory", InventoryModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
                break;
            case "account.in-use":
                // 2100 is a vendor posting group's payables account (Finance's own use).
                Assert.Equal(FinanceModule.ModuleName, Arg(error, "owner"));
                break;
        }
    }

    [Fact]
    public void OR2_a_blocked_GRNI_account_is_refused()
    {
        var kernel = BooksKernel([.. SparesGroup(), new UpdateAccount(Id(), SparesGrni, Blocked: true)]);
        Error(Refuse(kernel, Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference)), "account.blocked", "grniAccount");
    }

    // --- OR3 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR3_GRNI_and_SNI_are_locked_once_set_while_COGS_and_price_difference_may_change()
    {
        var kernel = NewKernel([.. GPo(), Or30(), new CreateAccount(Id(), "4011", "Other COGS", AccountCategory.Expense), .. SparesGroup()]);
        var stream = OrderStreams.PostingSetup(Company, Goods);
        var version = kernel.Load(stream).Version;

        Error(Refuse(kernel, Setup(Goods, SparesGrni, Sni, Cogs, PriceDifference)), "order.account-locked", "grniAccount");
        Error(Refuse(kernel, Setup(Goods, Grni, SparesSni, Cogs, PriceDifference)), "order.account-locked", "shippedNotInvoicedAccount");
        Assert.Equal(version, kernel.Load(stream).Version);

        Run(kernel, Setup(Goods, Grni, Sni, "4011", PriceDifference));
        Assert.Equal(version + 1, kernel.Load(stream).Version);
        Assert.Equal("4011", SetupOf(kernel, Goods)!.CogsAccount);
    }

    // --- OR4 and OR40: a legacy GRNI balance is a warning, and the opening receipt converts it -----------------------

    /// <summary>
    /// SPARES with GRNI 2120 and inventory 1540, both created allowing direct posting; a migration journal on 1 Nov puts
    /// 80.00 on 1540 and −80.00 on 2120; then both are turned to no direct posting.
    /// </summary>
    private static Command[] LegacyBalances() =>
    [
        new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
        new CreateAccount(Id(), SparesGrni, "Spare parts received not invoiced", AccountCategory.Liability, DirectPosting: true),
        new CreateAccount(Id(), SparesSni, "Spare parts shipped not invoiced", AccountCategory.Asset, DirectPosting: false),
        new CreateAccount(Id(), SparesInventory, "Spare parts stock", AccountCategory.Asset, DirectPosting: true),
        new PostJournal(Id(), Nov(1), "Migration", [new JournalLineInput(SparesInventory, 80.00m), new JournalLineInput(SparesGrni, -80.00m)]),
        new UpdateAccount(Id(), SparesGrni, DirectPosting: false),
        new UpdateAccount(Id(), SparesInventory, DirectPosting: false),
        new SetInventoryPostingSetup(Id(), Spares, SparesInventory, Adjustment),
    ];

    [Fact]
    public async Task OR4_a_legacy_balance_on_GRNI_commits_and_the_setup_record_warns_with_account_and_balance()
    {
        var kernel = NewKernel(LegacyBalances());

        var result = Run(kernel, Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference));
        Assert.DoesNotContain(result.Errors, e => e.Code == "order.unreferenced-balance");

        var view = await View<OrderPostingSetupView>(kernel, OrderReadNames.PostingSetup, Spares);
        Assert.Equal((SparesGrni, SparesSni, Cogs, PriceDifference), (view.GrniAccount, view.ShippedNotInvoicedAccount, view.CogsAccount, view.PriceDifferenceAccount));
        var warning = Assert.Single(view.Warnings, w => w.Code == "order.unreferenced-balance");
        Assert.Equal(SparesGrni, Arg(warning, "account"));
        Assert.Equal(-80.00m, NumberArg(warning, "balance"));

        // The scenarios' GOODS setup has no legacy balance and no warning.
        var goods = await View<OrderPostingSetupView>(kernel, OrderReadNames.PostingSetup, Goods);
        Assert.DoesNotContain(goods.Warnings, w => w.Code == "order.unreferenced-balance");
    }

    [Fact]
    public async Task OR40_the_opening_receipt_turns_the_legacy_stock_and_GRNI_balances_into_referenced_ones()
    {
        var kernel = NewKernel([
            .. LegacyBalances(),
            Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference),
            Item("X", "Spare part X", "PCS", group: Spares),
            CreatePo(V1, Nov(1), Main, PoLine("X", 8m, 10.00m)),
            Issue("PO-1")]);

        var result = Run(kernel, new PostPurchaseReceipt(Id(), "PO-1", Nov(1), [RcLine(1, 8m, A01)], Opening: true));

        Assert.Equal("GR-1", No(result));
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(("GR-1", Nov(1)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(SparesInventory, 80.00m, "X", Main), L(SparesInventory, -80.00m), L(SparesGrni, 80.00m), L(SparesGrni, -80.00m));
        var referenced = Assert.Single(entry.Lines, l => l.Account == SparesGrni && l.Amount.Amount == -80.00m);
        Assert.Equal(Party(V1), referenced.Party);
        var unreferenced = Assert.Single(entry.Lines, l => l.Account == SparesGrni && l.Amount.Amount == 80.00m);
        Assert.NotEqual(Party(V1), unreferenced.Party);

        // Both balances are unchanged in total; GRNI now belongs to V1's receipt, the stock to X/MAIN.
        Assert.Equal(-80.00m, Balance(kernel, SparesGrni));
        Assert.Equal(-80.00m, Balance(kernel, SparesGrni, Party(V1)));
        Assert.Equal(80.00m, PrimaryLines(kernel).Where(l => l.Account == SparesInventory && l.Stock == new StockRef("X", Main)).Sum(l => l.Amount.Amount));

        // Both warnings clear.
        var orderSetup = await View<OrderPostingSetupView>(kernel, OrderReadNames.PostingSetup, Spares);
        Assert.DoesNotContain(orderSetup.Warnings, w => w.Code == "order.unreferenced-balance");
        var inventorySetup = await View<InventoryPostingSetupView>(kernel, InventoryReadNames.PostingSetup, Spares);
        Assert.Equal(0.00m, inventorySetup.UnreferencedBalance);
        Assert.DoesNotContain(inventorySetup.Warnings, w => w.Code == "inventory.unreferenced-balance");

        var row = Assert.Single(await NotInvoiced(kernel));
        Assert.Equal(("GR-1", 1, 8m, 80.00m), (row.ReceiptNo, row.ReceiptLineNo, row.Quantity, row.Value));
    }

    // --- OR5 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR5_a_receipt_of_an_item_whose_group_has_no_order_setup_is_refused_suggesting_the_setup()
    {
        var kernel = NewKernel(
            new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
            new CreateAccount(Id(), SparesInventory, "Spare parts stock", AccountCategory.Asset, DirectPosting: false),
            new SetInventoryPostingSetup(Id(), Spares, SparesInventory, Adjustment),
            Item("X", "Spare part X", "PCS", group: Spares),
            CreatePo(V1, Nov(1), Shop, PoLine("X", 2m, 5.00m)),
            Issue("PO-1"));

        var error = Error(Refuse(kernel, Receive("PO-1", Nov(2), RcLine(1, 2m))), "order.setup-missing", "lines[0].orderLineNo");

        Assert.Equal(Spares, Arg(error, "productGroup"));
        Assert.Equal("order.set-posting-setup", error.Suggestion?.Command);
    }

    // --- OR6, OR7: protection through account.uses ---------------------------------------------------------------------

    [Fact]
    public async Task OR6_account_uses_lists_GRNI_and_SNI_as_owned_by_orders_with_no_direct_posting()
    {
        var uses = await AccountUses(NewKernel());
        Assert.Contains(new AccountUse(Grni, "grni", OrdersModule.ModuleName, NoDirectPosting: true), uses);
        Assert.Contains(new AccountUse(Sni, "shipped-not-invoiced", OrdersModule.ModuleName, NoDirectPosting: true), uses);

        // COGS and price difference are free accounts: Orders lists no use for them.
        Assert.DoesNotContain(uses, u => u.Owner == OrdersModule.ModuleName && (u.Account == Cogs || u.Account == PriceDifference));
    }

    public static TheoryData<string, string, string> Or6Commands() => new()
    {
        { "account-update", "directPosting", "grni" },
        { "vendor-group", "payablesAccount", "grni" },
        { "general-setup", "purchaseAccount", "shipped-not-invoiced" },
        { "inventory-setup", "inventoryAccount", "grni" },
        { "customer-group", "receivablesAccount", "shipped-not-invoiced" },
    };

    [Theory]
    [MemberData(nameof(Or6Commands))]
    public void OR6_finance_and_inventory_refuse_GRNI_and_SNI_elsewhere_naming_the_use_and_orders(string command, string field, string use)
    {
        var kernel = NewKernel(new CreateProductPostingGroup(Id(), Spares, "Spare parts"));
        Command c = command switch
        {
            "account-update" => new UpdateAccount(Id(), Grni, DirectPosting: true),
            "vendor-group" => new CreateVendorPostingGroup(Id(), "X", "Group X", Grni),
            "general-setup" => new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Goods, PurchaseAccount: Sni),
            "inventory-setup" => new SetInventoryPostingSetup(Id(), Spares, Grni, Adjustment),
            _ => new CreateCustomerPostingGroup(Id(), "X", "Group X", Sni),
        };

        var error = Error(Refuse(kernel, c), "account.in-use", field);

        Assert.Equal((use, OrdersModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
        Assert.False(kernel.State<AccountState>(FinanceStreams.Account(Company, Grni))!.DirectPosting);
    }

    [Fact]
    public void OR6_GRNI_and_SNI_may_not_be_another_setups_GRNI_or_SNI_either()
    {
        var kernel = NewKernel(SparesGroup());
        var error = Error(Refuse(kernel, Setup(Spares, Sni, SparesSni, Cogs, PriceDifference)), "account.in-use", "grniAccount");
        Assert.Equal(("shipped-not-invoiced", OrdersModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));

        // The same account in the same role for another group is allowed (one GRNI account for several groups).
        Run(kernel, Setup(Spares, Grni, Sni, Cogs, PriceDifference));
    }

    [Fact]
    public async Task OR7_an_account_once_named_stays_protected_the_uses_row_is_append_only()
    {
        var kernel = NewKernel([.. SparesGroup(), Setup(Spares, SparesGrni, SparesSni, Cogs, PriceDifference)]);

        var uses = await AccountUses(kernel);
        Assert.Contains(uses, u => u.Account == Grni && u.Use == "grni" && u.Owner == OrdersModule.ModuleName);
        Assert.Contains(uses, u => u.Account == SparesGrni && u.Use == "grni" && u.Owner == OrdersModule.ModuleName);
        Assert.Contains(uses, u => u.Account == SparesSni && u.Use == "shipped-not-invoiced" && u.Owner == OrdersModule.ModuleName);
        Assert.NotNull(kernel.State<OrderAccountUsesRow>(OrderStreams.AccountUses(Company)));

        // Only COGS changes from here on; the uses row keeps every account it ever listed.
        Run(kernel, Setup(Spares, SparesGrni, SparesSni, Adjustment, Adjustment));
        var after = await AccountUses(kernel);
        Assert.Equal(
            uses.Where(u => u.Owner == OrdersModule.ModuleName).Select(u => u.Account + "/" + u.Use).Order(StringComparer.Ordinal),
            after.Where(u => u.Owner == OrdersModule.ModuleName).Select(u => u.Account + "/" + u.Use).Order(StringComparer.Ordinal));
    }

    // --- Decision 9 and OR206: the Estonian pack's accounts and GOODS row ---------------------------------------------

    [Fact]
    public void Decision9_the_pack_creates_2110_and_1510_without_direct_posting_and_sets_GOODS_to_them_with_4000()
    {
        var kernel = BooksKernel();

        var grni = kernel.State<AccountState>(FinanceStreams.Account(Company, Grni));
        Assert.NotNull(grni);
        Assert.Equal((GrniName, AccountCategory.Liability, false), (grni.Name, grni.Category, grni.DirectPosting));
        var sni = kernel.State<AccountState>(FinanceStreams.Account(Company, Sni));
        Assert.NotNull(sni);
        Assert.Equal((SniName, AccountCategory.Asset, false), (sni.Name, sni.Category, sni.DirectPosting));

        var setup = SetupOf(kernel, Goods);
        Assert.NotNull(setup);
        Assert.Equal((Grni, Sni, Adjustment, Adjustment), (setup.GrniAccount, setup.ShippedNotInvoicedAccount, setup.CogsAccount, setup.PriceDifferenceAccount));
        Assert.True(EstonianSetup.Version > 12, "The order accounts and the GOODS order row come in a new pack version.");
    }
}
