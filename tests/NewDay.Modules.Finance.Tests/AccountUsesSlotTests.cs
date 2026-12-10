using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/inventory.md "Protected accounts (account.uses)" and ADR 0032 item 4, Finance's side (INV32, INV33): Finance
/// declares the chained slot <see cref="FinanceSlots.AccountUses"/>, fills it with the accounts its own setups name, and
/// refuses with the one generic code <c>account.in-use</c> (args <c>use</c>, <c>owner</c>):
/// <list type="bullet">
/// <item>turning direct posting back on for an account another module lists with a use that requires no direct posting;</item>
/// <item>naming, in its posting groups, general posting setup and tax categories, an account another module lists.</item>
/// </list>
/// Finance never references Inventory: these tests stand a test module in for it.
/// </summary>
public sealed class AccountUsesSlotTests
{
    private const string Owner = "stock-test";

    /// <summary>A module that lists <paramref name="uses"/> in the slot, as Inventory or Payments do.</summary>
    private sealed class Protecting(params AccountUse[] uses) : IModule
    {
        public string Name => Owner;

        public void Register(IModuleBuilder builder) => builder.Provide(FinanceSlots.AccountUses, new Provider(uses));

        private sealed class Provider(AccountUse[] uses) : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
        {
            public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads) => [.. previous, .. uses];
        }
    }

    private static readonly AccountUse Inventory1500 = new("1500", "inventory", Owner, NoDirectPosting: true);

    private static Scenario Books(params IModule[] more) => WithCompany(more)
        .GivenExecuted(
            NewAccount("1200"),
            new CreateAccount(Id(), "1500", "Stock", AccountCategory.Asset, DirectPosting: false),
            NewAccount("2410", AccountCategory.Liability),
            NewAccount("3000", AccountCategory.Income),
            NewAccount("4000", AccountCategory.Expense),
            new CreateProductPostingGroup(Id(), "GOODS", "Goods"));

    private static CreateTaxCategory Category(string? payable = "2410", string? deductible = null, string? reverseCharge = null, string code = "STANDARD") =>
        new(Id(), code, "Standard", TaxTreatment.Normal, [new TaxRate(new DateOnly(2026, 1, 1), 24m)], new TaxPointRule(TaxPointBasis.EarliestOfSupplyAndPayment), payable, deductible, reverseCharge);

    private static void AssertInUse(ScenarioResult result, string field, string use = "inventory", string owner = Owner)
    {
        result.ThenRefused("account.in-use", field);
        var error = Error(result, "account.in-use");
        Assert.NotNull(error.Args);
        Assert.Equal((use, owner), (error.Args["use"], error.Args["owner"]));
        Assert.Equal("1500", error.Args["account"]);
    }

    // --- direct posting ---------------------------------------------------------------------------------------------

    [Fact]
    public void INV32_an_account_listed_as_inventory_cannot_be_turned_back_to_direct_posting()
    {
        var result = Books(new Protecting(Inventory1500)).When(new UpdateAccount(Id(), "1500", DirectPosting: true));
        AssertInUse(result, "directPosting");
        Assert.False(result.Kernel.State<AccountState>(FinanceStreams.Account(Company, "1500"))!.DirectPosting);
    }

    [Fact]
    public void Without_a_protecting_use_the_same_account_may_be_turned_to_direct_posting()
    {
        var result = Books().When(new UpdateAccount(Id(), "1500", DirectPosting: true));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void A_use_that_does_not_require_no_direct_posting_does_not_block_turning_it_on()
    {
        // A payment setup's write-off account is listed, but such accounts may allow direct posting.
        var result = Books(new Protecting(new AccountUse("1500", "write-off-losses", "payments"))).When(new UpdateAccount(Id(), "1500", DirectPosting: true));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Fact]
    public void An_inventory_account_can_still_be_renamed_or_blocked_unchanged_in_direct_posting()
    {
        var result = Books(new Protecting(Inventory1500)).When(new UpdateAccount(Id(), "1500", Name: "Stock on hand", DirectPosting: false));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- setups refuse a protected account ---------------------------------------------------------------------------

    public static TheoryData<string, string> Setups() => new()
    {
        { "customer-group", "receivablesAccount" },
        { "customer-group-update", "receivablesAccount" },
        { "vendor-group", "payablesAccount" },
        { "vendor-group-update", "payablesAccount" },
        { "general-setup-purchase", "purchaseAccount" },
        { "general-setup-sales", "salesAccount" },
        { "tax-payable", "payableAccount" },
        { "tax-deductible", "deductibleAccount" },
        { "tax-reverse-charge", "reverseChargePayableAccount" },
        { "tax-update", "payableAccount" },
    };

    [Theory]
    [MemberData(nameof(Setups))]
    public void INV32_finance_setups_refuse_an_account_another_module_lists(string setup, string field)
    {
        var scenario = Books(new Protecting(Inventory1500)).GivenExecuted(
            new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"),
            new CreateVendorPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"),
            Category());

        Command command = setup switch
        {
            "customer-group" => new CreateCustomerPostingGroup(Id(), "X", "Group X", "1500"),
            "customer-group-update" => new UpdateCustomerPostingGroup(Id(), "DOMESTIC", ReceivablesAccount: "1500"),
            "vendor-group" => new CreateVendorPostingGroup(Id(), "X", "Group X", "1500"),
            "vendor-group-update" => new UpdateVendorPostingGroup(Id(), "DOMESTIC", PayablesAccount: "1500"),
            "general-setup-purchase" => new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "3000", "1500"),
            "general-setup-sales" => new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "1500", "4000"),
            "tax-payable" => Category(payable: "1500", code: "T2"),
            "tax-deductible" => Category(deductible: "1500", code: "T2"),
            "tax-reverse-charge" => Category(reverseCharge: "1500", code: "T2"),
            _ => new UpdateTaxCategory(Id(), "STANDARD", PayableAccount: "1500"),
        };

        AssertInUse(scenario.When(command), field);
    }

    [Fact]
    public void Finance_may_name_its_own_account_in_several_of_its_setups()
    {
        // Two customer groups on one receivables account, and the same revenue account in two rows, stay allowed:
        // only another module's use refuses.
        var result = Books()
            .GivenExecuted(new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"), new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "3000", "4000"))
            .When(new CreateCustomerPostingGroup(Id(), "EU", "EU customers", "1200"), new SetGeneralPostingSetup(Id(), "EU", "GOODS", "3000", "4000"));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- Finance fills the slot --------------------------------------------------------------------------------------

    [Fact]
    public async Task Finance_lists_the_accounts_its_setups_name_with_itself_as_owner()
    {
        var result = Books()
            .GivenExecuted(
                new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"),
                new CreateVendorPostingGroup(Id(), "DOMESTIC", "Domestic", "4000"),
                new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "3000", "4000"))
            .When(Category());

        var uses = await result.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), TestContext.Current.CancellationToken);

        Assert.Contains(uses, u => (u.Account, u.Use, u.Owner) == ("1200", "receivables", FinanceModule.ModuleName));
        Assert.Contains(uses, u => u.Account == "2410" && u.Owner == FinanceModule.ModuleName);
        Assert.Contains(uses, u => u.Account == "3000" && u.Owner == FinanceModule.ModuleName);
        Assert.Contains(uses, u => u.Account == "4000" && u.Owner == FinanceModule.ModuleName);
        Assert.DoesNotContain(uses, u => u.Account == "1500");
    }

    [Fact]
    public async Task The_slot_is_empty_for_a_company_without_setups()
    {
        var result = Books().When(NewAccount("1600"));
        var uses = await result.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), TestContext.Current.CancellationToken);
        Assert.Empty(uses);
    }

    [Fact]
    public async Task Changing_a_customer_groups_receivables_account_moves_its_use()
    {
        var result = Books()
            .GivenExecuted(NewAccount("1210"), new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic", "1200"))
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", ReceivablesAccount: "1210"));

        var uses = await result.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Provide(FinanceSlots.AccountUses, Company), TestContext.Current.CancellationToken);
        Assert.Contains(uses, u => (u.Account, u.Use, u.Owner) == ("1210", "receivables", FinanceModule.ModuleName));
        Assert.DoesNotContain(uses, u => (u.Account, u.Use, u.Owner) == ("1200", "receivables", FinanceModule.ModuleName));
    }

    [Fact]
    public void The_slot_is_declared_by_finance_as_a_chained_slot_named_account_uses()
    {
        Assert.Equal("account.uses", FinanceSlots.AccountUses.Name);
        Assert.Equal(SlotMode.Chained, FinanceSlots.AccountUses.Mode);
        Assert.Empty(FinanceSlots.AccountUses.Initial(Company));
    }

    [Fact]
    public void The_in_use_code_is_a_finance_error_code() =>
        Assert.Equal("account.in-use", FinanceErrors.AccountInUse);
}
