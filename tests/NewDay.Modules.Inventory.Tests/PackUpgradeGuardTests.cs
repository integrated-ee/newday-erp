using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// INV19a, more cases (review of PR #457): a company on pack 11 whose 1500 or 4000 the tenant changed upgrades to pack 12.
/// The upgrade commits, leaves both accounts as they are, sets nothing up for GOODS, and the setup page shows
/// <c>inventory.setup-not-applied</c>. The control: a 1500 that still has the pack's name and category and no use, but
/// already has direct posting off, gets the GOODS setup.
/// </summary>
public sealed class PackUpgradeGuardTests
{
    private static InventoryPostingSetupState? SetupOf(InMemoryKernel kernel, string group) =>
        kernel.State<InventoryPostingSetupState>(InventoryStreams.PostingSetup(Company, group));

    /// <summary>A company on the older pack, after <paramref name="changes"/>, with W and SHOP; the older pack still active.</summary>
    private static (InMemoryKernel Kernel, OlderEstonianPack Older) OnOlderPack(params Command[] changes)
    {
        var older = new OlderEstonianPack();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. TestModules(), older]));
        Run(kernel, NewCompany());
        Run(kernel, ApplyPack());
        Assert.True(kernel.State<AccountState>(FinanceStreams.Account(Company, InventoryAccount))!.DirectPosting, "Test setup: on pack 11, 1500 allows direct posting.");
        foreach (var change in changes)
        {
            Run(kernel, change);
        }

        Run(kernel, Item(W, "Widget", "PCS"));
        Run(kernel, ShopLocation());
        return (kernel, older);
    }

    private static Command[] Changes(string change) => change switch
    {
        "1500-renamed-no-direct-posting" => [new UpdateAccount(Id(), InventoryAccount, Name: "Prepayments", DirectPosting: false)],
        "1500-receivables-no-direct-posting" =>
        [
            new CreateCustomerPostingGroup(Id(), "X", "Group X", InventoryAccount),
            new UpdateAccount(Id(), InventoryAccount, DirectPosting: false),
        ],
        "4000-blocked" => [new UpdateAccount(Id(), Adjustment, Blocked: true)],
        "4000-no-direct-posting" => [new UpdateAccount(Id(), Adjustment, DirectPosting: false)],
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };

    public static TheoryData<string, string> ChangedAccounts() => new()
    {
        { "1500-renamed-no-direct-posting", InventoryAccount },
        { "1500-receivables-no-direct-posting", InventoryAccount },
        { "4000-blocked", Adjustment },
        { "4000-no-direct-posting", Adjustment },
    };

    [Theory]
    [MemberData(nameof(ChangedAccounts))]
    public async Task INV19a_a_changed_1500_or_4000_upgrade_commits_sets_nothing_up_and_the_setup_page_warns(string change, string account)
    {
        var (kernel, older) = OnOlderPack(Changes(change));
        var inventory = FinanceStreams.Account(Company, InventoryAccount);
        var adjustment = FinanceStreams.Account(Company, Adjustment);
        var inventoryBefore = KernelJson.Canonical(kernel.State<AccountState>(inventory));
        var versions = (kernel.Load(inventory).Version, kernel.Load(adjustment).Version);

        older.Active = false;
        var upgrade = Run(kernel, ApplyPack());

        Assert.DoesNotContain(upgrade.Steps, s => s.Command is SetInventoryPostingSetup { ProductGroup: Goods });
        Assert.DoesNotContain(upgrade.Steps, s => s.Command is UpdateAccount { No: InventoryAccount or Adjustment });
        Assert.Equal(versions, (kernel.Load(inventory).Version, kernel.Load(adjustment).Version));
        Assert.Equal(inventoryBefore, KernelJson.Canonical(kernel.State<AccountState>(inventory)));
        Assert.Null(SetupOf(kernel, Goods));

        var warnings = await All<InventorySetupWarningRow>(kernel, InventoryReadNames.SetupWarnings);
        // From At(11) the upgrade also brings PRODUCTS (v17), which a changed 4000 stops as well; only GOODS is this test's.
        var warning = Assert.Single(warnings, w => w.Code == "inventory.setup-not-applied" && w.Args["productGroup"] == Goods);
        Assert.Equal(account, warning.Args["account"]);

        Error(Refuse(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 5m))), "inventory.setup-missing");
    }

    [Fact]
    public async Task INV19a_control_1500_with_the_packs_name_and_no_use_but_direct_posting_already_off_gets_the_GOODS_setup()
    {
        var (kernel, older) = OnOlderPack(new UpdateAccount(Id(), InventoryAccount, DirectPosting: false));
        var inventory = FinanceStreams.Account(Company, InventoryAccount);
        var version = kernel.Load(inventory).Version;

        older.Active = false;
        var upgrade = Run(kernel, ApplyPack());

        Assert.Contains(upgrade.Steps, s => s.Command is SetInventoryPostingSetup { ProductGroup: Goods });
        var setup = SetupOf(kernel, Goods);
        Assert.NotNull(setup);
        Assert.Equal((InventoryAccount, Adjustment), (setup.InventoryAccount, setup.AdjustmentAccount));
        // Step 1's guard needs an account that still allows direct posting, so 1500 itself is not touched again.
        Assert.Equal(version, kernel.Load(inventory).Version);
        Assert.False(kernel.State<AccountState>(inventory)!.DirectPosting);

        var warnings = await All<InventorySetupWarningRow>(kernel, InventoryReadNames.SetupWarnings);
        Assert.DoesNotContain(warnings, w => w.Code == "inventory.setup-not-applied");
        Run(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 5m)));
        Assert.Equal(5.00m, StockBalance(kernel, W, Shop));
    }
}
