using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec posting-groups-setup §3 (PG15–PG19, #58): <c>posting.set-general-setup</c> validates that the business
/// posting group exists (as a customer or vendor posting group) and the product posting group exists.
/// </summary>
public sealed class GeneralPostingSetupValidationTests
{
    private static Scenario WithAccounts() => WithCompany()
        .GivenExecuted(
            NewAccount("1200"),
            NewAccount("2100", AccountCategory.Liability),
            NewAccount("3000", AccountCategory.Income),
            NewAccount("4000", AccountCategory.Expense));

    [Fact]
    public void PG15_a_customer_posting_group_and_product_posting_group_are_accepted() =>
        WithAccounts()
            .GivenExecuted(
                new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"),
                new CreateProductPostingGroup(Id(), "SERVICES", "Services"))
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"))
            .ThenState(
                FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"),
                new GeneralPostingSetupState("DOMESTIC", "SERVICES", "3000", "4000", 1));

    [Fact]
    public void PG16_a_vendor_only_posting_group_is_a_valid_business_group() =>
        WithAccounts()
            .GivenExecuted(
                new CreateVendorPostingGroup(Id(), "ONLY_VENDOR", "Vendor only", "2100"),
                new CreateProductPostingGroup(Id(), "GOODS", "Goods"))
            .When(new SetGeneralPostingSetup(Id(), "ONLY_VENDOR", "GOODS", PurchaseAccount: "4000"))
            .ThenState(
                FinanceStreams.GeneralPostingSetup(Company, "ONLY_VENDOR", "GOODS"),
                new GeneralPostingSetupState("ONLY_VENDOR", "GOODS", null, "4000", 1));

    [Fact]
    public void PG17_a_missing_business_posting_group_is_refused_suggesting_create_customer_group()
    {
        var result = WithAccounts()
            .GivenExecuted(new CreateProductPostingGroup(Id(), "SERVICES", "Services"))
            .When(new SetGeneralPostingSetup(Id(), "MISSING", "SERVICES", "3000", "4000"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "businessGroup");

        var error = Error(result, FinanceErrors.PostingGroupNotFound);
        Assert.Equal("posting-group-exists", error.Rule);
        Assert.Equal("posting.create-customer-group", error.Suggestion?.Command);
    }

    [Fact]
    public void PG18_a_missing_product_posting_group_is_refused_suggesting_create_product_group()
    {
        var result = WithAccounts()
            .GivenExecuted(new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"))
            .When(new SetGeneralPostingSetup(Id(), "DOMESTIC", "MISSING", "3000", "4000"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "productGroup");

        var error = Error(result, FinanceErrors.PostingGroupNotFound);
        Assert.Equal("posting-group-exists", error.Rule);
        Assert.Equal("posting.create-product-group", error.Suggestion?.Command);
    }

    [Fact]
    public void PG19_missing_business_group_product_group_and_account_are_all_reported_together() =>
        WithAccounts()
            .When(new SetGeneralPostingSetup(Id(), "NO_BIZ", "NO_PROD", SalesAccount: "9999"))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "businessGroup")
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "productGroup")
            .ThenRefused(FinanceErrors.AccountNotFound, "salesAccount");
}
