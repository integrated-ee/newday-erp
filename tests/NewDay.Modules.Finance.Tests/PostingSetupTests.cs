using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Customer posting groups, the general posting setup, and the account lookups posting handlers use.</summary>
public sealed class PostingSetupTests
{
    /// <summary>Accounts 1200 and 1210 (receivables), 3000 (revenue), 4000 (expense).</summary>
    private static Scenario WithAccounts(params IModule[] more) => WithCompany(more)
        .GivenExecuted(
            NewAccount("1200"),
            NewAccount("1210"),
            NewAccount("3000", AccountCategory.Income),
            NewAccount("4000", AccountCategory.Expense));

    /// <summary>Accounts plus customer group DOMESTIC and product groups SERVICES and GOODS.</summary>
    private static Scenario WithGroups(params IModule[] more) => WithAccounts(more)
        .GivenExecuted(
            Domestic(),
            new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
            new CreateProductPostingGroup(Id(), "GOODS", "Goods"));

    private static CreateCustomerPostingGroup Domestic(string? receivables = "1200") =>
        new(Id(), "DOMESTIC", "Domestic customers", receivables);

    // --- posting.create-customer-group --------------------------------------------------------

    [Fact]
    public void Creating_a_customer_posting_group_emits_it_at_version_1() =>
        WithAccounts()
            .When(Domestic())
            .ThenEventsIn(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupCreated("DOMESTIC", "Domestic customers", "1200"))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1200", 1));

    [Fact]
    public void A_customer_posting_group_may_be_created_without_a_receivables_account() =>
        WithAccounts()
            .When(Domestic(receivables: null))
            .ThenEvents(new CustomerPostingGroupCreated("DOMESTIC", "Domestic customers", null))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", null, 1));

