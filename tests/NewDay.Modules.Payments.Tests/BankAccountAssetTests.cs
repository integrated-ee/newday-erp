using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/slice-2/payments.md Y23 and docs/specs/refunds.md RF15 (#451): the bank account of
/// <c>payment.record-received</c>, <c>payment.record-made</c>, <c>payment.record-vendor-refund</c> and
/// <c>payment.record-customer-refund</c> must be an asset account. Any other category that allows direct posting is refused
/// with <c>payment.bank-account-not-asset</c> on <c>bankAccount</c>, simulated and executed alike, and draws no number; an
/// asset account commits with the bank line on it. The category is read when the command is decided.
/// </summary>
public sealed class BankAccountAssetTests
{
    /// <summary>The error code of Y23 (spec payments Y23; the constant belongs in <see cref="PaymentErrors"/>).</summary>
    private const string BankAccountNotAsset = "payment.bank-account-not-asset";

    private const string AssetAccount = "X-ASSET";
    private const string ExpenseAccount = "X-EXPENSE";
    private const string LiabilityAccount = "X-LIAB";
    private const string EquityAccount = "X-EQUITY";
    private const string IncomeAccount = "X-INCOME";
    private const string CashAssetAccount = "X-TILL";

    private const decimal Amount = 25.00m;

    /// <summary>The four commands that take a bank account (Y23, RF15).</summary>
    public enum Kind
    {
        Received,
        Made,
        VendorRefund,
        CustomerRefund,
    }

    private static Command[] TestAccounts() =>
    [
        new CreateAccount(Id(), AssetAccount, "Test bank", AccountCategory.Asset),
        new CreateAccount(Id(), ExpenseAccount, "Test expense", AccountCategory.Expense),
        new CreateAccount(Id(), LiabilityAccount, "Test liability", AccountCategory.Liability),
        new CreateAccount(Id(), EquityAccount, "Test equity", AccountCategory.Equity),
        new CreateAccount(Id(), IncomeAccount, "Test income", AccountCategory.Income),
        new CreateAccount(Id(), CashAssetAccount, "Test till", AccountCategory.Asset, Cash: true),
    ];

    /// <summary>The pack, customers C and D, vendors V and W, and the test accounts (all allowing direct posting).</summary>
    private static Scenario Given() => WithRefundParties().GivenExecuted(TestAccounts());

    private static Command Command(Kind kind, string bankAccount) => kind switch
    {
        Kind.Received => Receive(Amount, bankAccount: bankAccount),
        Kind.Made => new RecordMadePayment(Id(), VendorV, Nov10, bankAccount, Amount),
        Kind.VendorRefund => VendorRefund(Amount, bankAccount: bankAccount),
        Kind.CustomerRefund => CustomerRefund(Amount, bankAccount: bankAccount),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The first number of the command's series: money in draws PR, money out PM.</summary>
    private static string FirstNumber(Kind kind) => kind is Kind.Received or Kind.VendorRefund ? "PR-1" : "PM-1";

    /// <summary>The bank line's sign: money in is a debit on the bank account, money out a credit.</summary>
    private static decimal BankLine(Kind kind) => kind is Kind.Received or Kind.VendorRefund ? Amount : -Amount;

    public static TheoryData<Kind, string> NonAssetAccounts()
    {
        var data = new TheoryData<Kind, string>();
        foreach (var kind in Enum.GetValues<Kind>())
        {
            foreach (var account in new[] { ExpenseAccount, LiabilityAccount, EquityAccount, IncomeAccount })
            {
                data.Add(kind, account);
            }
        }

        return data;
    }

    public static TheoryData<Kind> Kinds() => [.. Enum.GetValues<Kind>()];

    private static void AssertRefusedWithNothingWritten(ExecutionResult result, string mode)
    {
        Assert.False(result.Succeeded, $"{mode}: an account that is not an asset must be refused.");
        Assert.False(result.Committed, $"{mode}: nothing may commit.");
        var error = Assert.Single(result.Errors, e => e.Code == BankAccountNotAsset);
        Assert.Equal("bankAccount", error.Field);
        Assert.Empty(result.Events);
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
    }

    // --- Y23 / RF15: refused ---------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(NonAssetAccounts))]
    public void Y23_a_bank_account_that_is_not_an_asset_is_refused_on_simulate_and_on_commit(Kind kind, string account)
    {
        // [SCENARIO] Y23 (payments) and RF15 (refunds): expense, liability, equity and income accounts that allow direct
        // posting are refused with payment.bank-account-not-asset on bankAccount; simulate gives the same answer as
        // execute (the scenario harness also checks they agree and that simulate changed nothing).
        var result = Given().When(Command(kind, account)).ThenRefused(BankAccountNotAsset, "bankAccount");

        AssertRefusedWithNothingWritten(result.Simulated, "simulate");
        AssertRefusedWithNothingWritten(result.Executed, "execute");
        Assert.DoesNotContain(result.Kernel.Journal, p => p.Entry.Lines.Any(l => l.Account == account));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_expense_account_is_refused_even_when_the_command_is_simulated_alone(Kind kind)
    {
        // [SCENARIO] Y23: a caller (API, MCP) that only simulates gets the refusal too; the kernel stays as it was.
        var kernel = RefundKernel(TestAccounts());
        var journalBefore = kernel.Journal.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Command(kind, ExpenseAccount)));

        AssertRefusedWithNothingWritten(simulated, "simulate");
        Assert.Equal(journalBefore, kernel.Journal.Count);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_a_refused_bank_account_leaves_the_series_gapless(Kind kind)
    {
        // [INVARIANT] gapless numbers: the refused command draws no number, so the next good one gets the first number.
        var kernel = RefundKernel(TestAccounts());

        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(Command(kind, ExpenseAccount)));
        AssertRefusedWithNothingWritten(refused, "execute");

        var next = Run(kernel, Command(kind, AssetAccount));
        Assert.Equal(new[] { FirstNumber(kind) }, next.Numbers.Select(n => n.Value));
    }

    // --- Y23 / RF15: accepted --------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_asset_account_is_accepted_and_carries_the_bank_line(Kind kind)
    {
        // [SCENARIO] Y23: with X-ASSET each command commits, draws the first number of its series and posts its bank
        // line (debit for money in, credit for money out) to X-ASSET; the entry balances.
        var result = Given().When(Command(kind, AssetAccount)).ThenNumbers(FirstNumber(kind)).ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        var bank = Assert.Single(entry.Lines, l => l.Account == AssetAccount);
        Assert.Equal(BankLine(kind), bank.Amount.Amount);
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount.Amount));
        Assert.Empty(result.Executed.Errors);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_the_packs_bank_and_cash_accounts_are_accepted(Kind kind)
    {
        // [SCENARIO] Y10, Y16 still hold: the country pack's bank (1020) and cash (1000) accounts are assets.
        Given().When(Command(kind, Bank)).ThenNumbers(FirstNumber(kind));
        Given().When(Command(kind, Cash)).ThenNumbers(FirstNumber(kind));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_a_cash_marked_asset_account_is_accepted(Kind kind)
    {
        // [SCENARIO] Y23: a till (asset with the cash marker) is a cash account.
        var result = Given().When(Command(kind, CashAssetAccount)).ThenNumbers(FirstNumber(kind));

        Assert.Equal(BankLine(kind), Assert.Single(result.Executed.JournalEntries.SelectMany(e => e.Lines), l => l.Account == CashAssetAccount).Amount.Amount);
    }

    // --- Y23: the category is read when the command is decided -----------------------------------

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_asset_account_changed_to_expense_is_refused(Kind kind)
    {
        // [SCENARIO] Y23: the rule reads the account's current category, not the one it was created with.
        Given()
            .GivenExecuted(new UpdateAccount(Id(), AssetAccount, Category: AccountCategory.Expense))
            .When(Command(kind, AssetAccount))
            .ThenRefused(BankAccountNotAsset, "bankAccount");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_expense_account_changed_to_asset_is_accepted(Kind kind)
    {
        // [SCENARIO] Y23.
        Given()
            .GivenExecuted(new UpdateAccount(Id(), ExpenseAccount, Category: AccountCategory.Asset))
            .When(Command(kind, ExpenseAccount))
            .ThenNumbers(FirstNumber(kind));
    }

    // --- Y18 keeps its errors --------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_unknown_account_is_still_account_not_found(Kind kind) =>
        // [SCENARIO] Y18 / RF11 unchanged: an unknown account is not reported as "not an asset".
        Given().When(Command(kind, "1999")).ThenRefused(FinanceErrors.AccountNotFound, "bankAccount");

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Y23_an_asset_control_account_is_still_account_not_direct(Kind kind) =>
        // [SCENARIO] Y18 / RF11 unchanged: 1200 receivables is an asset without direct posting; it stays
        // payment.account-not-direct (being an asset does not make it a bank account).
        Given().When(Command(kind, Receivables)).ThenRefused(PaymentErrors.AccountNotDirect, "bankAccount");

    // --- Applications do not bypass the check ----------------------------------------------------

    [Fact]
    public void Y23_a_payment_that_applies_an_invoice_is_refused_too_and_leaves_the_invoice_open()
    {
        // [SCENARIO] Y23 with Y11's applications: the refusal stops the whole plan; SI-1 stays open 434.00.
        var result = Given()
            .GivenExecuted(V1Invoice())
            .When(Receive(434.00m, bankAccount: ExpenseAccount, applications: Apply("SI-1")))
            .ThenRefused(BankAccountNotAsset, "bankAccount");

        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
        Assert.Null(result.Kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "PR-1")));
    }

    [Fact]
    public void RF15_a_vendor_refund_of_an_over_payment_to_an_expense_account_is_refused_and_PM_1_stays_open()
    {
        // [SCENARIO] RF15: PM-1 open +200.00; the refund applying it to an expense account is refused.
        var result = WithOverpaidPm1()
            .GivenExecuted(TestAccounts())
            .When(VendorRefund(200.00m, bankAccount: ExpenseAccount, applications: Apply("PM-1")))
            .ThenRefused(BankAccountNotAsset, "bankAccount");

        Assert.Equal(200.00m, Item(result, "PM-1").Remaining);
    }

    [Fact]
    public void RF15_a_customer_refund_of_an_over_payment_to_an_expense_account_is_refused_and_PR_1_stays_open()
    {
        // [SCENARIO] RF15: PR-1 open -66.00; the refund applying it to an expense account is refused.
        var result = WithOverpaidPr1()
            .GivenExecuted(TestAccounts())
            .When(CustomerRefund(66.00m, bankAccount: ExpenseAccount, applications: Apply("PR-1")))
            .ThenRefused(BankAccountNotAsset, "bankAccount");

        Assert.Equal(-66.00m, Item(result, "PR-1").Remaining);
    }
}
