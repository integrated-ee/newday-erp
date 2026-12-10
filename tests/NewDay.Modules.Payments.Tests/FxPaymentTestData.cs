using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Givens of docs/specs/fx-payments-write-off.md on top of <see cref="PaymentsTestData"/>: USD at 0.92 from 1 Nov and 0.95
/// from 20 Nov; PI-1 = 1116.43 USD from V booked at 0.92 = 1027.12 (a US vendor's invoice paid by card from the EUR
/// account); the write-off setup (tolerance 1.00, gains 3100, losses 4900).
/// </summary>
public static class FxPaymentTestData
{
    public static readonly Currency UsdCurrency = new(Usd, 2);

    /// <summary>Other operating income in the Estonian pack: the write-off gains account of the givens.</summary>
    public const string WriteOffGains = "3100";

    /// <summary>Rounding in the Estonian pack: the write-off losses account of the givens.</summary>
    public const string WriteOffLosses = EstonianAccounts.Rounding;

    public const string Reason = "Rounding by the payer";

    public static readonly DateOnly Nov4 = new(2026, 11, 4);

    /// <summary>The write-off setup of the spec: tolerance 1.00, gains 3100, losses 4900.</summary>
    public static SetPaymentSetup WriteOffSetup(decimal tolerance = 1.00m) =>
        new(Id(), WriteOffTolerance: tolerance, WriteOffGainsAccount: WriteOffGains, WriteOffLossesAccount: WriteOffLosses);

    /// <summary>A payment made to V in USD from 1020 with the amount the bank debited in EUR.</summary>
    public static RecordMadePayment PayUsd(decimal amount, decimal? bankAmount, DateOnly? postingDate = null, Guid? commandId = null, Guid? bankEntryId = null, params PaymentApplication[] applications) =>
        new(commandId ?? Id(), VendorV, postingDate ?? Nov20, Bank, amount, Usd, null, applications.Length == 0 ? null : applications, bankEntryId, bankAmount);

    /// <summary>A payment received from C in USD into 1020 with the amount the bank credited in EUR.</summary>
    public static RecordReceivedPayment ReceiveUsd(decimal amount, decimal? bankAmount, DateOnly? postingDate = null, Guid? commandId = null, params PaymentApplication[] applications) =>
        new(commandId ?? Id(), CustomerC, postingDate ?? Nov20, Bank, amount, Usd, null, applications.Length == 0 ? null : applications, null, bankAmount);

    /// <summary>An application that writes off what remains of the item (payment-time tolerance).</summary>
    public static PaymentApplication ApplyAndWriteOff(string documentNo, decimal? amount = null) => new(documentNo, amount, WriteOffRemainder: true);

    public static WriteOffOpenItem WriteOff(string documentNo, DateOnly postingDate, string reason = Reason, Guid? commandId = null) =>
        new(commandId ?? Id(), documentNo, postingDate, reason);

    /// <summary>The parties, USD at 0.92 from 1 Nov and 0.95 from 20 Nov, and PI-1 = 1116.43 USD (1027.12 EUR).</summary>
    public static Scenario WithUsdPi1() =>
        WithUsd(UsdRate(Nov20, 0.95m)).GivenExecuted(PurchaseInvoice("PI-1", 1116.43m, currency: Usd));

    /// <summary>The parties, USD at 0.92 from 1 Nov and 0.95 from 20 Nov, and SI-1 = 124.00 USD (114.08 EUR).</summary>
    public static Scenario WithUsdSi1() =>
        WithUsd(UsdRate(Nov20, 0.95m)).GivenExecuted(Invoice124(currency: Usd));

    /// <summary>A kernel with the parties, USD at 0.92 / 0.95 from 20 Nov, and <paramref name="more"/>.</summary>
    public static InMemoryKernel UsdKernel(params Command[] more) =>
        NewKernel([NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), .. more]);

    /// <summary>An account's balance over every committed entry (primary ledger).</summary>
    public static decimal AccountBalance(InMemoryKernel kernel, string account) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);

    /// <summary>The USD source amounts a party has on an account.</summary>
    public static decimal UsdBalance(InMemoryKernel kernel, string account, PartyRef party) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines)
            .Where(l => l.Account == account && l.Party == party && l.SourceAmount?.Currency.Code == Usd)
            .Sum(l => l.SourceAmount!.Value.Amount);

    /// <summary>The settlement a command made.</summary>
    public static SettlementApplied SettlementOf(InMemoryKernel kernel, Guid settlementId) =>
        kernel.State<SettlementState>(PaymentStreams.Settlement(Company, settlementId))?.Settlement
        ?? throw new InvalidOperationException($"No settlement {settlementId}.");
}
