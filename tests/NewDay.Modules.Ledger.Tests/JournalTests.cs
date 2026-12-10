using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §1, G1–G10: a general journal posts one balanced entry in the base currency, numbered GJ-n, with
/// the journal's description on lines that have none; it refuses receivables, payables and VAT accounts by the
/// setup, closed periods, and the usual account and amount mistakes.
/// </summary>
public sealed class JournalTests
{
    [Fact]
    public void G1_a_rent_accrual_posts_GJ_1_with_its_lines_and_the_journal_text_on_lines_without_one()
    {
        // [SCENARIO] G1
        var result = WithPack()
            .When(RentAccrual())
            .ThenEventsIn(
                LedgerStreams.Journal(Company, "GJ-1"),
                new JournalPosted("GJ-1", Nov30, "November rent accrual", [L(Expenses, 500.00m, "Office rent"), L(Loans, -500.00m)], null, null))
            .ThenLines((Expenses, 500.00m), (Loans, -500.00m))
            .ThenNumbers("GJ-1")
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov30, "GJ-1", "November rent accrual"), (entry.PostingDate, entry.DocumentNo, entry.Description));
        Assert.Equal(new[] { "Office rent", "November rent accrual" }, entry.Lines.Select(l => l.Description).ToArray());
        Assert.All(entry.Lines, l => Assert.Equal((EurCurrency, (PartyRef?)null, (Money?)null, Dimensions.None), (l.Amount.Currency, l.Party, l.SourceAmount, l.Dimensions)));
    }

    [Fact]
    public void G1_the_journal_state_is_kept_under_its_number()
    {
        var command = RentAccrual();
        var result = WithPack().When(command);

        var state = result.Kernel.State<JournalState>(LedgerStreams.Journal(Company, "GJ-1"));
        Assert.Equal(
            Json(new JournalState(new JournalPosted("GJ-1", Nov30, "November rent accrual", command.Lines, null, null), null)),
            Json(state));
    }

    [Fact]
    public void G2_simulate_previews_GJ_1_and_writes_nothing_so_the_real_journals_get_GJ_1_and_GJ_2()
    {
        // [SCENARIO] G2
        var kernel = NewKernel();
        var journalCount = kernel.Journal.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(RentAccrual()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("GJ-1", Assert.Single(simulated.Numbers).Value);
        Assert.Equal(new[] { (Expenses, 500.00m), (Loans, -500.00m) }, AccountsAndAmounts(Assert.Single(simulated.JournalEntries)));
        Assert.Equal(journalCount, kernel.Journal.Count);
        Assert.Equal(0, kernel.LastSequence(Company, LedgerNumberSeries.Journal));

        Assert.Equal("GJ-1", Assert.Single(Run(kernel, RentAccrual()).Numbers).Value);
        Assert.Equal("GJ-2", Assert.Single(Run(kernel, RentAccrual(amount: 20.00m)).Numbers).Value);
        Assert.Equal(520.00m, Balance(kernel, Expenses));
    }

    [Fact]
    public void G3_the_same_command_id_again_returns_the_original_result_and_writes_nothing()
    {
        // [SCENARIO] G3: idempotent retry (K2).
        var kernel = NewKernel();
        var command = RentAccrual();
        var first = Run(kernel, command);
        var entries = kernel.Journal.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(retry.Duplicate && retry.Succeeded);
        Assert.Equal(Json(first.JournalEntries), Json(retry.JournalEntries));
        Assert.Equal(entries, kernel.Journal.Count);
        Assert.Equal(1, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        Assert.Equal(500.00m, Balance(kernel, Expenses));
    }

    [Fact]
    public void G3_the_same_command_id_with_another_amount_is_refused()
    {
        var command = RentAccrual();
        WithPack()
            .GivenExecuted(command)
            .When(RentAccrual(commandId: command.CommandId, amount: 600.00m))
            .ThenRefused(KernelErrorCodes.CommandIdReused);
    }

    private static Scenario WithDepartments() =>
        WithPack().GivenExecuted(
            new CreateDimension(Id(), "DEPT", "Department"),
            new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
            new SetGlobalDimensions(Id(), "DEPT", null, null, null));

    [Fact]
    public void G4_a_line_with_a_dimension_carries_its_global_slot_and_set_id()
    {
        // [SCENARIO] G4
        var sales = new DimensionValueRef("DEPT", "SALES");
        var result = WithDepartments()
            .When(new PostJournal(Id(), Nov30, "Sales department rent", [L(Expenses, 500.00m, null, sales), L(Loans, -500.00m)]))
            .ThenLines((Expenses, 500.00m), (Loans, -500.00m));

        var entry = Assert.Single(result.Executed.JournalEntries);
        var id = DimensionSets.IdOf([sales]);
        Assert.NotEqual(0, id);
        Assert.Equal(new Dimensions("SALES", null, null, null, id), entry.Lines[0].Dimensions);
        Assert.Equal(Dimensions.None, entry.Lines[1].Dimensions);
    }

    [Fact]
    public void G4_an_unknown_dimension_value_is_refused_on_the_line()
    {
        WithDepartments()
            .When(new PostJournal(Id(), Nov30, "Rent", [L(Expenses, 500.00m, null, new DimensionValueRef("DEPT", "NOPE")), L(Loans, -500.00m)]))
            .ThenRefused(FinanceErrors.DimensionValueNotFound, "lines[0].dimensions[0]");
    }

    [Fact]
    public void G5_a_blank_description_and_invalid_amounts_are_reported_together_without_a_balance_error()
    {
        // [SCENARIO] G5: field errors together; the balance is checked only when every amount is valid.
        var result = WithPack()
            .When(new PostJournal(Id(), Nov30, " ", [L(Expenses, 0m), L(Loans, 10.001m)]))
            .ThenRefused(LedgerErrors.DescriptionRequired, "description")
            .ThenRefused(LedgerErrors.AmountInvalid, "lines[0].amount")
            .ThenRefused(LedgerErrors.AmountInvalid, "lines[1].amount");

        Assert.DoesNotContain(result.Executed.Errors, e => e.Code == LedgerErrors.Unbalanced);
        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Journal));
    }

    [Fact]
    public void G5_a_journal_without_lines_is_refused() =>
        WithPack()
            .When(new PostJournal(Id(), Nov30, "Nothing", []))
            .ThenRefused(LedgerErrors.NoLines, "lines");

    [Fact]
    public void G5_lines_that_do_not_balance_are_refused_with_the_difference()
    {
        var result = WithPack()
            .When(new PostJournal(Id(), Nov30, "Off by a cent", [L(Expenses, 100.00m), L(Loans, -99.99m)]))
            .ThenRefused(LedgerErrors.Unbalanced, "lines");

        Assert.Equal("0.01", Error(result, LedgerErrors.Unbalanced).Args?["difference"]);
    }

    [Fact]
    public void G5_a_single_non_zero_line_does_not_balance() =>
        WithPack()
            .When(new PostJournal(Id(), Nov30, "One sided", [L(Expenses, 100.00m)]))
            .ThenRefused(LedgerErrors.Unbalanced, "lines");

    [Fact]
    public void G6_an_unknown_account_is_refused_on_the_line() =>
        WithPack()
            .When(Journal(Expenses, "9999", 10.00m))
            .ThenRefused(FinanceErrors.AccountNotFound, "lines[1].account");

    [Fact]
    public void G6_a_blocked_account_is_refused_on_the_line() =>
        WithPack()
            .GivenExecuted(new UpdateAccount(Id(), Expenses, Blocked: true))
            .When(Journal(Expenses, Loans, 10.00m))
            .ThenRefused(FinanceErrors.AccountBlocked, "lines[0].account");

    [Fact]
    public void G6_an_account_without_direct_posting_is_refused_on_the_line() =>
        WithPack()
            .GivenExecuted(new CreateAccount(Id(), "1910", "Clearing", AccountCategory.Asset, DirectPosting: false))
            .When(Journal(Expenses, "1910", 10.00m))
            .ThenRefused(FinanceErrors.AccountNoDirectPosting, "lines[1].account");

    [Theory]
    [InlineData(Receivables)]
    [InlineData(Payables)]
    [InlineData(VatPayable)]
    [InlineData(VatDeductible)]
    [InlineData(ReverseChargeVat)]
    public void G7_receivables_payables_and_VAT_accounts_are_refused(string account)
    {
        // [SCENARIO] G7: party balances and the VAT return read only the documents' own lines.
        var result = WithPack()
            .When(Journal(account, Bank, 100.00m))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[0].account");

        Assert.Equal(account, Error(result, LedgerErrors.ControlAccount).Args?["account"]);
        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Journal));
    }

    [Fact]
    public void G7_a_control_account_on_the_credit_side_is_refused_too() =>
        WithPack()
            .When(Journal(Expenses, VatPayable, 24.00m))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[1].account");

    [Fact]
    public void G8_an_account_a_new_posting_group_uses_is_refused_from_then_on()
    {
        // [SCENARIO] G8: 1300 allows direct posting; the setup makes it a control account.
        WithPack().When(Journal(OtherReceivables, Bank, 10.00m)).ThenLines((OtherReceivables, 10.00m), (Bank, -10.00m));

        WithPack()
            .GivenExecuted(new CreateCustomerPostingGroup(Id(), "EXPORT2", "Export customers 2", OtherReceivables))
            .When(Journal(OtherReceivables, Bank, 10.00m))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[0].account");
    }

    [Fact]
    public void G9_a_journal_in_a_closed_period_is_refused_with_period_reopen()
    {
        // [SCENARIO] G9
        var result = WithPack()
            .GivenExecuted(new ClosePeriod(Id(), Oct(1)))
            .When(RentAccrual(postingDate: Oct(15)))
            .ThenRefused(PeriodErrorCodes.Closed, "postingDate");

        Assert.Equal("period.reopen", Error(result, PeriodErrorCodes.Closed).Suggestion?.Command);
    }

    [Fact]
    public void G9_a_journal_in_a_soft_closed_period_that_lists_only_revaluation_is_refused() =>
        WithPack()
            .GivenExecuted(new SoftClosePeriod(Id(), Nov(1), ["revaluation.post"]))
            .When(RentAccrual())
            .ThenRefused(PeriodErrorCodes.SoftClosed);

    [Fact]
    public void G10_a_company_without_the_GJ_series_is_refused()
    {
        // [SCENARIO] G10: accounts made by hand, no pack, so no number series.
        Scenario.For(AllModules())
            .GivenExecuted(
                NewCompany(),
                new CreateAccount(Id(), Expenses, "Expenses", AccountCategory.Expense),
                new CreateAccount(Id(), Loans, "Loans", AccountCategory.Liability))
            .When(RentAccrual())
            .ThenRefused(KernelErrorCodes.UnknownNumberSeries);
    }
}
