using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §1 (increment B): the ledger setup's new <c>yearEndResultAccount</c> (YE1, YE2). Its rules
/// are the other setup accounts' (exists, not a control account) plus category equity. YE3 (the Estonian pack) is in
/// <see cref="LedgerSurfaceTests"/> G43 and YE4 in <see cref="YearEndEstonianPackTests"/>.
/// </summary>
public sealed class YearEndSetupTests
{
    private static LedgerSetupState? Setup(YearEndBooks books) => books.Kernel.State<LedgerSetupState>(LedgerStreams.Setup(Company));

    private static long[] Versions(YearEndBooks books) =>
        [.. books.Kernel.RecordVersions.Where(v => v.Record == LedgerStreams.Setup(Company)).Select(v => v.Version).Order()];

    [Fact]
    public void YE1_setting_the_result_account_on_a_company_without_a_ledger_setup_saves_version_1_with_2950()
    {
        // [SCENARIO] YE1
        var books = WithChart();
        Assert.Null(Setup(books));

        var outcome = books.When(ResultAccount(Retained));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new LedgerSetupState(null, null, Retained), Setup(books));
        Assert.Equal(new long[] { 1 }, Versions(books));
    }

    [Fact]
    public void YE1_null_keeps_the_result_account_and_empty_text_clears_it()
    {
        // [SCENARIO] YE1 / YE2 ("Empty text clears it"): a later set that names only another account keeps 2950.
        var books = WithChart();
        books.Given(ResultAccount(Retained), Account("3520", "Unrealised gains", AccountCategory.Income));

        books.Given(new SetLedgerSetup(Id(), UnrealizedGainsAccount: "3520"));
        Assert.Equal(new LedgerSetupState("3520", null, Retained), Setup(books));

        books.Given(ResultAccount(""));
        Assert.Equal(new LedgerSetupState("3520", null, null), Setup(books));
        Assert.Equal(new long[] { 1, 2, 3 }, Versions(books));
    }

    [Fact]
    public void YE2_an_income_account_is_refused_as_not_equity_naming_the_account_and_its_category()
    {
        // [SCENARIO] YE2: 3000 (income).
        var outcome = WithChart().When(ResultAccount(Revenue));

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.ResultAccountNotEquity, "yearEndResultAccount", "result-account-equity", "ledger-setup.set", ("account", Revenue), ("category", "income"));
    }

    [Theory]
    [InlineData(Bank, "asset")]
    [InlineData(Payables, "liability")]
    [InlineData(Salaries, "expense")]
    public void YE2_every_category_but_equity_is_refused(string account, string category)
    {
        var outcome = WithChart().When(ResultAccount(account));

        var error = Assert.Single(outcome.Errors, e => e.Code == YearEndErrors.ResultAccountNotEquity);
        Assert.Equal(("yearEndResultAccount", account, category), (error.Field, error.Args!["account"], error.Args["category"]));
    }

    [Fact]
    public void YE2_a_control_account_is_refused_as_for_the_other_setup_accounts()
    {
        // [SCENARIO] YE2: 1200 is a control account through a customer posting group.
        var books = WithChart();
        books.Given(new CreateCustomerPostingGroup(Id(), "DOM", "Domestic", Receivables));

        var outcome = books.When(ResultAccount(Receivables));

        Assert.False(outcome.Committed);
        // Only the control-account error (erratum YEE25, ruling 2: the first failing rule wins), although 1200 is an asset.
        var error = Assert.Single(outcome.Errors);
        Assert.Equal((LedgerErrors.SetupControlAccount, "yearEndResultAccount"), (error.Code, error.Field));
    }

    [Fact]
    public void YE2_an_unknown_account_is_refused_not_found()
    {
        // [SCENARIO] YE2: 9999.
        var outcome = WithChart().When(ResultAccount("9999"));

        Assert.False(outcome.Committed);
        Assert.Contains(outcome.Errors, e => e.Code == FinanceErrors.AccountNotFound && e.Field == "yearEndResultAccount");
    }

    [Fact]
    public void YE2_a_second_equity_account_is_accepted()
    {
        // Not only 2950: any equity account (here 2900) is a valid result account.
        var outcome = WithChart().When(ResultAccount(Capital));

        Assert.True(outcome.Committed, Json(outcome.Errors));
    }

    [Fact]
    public void YE1_the_field_is_labelled_in_both_languages_and_picks_a_posting_account_with_the_hint()
    {
        // §9 "Ledger setup form": Year-end result account / Aruandeaasta tulemuse konto, a posting-account picker and the
        // hint in en and et.
        var parameter = Assert.Single(typeof(SetLedgerSetup).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters(), p => p.Name == nameof(SetLedgerSetup.YearEndResultAccount));

        var labels = parameter.GetCustomAttributes<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text);
        Assert.Equal("Year-end result account", labels["en"]);
        Assert.Equal("Aruandeaasta tulemuse konto", labels["et"]);
        var hints = parameter.GetCustomAttributes<HintAttribute>().ToDictionary(l => l.Language, l => l.Text);
        Assert.Equal("Equity account that receives the year's result", hints["en"]);
        Assert.Equal("Omakapitali konto, kuhu kantakse aasta tulem", hints["et"]);
        Assert.Equal(FinanceReadNames.PostingAccount, parameter.GetCustomAttribute<ReferenceAttribute>()?.Entity);
    }
}