    [Theory]
    [InlineData("")]
    [InlineData("domestic")]
    [InlineData("DOM ESTIC")]
    public void A_malformed_posting_group_code_is_refused(string code) =>
        WithAccounts()
            .When(new CreateCustomerPostingGroup(Id(), code, "Domestic customers", "1200"))
            .ThenRefused("posting.code-invalid", "code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_customer_posting_group_needs_a_description(string description) =>
        WithAccounts()
            .When(new CreateCustomerPostingGroup(Id(), "DOMESTIC", description, "1200"))
            .ThenRefused("posting.description-required", "description");

    [Fact]
    public void Creating_an_existing_customer_posting_group_is_refused_and_suggests_updating_it()
    {
        var result = WithAccounts()
            .GivenExecuted(Domestic())
            .When(Domestic())
            .ThenRefused("posting.group-duplicate", "code");

        Assert.Equal("posting.update-customer-group", Error(result, "posting.group-duplicate").Suggestion?.Command);
    }

    [Fact]
    public void A_customer_posting_group_with_a_missing_receivables_account_is_refused_and_suggests_creating_it()
    {
        var result = WithAccounts()
            .When(Domestic(receivables: "9999"))
            .ThenRefused("account.not-found", "receivablesAccount");

        Assert.Equal("account.create", Error(result, "account.not-found").Suggestion?.Command);
    }

    // --- posting.update-customer-group --------------------------------------------------------

    [Fact]
    public void Changing_the_receivables_account_emits_the_whole_new_version() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", ReceivablesAccount: "1210"))
            .ThenEvents(new CustomerPostingGroupUpdated("DOMESTIC", 2, "Domestic customers", "1210"))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1210", 2));

    [Fact]
    public void Changing_the_description_keeps_the_receivables_account() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", Description: "Customers at home"))
            .ThenEvents(new CustomerPostingGroupUpdated("DOMESTIC", 2, "Customers at home", "1200"));

    [Fact]
    public void Filling_in_a_missing_receivables_account_later_is_a_change() =>
        WithAccounts()
            .GivenExecuted(Domestic(receivables: null))
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", ReceivablesAccount: "1200"))
            .ThenEvents(new CustomerPostingGroupUpdated("DOMESTIC", 2, "Domestic customers", "1200"));

    [Fact]
    public void A_customer_posting_group_update_that_changes_nothing_emits_nothing() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"))
            .ThenNoEvents()
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1200", 1));

    [Fact]
    public void Updating_a_missing_customer_posting_group_is_refused_and_suggests_creating_it()
    {
        var result = WithAccounts()
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", Description: "Domestic"))
            .ThenRefused("posting.group-not-found", "code");

        Assert.Equal("posting.create-customer-group", Error(result, "posting.group-not-found").Suggestion?.Command);
    }

    [Fact]
    public void Updating_to_a_missing_receivables_account_is_refused() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", ReceivablesAccount: "9999"))
            .ThenRefused("account.not-found", "receivablesAccount");

    [Fact]
    public void An_update_cannot_empty_the_description() =>
        WithAccounts()
            .GivenExecuted(Domestic())
            .When(new UpdateCustomerPostingGroup(Id(), "DOMESTIC", Description: " "))
            .ThenRefused("posting.description-required", "description");

    // --- posting.set-general-setup ------------------------------------------------------------

    [Fact]
    public void Setting_a_new_general_posting_setup_row_emits_version_1() =>
        WithGroups()
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", SalesAccount: "3000"))
            .ThenEventsIn(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"), new GeneralPostingSetupSet("DOMESTIC", "SERVICES", 1, "3000", null))
            .ThenState(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"), new GeneralPostingSetupState("DOMESTIC", "SERVICES", "3000", null, 1));

    [Fact]
    public void Setting_a_row_again_replaces_it_and_a_null_account_means_not_set_up() =>
        // Replace semantics, unlike the update commands: null clears the sales account.
        WithGroups()
            .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", SalesAccount: "3000"))
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", PurchaseAccount: "4000"))
            .ThenEvents(new GeneralPostingSetupSet("DOMESTIC", "SERVICES", 2, null, "4000"))
            .ThenState(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"), new GeneralPostingSetupState("DOMESTIC", "SERVICES", null, "4000", 2));

    [Fact]
    public void Setting_a_row_to_the_values_it_already_has_emits_nothing() =>
        WithGroups()
            .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"))
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"))
            .ThenNoEvents();

    [Theory]
    [InlineData("domestic", "SERVICES", "businessGroup")]
    [InlineData("", "SERVICES", "businessGroup")]
    [InlineData("DOMESTIC", "services", "productGroup")]
    [InlineData("DOMESTIC", "", "productGroup")]
    public void A_malformed_posting_setup_group_code_is_refused(string business, string product, string field) =>
        WithGroups()
            .When(new SetGeneralPostingSetup(Id(), business, product, "3000"))
            .ThenRefused("posting.code-invalid", field);

    [Theory]
    [InlineData("9999", null, "salesAccount")]
    [InlineData(null, "9999", "purchaseAccount")]
    public void A_posting_setup_row_naming_a_missing_account_is_refused(string? sales, string? purchase, string field) =>
        WithGroups()
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", sales, purchase))
            .ThenRefused("account.not-found", field);

    // --- PostingSetup.ReceivablesAccount ------------------------------------------------------

    [Fact]
    public void The_receivables_lookup_returns_the_group_account() =>
        WithAccounts(new TestPostModule())
            .GivenExecuted(Domestic())
            .When(new LookupReceivables(Id(), "DOMESTIC"))
            .ThenEvents(new AccountLookedUp("1200"));

    [Fact]
    public void The_receivables_lookup_of_a_missing_group_points_at_the_callers_field_and_suggests_creating_the_group() =>
        AssertLookupRefused(
            WithAccounts(new TestPostModule()).When(new LookupReceivables(Id(), "DOMESTIC")),
            "setup.missing-posting-group",
            TestPostModule.CustomerGroupField,
            "posting.create-customer-group");

    [Fact]
    public void The_receivables_lookup_of_a_group_without_an_account_suggests_updating_the_group() =>
        // Spec V6: the setup exists but is incomplete.
        AssertLookupRefused(
            WithAccounts(new TestPostModule()).GivenExecuted(Domestic(receivables: null)).When(new LookupReceivables(Id(), "DOMESTIC")),
            "setup.missing-account",
            TestPostModule.CustomerGroupField,
            "posting.update-customer-group");

    [Fact]
    public void The_receivables_lookup_refuses_a_blocked_account_and_suggests_updating_it() =>
        AssertLookupRefused(
            WithAccounts(new TestPostModule())
                .GivenExecuted(Domestic(), new UpdateAccount(Id(), "1200", Blocked: true))
                .When(new LookupReceivables(Id(), "DOMESTIC")),
            "account.blocked",
            TestPostModule.CustomerGroupField,
            "account.update");

    // --- PostingSetup.SalesAccount / PurchaseAccount ------------------------------------------

    [Fact]
    public void The_sales_lookup_returns_the_rows_sales_account() =>
        WithGroups(new TestPostModule())
            .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"))
            .When(new LookupSales(Id(), "DOMESTIC", "SERVICES"))
            .ThenEvents(new AccountLookedUp("3000"));

    [Fact]
    public void The_purchase_lookup_returns_the_rows_purchase_account() =>
        WithGroups(new TestPostModule())
            .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"))
            .When(new LookupPurchase(Id(), "DOMESTIC", "SERVICES"))
            .ThenEvents(new AccountLookedUp("4000"));

    [Fact]
    public void The_sales_lookup_of_a_missing_row_suggests_setting_up_the_row() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule())
                .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "3000", "4000"))
                .When(new LookupSales(Id(), "DOMESTIC", "SERVICES")),
            "setup.missing-posting-setup",
            TestPostModule.ProductGroupField,
            "posting.set-general-setup");

