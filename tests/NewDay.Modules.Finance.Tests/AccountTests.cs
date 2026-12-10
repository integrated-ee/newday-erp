using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>The chart of accounts: account.create and account.update, with version history.</summary>
public sealed class AccountTests
{
    private static CreateAccount Receivables() => new(Id(), "1200", "Receivables", AccountCategory.Asset);

    [Fact]
    public void Creating_an_account_emits_AccountCreated_in_its_stream_and_starts_at_version_1() =>
        WithCompany()
            .When(Receivables())
            .ThenEvents(new AccountCreated("1200", "Receivables", AccountCategory.Asset, true))
            .ThenEventsIn(FinanceStreams.Account(Company, "1200"), new AccountCreated("1200", "Receivables", AccountCategory.Asset, true))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Receivables", AccountCategory.Asset, true, false, 1));

    [Fact]
    public void An_account_reserved_for_posting_rules_keeps_direct_posting_off() =>
        WithCompany()
            .When(new CreateAccount(Id(), "2400", "Tax payable", AccountCategory.Liability, DirectPosting: false))
            .ThenState(FinanceStreams.Account(Company, "2400"), new AccountState("2400", "Tax payable", AccountCategory.Liability, false, false, 1));

    [Theory]
    [InlineData("ABCDEFGHIJ0123456789")]
    [InlineData("1200.A-B_C")]
    [InlineData("9")]
    public void Account_numbers_of_up_to_20_uppercase_letters_digits_dots_hyphens_and_underscores_are_accepted(string no) =>
        WithCompany()
            .When(new CreateAccount(Id(), no, "Some account", AccountCategory.Asset))
            .ThenEventsIn(FinanceStreams.Account(Company, no), new AccountCreated(no, "Some account", AccountCategory.Asset, true));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12a")]
    [InlineData("AB/1")]
    [InlineData("A:1")]
    [InlineData("A 1")]
    [InlineData("ABCDEFGHIJ01234567890")]
    [InlineData("1200\n")] // a trailing newline must not slip past the format check
    public void A_malformed_account_number_is_refused(string no) =>
        WithCompany()
            .When(new CreateAccount(Id(), no, "Some account", AccountCategory.Asset))
            .ThenRefused("account.no-invalid", "no");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_account_needs_a_name(string name) =>
        WithCompany()
            .When(new CreateAccount(Id(), "1200", name, AccountCategory.Asset))
            .ThenRefused("account.name-required", "name");

    [Fact]
    public void An_account_category_that_is_not_defined_is_refused() =>
        // Contracts reach the kernel as JSON too; an enum number outside the defined members is not a category.
        WithCompany()
            .When(new CreateAccount(Id(), "1200", "Receivables", (AccountCategory)99))
            .ThenRefused("account.category-invalid", "category");

    [Fact]
    public void An_update_to_an_undefined_account_category_is_refused() =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200", Category: (AccountCategory)99))
            .ThenRefused("account.category-invalid", "category");

    [Fact]
    public void Creating_an_existing_account_number_is_refused_and_suggests_updating_it()
    {
        var result = WithCompany()
            .GivenExecuted(Receivables())
            .When(new CreateAccount(Id(), "1200", "Other", AccountCategory.Income))
            .ThenRefused("account.duplicate", "no");

        Assert.Equal("account.update", Error(result, "account.duplicate").Suggestion?.Command);
    }

    [Fact]
    public void Renaming_an_account_emits_the_whole_new_version() =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200", Name: "Trade receivables"))
            .ThenEventsIn(FinanceStreams.Account(Company, "1200"), new AccountUpdated("1200", 2, "Trade receivables", AccountCategory.Asset, true, false))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Trade receivables", AccountCategory.Asset, true, false, 2));

    [Fact]
    public void Fields_left_null_in_an_update_keep_their_values() =>
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "1200", "Receivables", AccountCategory.Asset, DirectPosting: false))
            .When(new UpdateAccount(Id(), "1200", Blocked: true))
            .ThenEvents(new AccountUpdated("1200", 2, "Receivables", AccountCategory.Asset, false, true))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Receivables", AccountCategory.Asset, false, true, 2));

    [Fact]
    public void Category_and_direct_posting_can_change() =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200", Category: AccountCategory.Liability, DirectPosting: false))
            .ThenEvents(new AccountUpdated("1200", 2, "Receivables", AccountCategory.Liability, false, false));

    [Fact]
    public void An_update_that_changes_nothing_succeeds_without_events_or_a_new_version() =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200", Name: "Receivables", Category: AccountCategory.Asset, DirectPosting: true, Blocked: false))
            .ThenNoEvents()
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Receivables", AccountCategory.Asset, true, false, 1));

    [Fact]
    public void An_update_with_every_field_null_succeeds_without_events() =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200"))
            .ThenNoEvents();

    [Fact]
    public void Two_updates_bring_the_account_to_version_3() =>
        WithCompany()
            .GivenExecuted(Receivables(), new UpdateAccount(Id(), "1200", Name: "Trade receivables"))
            .When(new UpdateAccount(Id(), "1200", Blocked: true))
            .ThenEvents(new AccountUpdated("1200", 3, "Trade receivables", AccountCategory.Asset, true, true))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Trade receivables", AccountCategory.Asset, true, true, 3));

    [Fact]
    public void Updating_a_missing_account_is_refused_and_suggests_creating_it()
    {
        var result = WithCompany()
            .When(new UpdateAccount(Id(), "1200", Name: "Receivables"))
            .ThenRefused("account.not-found", "no");

        Assert.Equal("account.create", Error(result, "account.not-found").Suggestion?.Command);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void An_update_cannot_empty_the_name(string name) =>
        WithCompany()
            .GivenExecuted(Receivables())
            .When(new UpdateAccount(Id(), "1200", Name: name))
            .ThenRefused("account.name-required", "name");

    [Fact]
    public void An_update_based_on_an_older_version_is_refused() =>
        // Optimistic concurrency: the caller edited version 1, but someone already made version 2.
        WithCompany()
            .GivenExecuted(Receivables(), new UpdateAccount(Id(), "1200", Name: "Trade receivables"))
            .When(new UpdateAccount(Id(), "1200", Name: "Customers", ExpectedVersion: 1))
            .ThenRefused("account.version-conflict", "expectedVersion");

    [Fact]
    public void An_update_based_on_the_current_version_is_accepted() =>
        WithCompany()
            .GivenExecuted(Receivables(), new UpdateAccount(Id(), "1200", Name: "Trade receivables"))
            .When(new UpdateAccount(Id(), "1200", Name: "Customers", ExpectedVersion: 2))
            .ThenEvents(new AccountUpdated("1200", 3, "Customers", AccountCategory.Asset, true, false));
}
