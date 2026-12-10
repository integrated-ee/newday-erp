using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §7 (BW70–BW73), amending docs/specs/slice-4/period-close.md "Not in this increment": bank
/// entries of the period that are neither matched nor posted are a close <b>warning</b> (<c>bank-entry.not-cleared</c>), one
/// per bank account with their count and first date. The preview is the simulation (Exec checks it equals execute).
/// </summary>
public sealed class BankCloseWarningTests
{
    private static IReadOnlyList<TypedError>? Warnings(ExecutionResult result)
    {
        var closed = Assert.Single(result.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(Nov1, closed.Start);
        return closed.Warnings;
    }

    /// <summary>The close's warnings, which must be there.</summary>
    private static IReadOnlyList<TypedError> Present(IReadOnlyList<TypedError>? warnings) =>
        warnings ?? throw new Xunit.Sdk.XunitException("The close records no warnings; the bank's uncleared entries must be one.");

    private static ClosePeriod CloseNovember() => new(Id(), Nov1);

    [Fact]
    public void BW70_uncleared_entries_of_the_period_are_one_warning_per_bank_account_and_the_close_commits()
    {
        // [SCENARIO] BW70
        var kernel = WithS1();

        var warning = Assert.Single(Present(Warnings(Ok(kernel, P, CloseNovember()))));

        Assert.Equal((BankErrors.EntryNotCleared, "start", "bank-entry.post-to-account"), (warning.Code, warning.Field, warning.Suggestion?.Command));
        Assert.Equal(
            Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["bankAccount"] = Lhv, ["count"] = "4", ["firstDate"] = "2026-11-10" }),
            Json(new SortedDictionary<string, string>(warning.Args!.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal)));
    }

    [Fact]
    public void BW71_matched_linked_and_posted_entries_do_not_count()
    {
        // [SCENARIO] BW71: L1 matched (B30), L3 linked (B34), L4 posted (BW2); L2 is left.
        var kernel = WithS1();
        Given(
            kernel,
            P,
            BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
            new MatchBankEntryToPayment(Id(), E3, "PM-1"),
            Post(E4, To(FinancialCosts)));

        var warning = Assert.Single(Present(Warnings(Ok(kernel, P, CloseNovember()))));

        Assert.Equal(("1", "2026-11-12"), (warning.Args!["count"], warning.Args!["firstDate"]));
    }

    [Fact]
    public void BW72_every_entry_cleared_gives_no_warning()
    {
        // [SCENARIO] BW72
        var kernel = WithS1();
        Given(
            kernel,
            P,
            BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")),
            BankTestData.Receive(124.00m, Nov12, bankEntryId: E2, applications: Apply("SI-2")),
            new MatchBankEntryToPayment(Id(), E3, "PM-1"),
            Post(E4, To(FinancialCosts)));

        Assert.Null(Warnings(Ok(kernel, P, CloseNovember())));
    }

    [Fact]
    public void BW72_duplicate_and_void_entries_and_entries_of_another_month_do_not_count()
    {
        // [SCENARIO] BW72
        var kernel = WithParties();
        Given(kernel, P, Statement("VOID-1", 0m, Credit(5.00m, bankRef: "V1")), new VoidBankStatement(Id(), Lhv, "VOID-1", "wrong file"));
        Given(kernel, P, new ImportBankStatement(Id(), Lhv, LhvIban, "DEC-1", Dec1, new DateOnly(2026, 12, 31), Eur, 0m, 7.00m, [Credit(7.00m, bankRef: "D1", date: Dec1)]));
        Given(kernel, P, Statement("DUP-A", 0m, Credit(3.00m, bankRef: "Z1")), Post(EntryId("DUP-A", 1), To(FinancialIncome)), Statement("DUP-B", 3.00m, Credit(3.00m, bankRef: "Z1", date: Nov11)));

        Assert.Null(Warnings(Ok(kernel, P, CloseNovember())));
    }

    [Fact]
    public void BW73_two_bank_accounts_give_two_warnings_in_code_order()
    {
        // [SCENARIO] BW73
        var kernel = WithS1();
        Given(
            kernel,
            P,
            new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset),
            NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"),
            new ImportBankStatement(Id(), "SEB", SebIban, "SEB-11", Nov1, Nov30, Eur, 0m, -4.00m, [Debit(4.00m, bankRef: "S1", date: Nov21)]));

        var warnings = Present(Warnings(Ok(kernel, P, CloseNovember())));

        Assert.Equal(new[] { (Lhv, "4"), ("SEB", "1") }, warnings.Select(w => (w.Args!["bankAccount"], w.Args!["count"])).ToArray());
        Assert.All(warnings, w => Assert.Equal(BankErrors.EntryNotCleared, w.Code));
    }

    [Fact]
    public void BW70_the_preview_is_the_simulation_and_writes_nothing()
    {
        // [SCENARIO] BW70 / period-close open question 1
        var kernel = WithS1();
        var before = Snapshot(kernel);

        var simulated = kernel.Simulate(P, CommandPlan.Of(CloseNovember()));

        Assert.Equal(BankErrors.EntryNotCleared, Assert.Single(Present(Warnings(simulated))).Code);
        Assert.Equal(before, Snapshot(kernel));
    }
}