    [Fact]
    public void The_purchase_lookup_of_a_missing_row_suggests_setting_up_the_row() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule()).When(new LookupPurchase(Id(), "DOMESTIC", "SERVICES")),
            "setup.missing-posting-setup",
            TestPostModule.ProductGroupField,
            "posting.set-general-setup");

    [Fact]
    public void The_sales_lookup_of_a_row_without_a_sales_account_suggests_setting_up_the_row() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule())
                .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", PurchaseAccount: "4000"))
                .When(new LookupSales(Id(), "DOMESTIC", "SERVICES")),
            "setup.missing-account",
            TestPostModule.ProductGroupField,
            "posting.set-general-setup");

    [Fact]
    public void The_purchase_lookup_of_a_row_without_a_purchase_account_suggests_setting_up_the_row() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule())
                .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", SalesAccount: "3000"))
                .When(new LookupPurchase(Id(), "DOMESTIC", "SERVICES")),
            "setup.missing-account",
            TestPostModule.ProductGroupField,
            "posting.set-general-setup");

    [Fact]
    public void The_sales_lookup_refuses_a_blocked_account() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule())
                .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"), new UpdateAccount(Id(), "3000", Blocked: true))
                .When(new LookupSales(Id(), "DOMESTIC", "SERVICES")),
            "account.blocked",
            TestPostModule.ProductGroupField,
            "account.update");

    [Fact]
    public void The_purchase_lookup_refuses_a_blocked_account() =>
        AssertLookupRefused(
            WithGroups(new TestPostModule())
                .GivenExecuted(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"), new UpdateAccount(Id(), "4000", Blocked: true))
                .When(new LookupPurchase(Id(), "DOMESTIC", "SERVICES")),
            "account.blocked",
            TestPostModule.ProductGroupField,
            "account.update");

    [Fact]
    public void An_unblocked_account_is_found_again() =>
        WithAccounts(new TestPostModule())
            .GivenExecuted(
                Domestic(),
                new UpdateAccount(Id(), "1200", Blocked: true),
                new UpdateAccount(Id(), "1200", Blocked: false))
            .When(new LookupReceivables(Id(), "DOMESTIC"))
            .ThenEvents(new AccountLookedUp("1200"));

    private static void AssertLookupRefused(ScenarioResult result, string code, string field, string suggestion)
    {
        result.ThenRefused(code, field);
        Assert.Equal(suggestion, Error(result, code).Suggestion?.Command);
    }
}
