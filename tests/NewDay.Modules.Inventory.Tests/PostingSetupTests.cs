using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// docs/specs/inventory.md §2 posting setup and protected accounts, part A1: INV15–INV19a, INV32, INV33, INV33b.
/// <para>
/// INV15 uses a product group SPARES rather than GOODS: the givens' pack already sets GOODS → 1500, and an inventory
/// account cannot be turned back to direct posting (INV32), so the "allows direct posting" case needs a fresh group and a
/// fresh account. The refusals are the same.
/// </para>
/// </summary>
public sealed class PostingSetupTests
{
    private const string Spares = "SPARES";

    private static Command[] SparesGroup() =>
    [
        new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
        new CreateAccount(Id(), "1540", "Spare parts stock", AccountCategory.Asset, DirectPosting: true),
        new CreateAccount(Id(), "1550", "Other stock", AccountCategory.Asset, DirectPosting: false),
    ];

    private static SetInventoryPostingSetup Setup(string group, string inventory, string adjustment) => new(Id(), group, inventory, adjustment);

    private static InventoryPostingSetupState? SetupOf(InMemoryKernel kernel, string group) =>
        kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, group));

    // --- INV15 ----------------------------------------------------------------------------------------------------

    [Fact]
    public void INV15_an_inventory_account_that_allows_direct_posting_is_refused_suggesting_account_update()
    {
        var result = Scenario.For(TestModules()).GivenExecuted([.. InventoryTestData.Books(), .. SparesGroup()])
            .When(Setup(Spares, "1540", Adjustment))
            .ThenRefused("inventory.account-allows-direct-posting", "inventoryAccount");
        Assert.Equal("account.update", Error(result.Executed, "inventory.account-allows-direct-posting").Suggestion?.Command);
        Assert.Null(SetupOf(result.Kernel, Spares));
    }

    [Theory]
    [InlineData("9999", Adjustment, "account.not-found", "inventoryAccount")]
    [InlineData("1550", NoDirectPosting, "account.no-direct-posting", "adjustmentAccount")]
    [InlineData("1550", InventoryAccount, "inventory.adjustment-is-inventory", "adjustmentAccount")]
    [InlineData("1550", "9999", "account.not-found", "adjustmentAccount")]
    public void INV15_the_setup_refuses_unknown_and_unsuitable_accounts(string inventory, string adjustment, string code, string field) =>
        Scenario.For(TestModules()).GivenExecuted([.. InventoryTestData.Books(), .. SparesGroup()])
            .When(Setup(Spares, inventory, adjustment))
            .ThenRefused(code, field);

    [Fact]
    public void INV15_an_unknown_product_group_is_refused() =>
        Scenario.For(TestModules()).GivenExecuted([.. InventoryTestData.Books(), .. SparesGroup()])
            .When(Setup("NOPE", "1550", Adjustment))
            .ThenRefused("posting.group-not-found", "productGroup");

    [Fact]
    public void INV15_a_blocked_inventory_account_is_refused() =>
        Scenario.For(TestModules()).GivenExecuted([.. InventoryTestData.Books(), .. SparesGroup(), new UpdateAccount(Id(), "1550", Blocked: true)])
            .When(Setup(Spares, "1550", Adjustment))
            .ThenRefused("account.blocked", "inventoryAccount");

    [Fact]
    public void INV15_a_valid_setup_for_a_new_group_commits_as_version_1()
    {
        var result = Scenario.For(TestModules()).GivenExecuted([.. InventoryTestData.Books(), .. SparesGroup()]).When(Setup(Spares, "1550", OtherExpense));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var state = SetupOf(result.Kernel, Spares);
        Assert.NotNull(state);
        Assert.Equal(("1550", OtherExpense), (state.InventoryAccount, state.AdjustmentAccount));
        Assert.Equal(1L, result.Kernel.Load(InventoryStreams.PostingSetup(Company, Spares)).Version);
    }

    // --- INV16, INV17 ---------------------------------------------------------------------------------------------

    [Fact]
    public void INV16_the_inventory_account_cannot_change_but_the_adjustment_account_can()
    {
        var kernel = NewKernel(new CreateAccount(Id(), "1540", "Other stock", AccountCategory.Asset, DirectPosting: false));
        var stream = InventoryStreams.PostingSetup(Company, Goods);
        var before = kernel.Load(stream).Version;

        Error(Refuse(kernel, Setup(Goods, "1540", Adjustment)), "inventory.account-locked", "inventoryAccount");

        Run(kernel, Setup(Goods, InventoryAccount, OtherExpense));
        var state = SetupOf(kernel, Goods)!;
        Assert.Equal((InventoryAccount, OtherExpense), (state.InventoryAccount, state.AdjustmentAccount));
        Assert.Equal(before + 1, kernel.Load(stream).Version);
    }

    [Fact]
    public void INV16_after_the_adjustment_account_changes_a_receipt_offsets_to_the_new_one()
    {
        var kernel = NewKernel(Setup(Goods, InventoryAccount, OtherExpense));
        Run(kernel, Inv20());
        AssertLines(Assert.Single(Entries(kernel, "ST-1")).Entry, L(InventoryAccount, 125.00m, W, Main), L(OtherExpense, -125.00m));
    }

    [Fact]
    public void INV17_an_item_whose_group_has_no_setup_cannot_be_received()
    {
        var kernel = NewKernel([.. SparesGroup(), Item("X", "Spare part X", "PCS", group: Spares)]);

        var error = Error(Refuse(kernel, Receipt(Nov(2), Shop, RLine("X", 1m, 5m))), "inventory.setup-missing", "lines[0].itemNo");

        Assert.Equal(Spares, Arg(error, "productGroup"));
        Assert.Equal("inventory.set-posting-setup", error.Suggestion?.Command);
    }

    // --- INV18 ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task INV18_the_pack_sets_GOODS_to_1500_and_4000_and_protects_1500_through_account_uses()
    {
        var kernel = NewKernel();

        var setup = SetupOf(kernel, Goods);
        Assert.NotNull(setup);
        Assert.Equal((InventoryAccount, Adjustment), (setup.InventoryAccount, setup.AdjustmentAccount));
        var account = kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount));
        Assert.NotNull(account);
        Assert.Equal(("Varud", false), (account.Name, account.DirectPosting));

        var uses = await kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), Ct);
        Assert.Contains(new AccountUse(InventoryAccount, "inventory", InventoryModule.ModuleName, NoDirectPosting: true), uses);
        Assert.All(uses.Where(u => u.Owner == InventoryModule.ModuleName), u => Assert.True(u.NoDirectPosting, $"Inventory lists {u.Account} as {u.Use} without NoDirectPosting."));
        Assert.Contains(uses, u => u.Account == "1200" && u.Use == "receivables" && u.Owner == FinanceModule.ModuleName);
    }

    [Fact]
    public async Task INV18_an_account_once_named_as_inventory_stays_protected()
    {
        // The account-uses row is append-only: SPARES' 1550 stays listed even after it is no longer in use by any stock.
        var kernel = NewKernel([.. SparesGroup(), Setup(Spares, "1550", Adjustment)]);
        var uses = await kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), Ct);
        Assert.Contains(new AccountUse("1550", "inventory", InventoryModule.ModuleName, NoDirectPosting: true), uses);
        Assert.NotNull(kernel.State<InventoryAccountUsesRow>(InventoryStreams.AccountUses(Company)));
    }

    // --- INV19, INV19a: the pack upgrade --------------------------------------------------------------------------

    private const string AccountUpdateStep = "account-update:1500:no-direct-posting";
    private const string GoodsSetupStep = "inventory-setup:GOODS";

    [Fact]
    public void INV19_the_pack_has_the_guarded_account_update_step_and_the_GOODS_setup_step()
    {
        var keys = EstonianSetup.Pack.Steps.Select(s => s.Key).ToArray();
        Assert.Contains(AccountUpdateStep, keys);
        Assert.Contains(GoodsSetupStep, keys);
        Assert.True(Array.IndexOf(keys, AccountUpdateStep) < Array.IndexOf(keys, GoodsSetupStep), "1500 is set to no direct posting before GOODS names it.");
    }

    [Fact]
    public async Task INV19_upgrading_turns_1500_off_sets_GOODS_and_the_opening_receipt_converts_the_legacy_balance()
    {
        var older = new OlderPack();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. TestModules(), older]));
        Run(kernel, NewCompany());
        Run(kernel, ApplyPack());
        Assert.True(kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount))!.DirectPosting, "Test setup: on the older pack 1500 allows direct posting.");
        Run(kernel, new PostJournal(Id(), Nov(1), "Stock count 2025", [new JournalLineInput(InventoryAccount, 300.00m), new JournalLineInput(OpeningBalances, -300.00m)]));
        Run(kernel, Item(W, "Widget", "PCS"));
        Run(kernel, MainLocation());

        older.Active = false;
        var upgrade = Run(kernel, ApplyPack());

        Assert.Contains(upgrade.Steps, s => s.Command is UpdateAccount { No: InventoryAccount, DirectPosting: false });
        var account = kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount))!;
        Assert.False(account.DirectPosting);
        Assert.Equal(2L, account.Version);
        var setup = SetupOf(kernel, Goods);
        Assert.NotNull(setup);
        Assert.Equal((InventoryAccount, Adjustment), (setup.InventoryAccount, setup.AdjustmentAccount));

        var before = await View<InventoryPostingSetupView>(kernel, InventoryReadNames.PostingSetup, Goods);
        Assert.Equal(300.00m, before.UnreferencedBalance);
        var warning = Assert.Single(before.Warnings, w => w.Code == "inventory.unreferenced-balance");
        Assert.Equal(300.00m, NumberArg(warning, "balance"));

        Run(kernel, OpeningReceipt(Nov(2), Main, RLine(W, 24m, 12.50m, A01)));
        AssertLines(Assert.Single(Entries(kernel, "ST-1")).Entry, L(InventoryAccount, 300.00m, W, Main), L(InventoryAccount, -300.00m));

        var after = await View<InventoryPostingSetupView>(kernel, InventoryReadNames.PostingSetup, Goods);
        Assert.Equal(0.00m, after.UnreferencedBalance);
        Assert.DoesNotContain(after.Warnings, w => w.Code == "inventory.unreferenced-balance");
        Assert.Equal(300.00m, StockBalance(kernel, W, Main));
        Assert.Equal(300.00m, Balance(kernel, InventoryAccount));

        var journal = Refuse(kernel, new PostJournal(Id(), Nov(3), "Manual stock", [new JournalLineInput(InventoryAccount, 10m), new JournalLineInput(OpeningBalances, -10m)]));
        Assert.Contains(journal.Errors, e => e.Code == "account.no-direct-posting");
    }

    [Theory]
    [InlineData("renamed")]
    [InlineData("recategorised")]
    [InlineData("customer-group")]
    public async Task INV19a_a_changed_1500_is_left_alone_GOODS_is_not_set_up_and_the_setup_page_warns(string change)
    {
        var older = new OlderPack();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. TestModules(), older]));
        Run(kernel, NewCompany());
        Run(kernel, ApplyPack());
        Run(kernel, change switch
        {
            "renamed" => new UpdateAccount(Id(), InventoryAccount, Name: "Prepayments"),
            "recategorised" => new UpdateAccount(Id(), InventoryAccount, Category: AccountCategory.Liability),
            _ => new CreateCustomerPostingGroup(Id(), "X", "Group X", InventoryAccount),
        });
        Run(kernel, Item(W, "Widget", "PCS"));
        Run(kernel, ShopLocation());
        var account = FinanceStreams.Account(Company, InventoryAccount);
        var version = kernel.Load(account).Version;

        older.Active = false;
        var upgrade = Run(kernel, ApplyPack());

        Assert.DoesNotContain(upgrade.Steps, s => s.Command is UpdateAccount { No: InventoryAccount });
        Assert.DoesNotContain(upgrade.Steps, s => s.Command is SetInventoryPostingSetup);
        Assert.Equal(version, kernel.Load(account).Version);
        Assert.True(kernel.State<AccountState>(account)!.DirectPosting);
        Assert.Null(SetupOf(kernel, Goods));

        var warnings = await All<InventorySetupWarningRow>(kernel, InventoryReadNames.SetupWarnings);
        var warning = Assert.Single(warnings, w => w.Code == "inventory.setup-not-applied");
        Assert.Equal((Goods, InventoryAccount), (warning.Args["productGroup"], warning.Args["account"]));

        Error(Refuse(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 5m))), "inventory.setup-missing");

        // Applying the same pack again changes nothing.
        var log = kernel.Log.Count;
        kernel.Execute(TestContexts.Default, CommandPlan.Of(ApplyPack()));
        Assert.Equal(version, kernel.Load(account).Version);
        Assert.Null(SetupOf(kernel, Goods));
        Assert.Equal(log, kernel.Log.Count);
    }

    /// <summary>
    /// Stands in for the Estonian pack before inventory (version − 1): 1500 Varud allows direct posting, and neither the
    /// guarded account update nor the GOODS setup exists. Turn <see cref="Active"/> off to "install" the new version.
    /// </summary>
    private sealed class OlderPack : IModule
    {
        public bool Active { get; set; } = true;

        public string Name => "ee-before-inventory";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(this));

        private static SetupPack Build()
        {
            var steps = EstonianSetup.Pack.Steps
                .Where(s => s.Key is not AccountUpdateStep and not GoodsSetupStep)
                .Select(s => s.Key == "account:" + InventoryAccount
                    ? s with { Create = id => new CreateAccount(id, InventoryAccount, "Varud", AccountCategory.Asset, DirectPosting: true) }
                    : s)
                .ToArray();
            return new SetupPack(EstonianLocalizationModule.PackCode, EstonianSetup.Version - 1, EstonianLocalizationModule.PackCode, steps);
        }

        private sealed class Supplier(OlderPack owner) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            private static readonly SetupPack Pack = Build();

            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                owner.Active && request.PackCode == Pack.Code ? Pack : previous;
        }
    }

    // --- INV32, INV33, INV33b: account.in-use ----------------------------------------------------------------------

    [Fact]
    public void INV32_1500_cannot_be_turned_back_to_direct_posting()
    {
        var kernel = NewKernel();
        var error = Error(Refuse(kernel, new UpdateAccount(Id(), InventoryAccount, DirectPosting: true)), "account.in-use", "directPosting");
        Assert.Equal(("inventory", InventoryModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
        Assert.False(kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount))!.DirectPosting);
    }

    [Fact]
    public void INV32_1500_can_still_be_renamed()
    {
        var kernel = NewKernel();
        Run(kernel, new UpdateAccount(Id(), InventoryAccount, Name: "Varud (kaubad)"));
        Assert.Equal("Varud (kaubad)", kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount))!.Name);
    }

    public static TheoryData<string, string> Inv32Setups() => new()
    {
        { "customer-group", "receivablesAccount" },
        { "vendor-group", "payablesAccount" },
        { "general-setup", "purchaseAccount" },
        { "general-setup-sales", "salesAccount" },
        { "tax-category", "payableAccount" },
        { "tax-category-deductible", "deductibleAccount" },
    };

    [Theory]
    [MemberData(nameof(Inv32Setups))]
    public void INV32_finance_setups_refuse_naming_the_inventory_account(string setup, string field)
    {
        Command command = setup switch
        {
            "customer-group" => new CreateCustomerPostingGroup(Id(), "X", "Group X", InventoryAccount),
            "vendor-group" => new CreateVendorPostingGroup(Id(), "X", "Group X", InventoryAccount),
            "general-setup" => new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Goods, "3000", InventoryAccount),
            "general-setup-sales" => new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, Goods, InventoryAccount, Adjustment),
            "tax-category" => TaxCategory(payable: InventoryAccount),
            _ => TaxCategory(deductible: InventoryAccount),
        };

        var error = Error(Refuse(NewKernel(), command), "account.in-use", field);
        Assert.Equal(("inventory", InventoryModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
    }

    private static CreateTaxCategory TaxCategory(string? payable = null, string? deductible = null) =>
        new(Id(), "T-TEST", "Test rate", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 24m)], new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment), payable, deductible);

    [Fact]
    public void INV33_an_inventory_account_with_another_use_is_refused_naming_that_use()
    {
        var kernel = NewKernel(new CreateProductPostingGroup(Id(), Spares, "Spare parts"));
        var error = Error(Refuse(kernel, Setup(Spares, "1200", Adjustment)), "account.in-use", "inventoryAccount");
        Assert.Equal(("receivables", FinanceModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
        Assert.Null(SetupOf(kernel, Spares));
    }

    [Theory]
    [InlineData("6890", "write-off-losses")]
    [InlineData("6990", "realised-exchange-losses")]
    public void INV33b_an_account_of_the_payment_setup_cannot_become_an_inventory_account(string account, string use)
    {
        var kernel = NewKernel(
            new CreateProductPostingGroup(Id(), Spares, "Spare parts"),
            new CreateAccount(Id(), "6890", "Write-off losses", AccountCategory.Expense),
            new CreateAccount(Id(), "6990", "Exchange losses", AccountCategory.Expense),
            new SetPaymentSetup(Id(), RealizedLossesAccount: "6990", WriteOffLossesAccount: "6890"),
            new UpdateAccount(Id(), "6890", DirectPosting: false),
            new UpdateAccount(Id(), "6990", DirectPosting: false));

        var error = Error(Refuse(kernel, Setup(Spares, account, Adjustment)), "account.in-use", "inventoryAccount");
        Assert.Equal((use, PaymentsModule.ModuleName), (Arg(error, "use"), Arg(error, "owner")));
        Assert.Null(SetupOf(kernel, Spares));
    }
}
