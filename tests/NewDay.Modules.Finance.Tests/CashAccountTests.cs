using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/home-key-figures.md section 1 (#403): the country-neutral cash marker on G/L accounts. "Cash" on the home
/// page comes from data — the bank accounts' G/L accounts and the accounts marked cash — never from an account number.
/// Only an asset account can be a cash account; the marker is versioned like every account change.
/// </summary>
public sealed class CashAccountTests
{
    [Fact]
    public void HK1_an_account_created_as_cash_says_so_in_its_event_and_state()
    {
        // [SCENARIO] HK1: account.create 10111 "Kassa", Asset, cash → account.created with Cash true; state version 1 with
        // Cash true. (The scenario also simulates first and checks simulate equals execute.)
        WithCompany()
            .When(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .ThenEvents(new AccountCreated("10111", "Kassa", AccountCategory.Asset, true) { Cash = true })
            .ThenState(FinanceStreams.Account(Company, "10111"), new AccountState("10111", "Kassa", AccountCategory.Asset, true, false, 1) { Cash = true });
    }

    [Fact]
    public void HK1_an_account_created_without_the_marker_is_not_cash()
    {
        WithCompany()
            .When(new CreateAccount(Id(), "10500", "Antud laenud", AccountCategory.Asset))
            .ThenState(FinanceStreams.Account(Company, "10500"), new AccountState("10500", "Antud laenud", AccountCategory.Asset, true, false, 1));
    }

    [Fact]
    public async Task HK2_marking_an_account_cash_is_a_new_version_and_null_keeps_the_mark()
    {
        // [SCENARIO] HK2: update 10124 cash true → version 2, Cash true; then only a new name (cash null) → version 3, still
        // Cash true.
        var marked = WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10124", "Maakler", AccountCategory.Asset))
            .When(new UpdateAccount(Id(), "10124", Cash: Optional.Of(true)))
            .ThenEvents(new AccountUpdated("10124", 2, "Maakler", AccountCategory.Asset, true, false) { Cash = true })
            .ThenState(FinanceStreams.Account(Company, "10124"), new AccountState("10124", "Maakler", AccountCategory.Asset, true, false, 2) { Cash = true });

        var renamed = marked.Kernel.Execute(TestContexts.Default, CommandPlan.Of(new UpdateAccount(Id(), "10124", Name: "Maakleri raha")));

        Assert.True(renamed.Committed, Json(renamed.Errors));
        var state = Assert.IsType<AccountState>((await marked.Kernel.GetStateAsync(TestContexts.Default.Tenant, FinanceStreams.Account(Company, "10124"), TestContext.Current.CancellationToken))?.State);
        Assert.Equal(("Maakleri raha", 3L, true), (state.Name, state.Version, state.Cash));
    }

    [Fact]
    public void HK2_unmarking_a_cash_account_is_a_new_version()
    {
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .When(new UpdateAccount(Id(), "10111", Cash: Optional.Of(false)))
            .ThenEvents(new AccountUpdated("10111", 2, "Kassa", AccountCategory.Asset, true, false))
            .ThenState(FinanceStreams.Account(Company, "10111"), new AccountState("10111", "Kassa", AccountCategory.Asset, true, false, 2));
    }

    [Fact]
    public void HK2_cash_given_as_null_unmarks_like_false()
    {
        // [SCENARIO] HK2: account.update's cash is optional (left out keeps it); given as JSON null it clears the mark.
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .When(new UpdateAccount(Id(), "10111", Cash: Optional.Clear<bool?>()))
            .ThenEvents(new AccountUpdated("10111", 2, "Kassa", AccountCategory.Asset, true, false));
    }

    [Fact]
    public void HK2_marking_an_account_that_is_already_cash_changes_nothing()
    {
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .When(new UpdateAccount(Id(), "10111", Cash: Optional.Of(true)))
            .ThenNoEvents();
    }

    [Theory]
    [InlineData(AccountCategory.Liability)]
    [InlineData(AccountCategory.Equity)]
    [InlineData(AccountCategory.Income)]
    [InlineData(AccountCategory.Expense)]
    public void HK3_only_an_asset_account_can_be_cash(AccountCategory category)
    {
        // [SCENARIO] HK3: cash on a non-asset account → account.cash-not-asset on cash (rule cash-account-is-asset), in
        // simulate and execute alike; nothing written.
        var result = WithCompany()
            .When(new CreateAccount(Id(), "40100", "Muud tulud", category, Cash: true))
            .ThenRefused("account.cash-not-asset", "cash");

        Assert.Equal("cash-account-is-asset", Error(result, "account.cash-not-asset").Rule);
    }

    [Fact]
    public void HK3_marking_an_income_account_cash_is_refused()
    {
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "40100", "Muud tulud", AccountCategory.Income))
            .When(new UpdateAccount(Id(), "40100", Cash: Optional.Of(true)))
            .ThenRefused("account.cash-not-asset", "cash");
    }

    [Fact]
    public void HK3_a_cash_account_cannot_leave_the_assets()
    {
        // [SCENARIO] HK3: 10111 cash, then category Expense → account.cash-not-asset on category.
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .When(new UpdateAccount(Id(), "10111", Category: AccountCategory.Expense))
            .ThenRefused("account.cash-not-asset", "category");
    }

    [Fact]
    public void HK3_unmarking_and_moving_out_of_the_assets_in_one_change_is_allowed()
    {
        WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "10111", "Kassa", AccountCategory.Asset, Cash: true))
            .When(new UpdateAccount(Id(), "10111", Category: AccountCategory.Expense, Cash: Optional.Of(false)))
            .ThenEvents(new AccountUpdated("10111", 2, "Kassa", AccountCategory.Expense, true, false));
    }

    [Fact]
    public void HK4_an_account_event_stored_before_the_marker_reads_as_not_cash()
    {
        // [SCENARIO] HK4: an account.created / account.updated without cash in its JSON is not a cash account.
        var created = JsonSerializer.Deserialize<AccountCreated>("""{"no":"1000","name":"Kassa","category":"asset","directPosting":true}""", KernelJson.Options);
        var updated = JsonSerializer.Deserialize<AccountUpdated>("""{"no":"1000","version":2,"name":"Kassa","category":"asset","directPosting":true,"blocked":false}""", KernelJson.Options);

        Assert.False(created!.Cash);
        Assert.False(updated!.Cash);
        Assert.Contains("\"cash\":true", KernelJson.Serialize(new AccountCreated("1000", "Kassa", AccountCategory.Asset, true) { Cash = true }), StringComparison.Ordinal);
    }
}
