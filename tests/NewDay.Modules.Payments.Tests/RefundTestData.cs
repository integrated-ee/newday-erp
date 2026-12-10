using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Givens of docs/specs/refunds.md on top of <see cref="PaymentsTestData"/>: vendor W; PI-1 1000.00 of V and PM-1 1200.00
/// to V on 10 Nov applying it (PM-1 open +200.00, an over-payment); SI-1 434.00 of C and PR-1 500.00 from C on 10 Nov
/// applying it (PR-1 open -66.00); the vendor and customer refund commands.
/// </summary>
public static class RefundTestData
{
    public static readonly Guid VendorW = new("00000000-0000-4000-8000-00000000d0e2");

    public const string VendorWName = "Teine Tarnija OÜ";

    public static readonly DateOnly Nov25 = new(2026, 11, 25);
    public static readonly DateOnly Nov26 = new(2026, 11, 26);

    /// <summary>The kind of a refund from a vendor on its open item.</summary>
    public const string VendorRefundKind = "vendor-refund";

    /// <summary>The kind of a refund to a customer on its open item.</summary>
    public const string CustomerRefundKind = "customer-refund";

    public static PartyRef W => PurchasesGiven.Party(VendorW);

    /// <summary>A refund from V (unless given) into 1020 on 20 Nov (unless given).</summary>
    public static RecordVendorRefund VendorRefund(
        decimal amount,
        DateOnly? postingDate = null,
        string? currency = null,
        decimal? bankAmount = null,
        Guid? vendorId = null,
        string bankAccount = Bank,
        Guid? commandId = null,
        params PaymentApplication[] applications) =>
        new(commandId ?? Id(), vendorId ?? VendorV, postingDate ?? Nov20, bankAccount, amount, currency, null, applications.Length == 0 ? null : applications, null, bankAmount);

    /// <summary>A refund to C (unless given) from 1020 on 20 Nov (unless given).</summary>
    public static RecordCustomerRefund CustomerRefund(
        decimal amount,
        DateOnly? postingDate = null,
        string? currency = null,
        decimal? bankAmount = null,
        Guid? customerId = null,
        string bankAccount = Bank,
        Guid? commandId = null,
        params PaymentApplication[] applications) =>
        new(commandId ?? Id(), customerId ?? CustomerC, postingDate ?? Nov20, bankAccount, amount, currency, null, applications.Length == 0 ? null : applications, null, bankAmount);

    /// <summary>A purchase credit memo crediting <paramref name="invoiceNo"/> in full.</summary>
    public static PostPurchaseCreditMemo PurchaseCreditMemo(string invoiceNo, DateOnly postingDate) => new(Id(), invoiceNo, postingDate);

    /// <summary>The parties (C, D, V) and vendor W.</summary>
    public static Scenario WithRefundParties() => WithParties().GivenExecuted(PurchasesGiven.Vendor(VendorW, VendorWName));

    /// <summary>PI-1 1000.00 of V and PM-1 1200.00 on 10 Nov applying it: PM-1 open +200.00.</summary>
    public static Scenario WithOverpaidPm1() =>
        WithRefundParties().GivenExecuted(PurchaseInvoice("PI-1", 1000.00m), Pay(1200.00m, applications: Apply("PI-1")));

    /// <summary>SI-1 434.00 of C and PR-1 500.00 on 10 Nov applying it: PR-1 open -66.00 (payments Y13).</summary>
    public static Scenario WithOverpaidPr1() => WithRefundParties().GivenExecuted(V1Invoice(), ReceiveFor(500.00m, Apply("SI-1")));

    /// <summary>The payment as <c>payments.payment-recorded</c> records a EUR refund (no bank amount, no suggestions).</summary>
    public static PaymentRecorded Recorded(string no, PaymentDirection direction, PartyRef party, string partyName, string control, DateOnly date, decimal amount) =>
        new(no, direction, party, partyName, Bank, control, date, Eur, 1m, amount, amount, null, []);

    /// <summary>A refund's open item in EUR as the spec opens it (role payment, due = posted = dated).</summary>
    public static OpenItemOpened RefundItem(string no, string kind, PartyRef party, string partyName, string account, DateOnly date, decimal signedAmount) =>
        new(no, kind, OpenItemRole.Payment, party, partyName, account, date, date, date, Eur, 1m, signedAmount, signedAmount, null);

    /// <summary>A kernel with the refund parties and <paramref name="more"/>, each committed as its own plan.</summary>
    public static InMemoryKernel RefundKernel(params Command[] more) =>
        NewKernel([NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor(), PurchasesGiven.Vendor(VendorW, VendorWName), .. more]);

    /// <summary>The settlement a command made.</summary>
    public static SettlementApplied Settlement(InMemoryKernel kernel, Guid settlementId) =>
        kernel.State<SettlementState>(PaymentStreams.Settlement(Company, settlementId))?.Settlement
        ?? throw new InvalidOperationException($"No settlement {settlementId}.");

    /// <summary>Executes a command once (simulate first, which must change nothing and agree), returns the execution.</summary>
    public static ExecutionResult Try(InMemoryKernel kernel, Command command) => kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
}
