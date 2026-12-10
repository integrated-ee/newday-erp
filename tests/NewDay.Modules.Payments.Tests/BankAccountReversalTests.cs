using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// #451 (spec payments Y23, refunds RF15): the asset check guards only the record commands. Corrections by reversal
/// always work, so <c>payment.reverse</c> commits even when the bank account's category was changed after the payment.
/// </summary>
public sealed class BankAccountReversalTests
{
    private const string AssetAccount = "X-ASSET";

    private const decimal Amount = 25.00m;

    public enum Kind
    {
        Received,
        Made,
        VendorRefund,
        CustomerRefund,
    }

    public static TheoryData<Kind> Kinds() => [.. Enum.GetValues<Kind>()];

    private static Command Record(Kind kind) => kind switch
    {
        Kind.Received => Receive(Amount, bankAccount: AssetAccount),
        Kind.Made => new RecordMadePayment(Id(), VendorV, Nov10, AssetAccount, Amount),
        Kind.VendorRefund => VendorRefund(Amount, bankAccount: AssetAccount),
        Kind.CustomerRefund => CustomerRefund(Amount, bankAccount: AssetAccount),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_payment_on_an_asset_account_later_changed_to_expense_can_still_be_reversed(Kind kind)
    {
        var kernel = RefundKernel(new CreateAccount(Id(), AssetAccount, "Test bank", AccountCategory.Asset));
        var recorded = Run(kernel, Record(kind));
        var no = Assert.Single(recorded.Numbers).Value;
        Run(kernel, new UpdateAccount(Id(), AssetAccount, Category: AccountCategory.Expense));

        var reverse = new ReversePayment(Id(), no, Nov20);
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(reverse));
        Assert.True(simulated.Succeeded, KernelJson.Canonical(simulated.Errors));

        var reversed = Run(kernel, reverse);
        var entry = Assert.Single(reversed.JournalEntries);
        var bank = Assert.Single(entry.Lines, l => l.Account == AssetAccount);
        var original = Assert.Single(Assert.Single(recorded.JournalEntries).Lines, l => l.Account == AssetAccount);
        Assert.Equal(-original.Amount.Amount, bank.Amount.Amount);
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount.Amount));
    }
}
