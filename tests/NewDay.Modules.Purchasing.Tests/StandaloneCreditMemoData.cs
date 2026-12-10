using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The givens of docs/specs/standalone-credit-memos.md (#405) on top of <see cref="PurchaseTestData"/>: vendor A
/// "Antares Cloud Inc" (FOREIGN, non-eu, no registration or VAT number), USD at 0.8650 from 1 Nov 2026, and the standalone
/// credit memos of SCM1 (V, KR-77), SCM4 (W, reverse charge) and SCM5 (A, a US vendor: 216.20 USD at RC-PURCHASE).
/// </summary>
public static class StandaloneCreditMemoData
{
    /// <summary>Vendor A of the spec: Antares Cloud Inc, a US vendor of reverse-charged services.</summary>
    public static readonly Guid VendorA = new("00000000-0000-4000-8000-00000000f0f3");

    public const string VendorAName = "Antares Cloud Inc";

    /// <summary>The USD rate of the spec: 0.8650 EUR per USD from 1 Nov 2026.</summary>
    public const decimal UsdRate0865 = 0.8650m;

    public static readonly DateOnly Nov1 = new(2026, 11, 1);
    public static readonly DateOnly Nov20 = new(2026, 11, 20);
    public static readonly DateOnly Nov21 = new(2026, 11, 21);
    public static readonly DateOnly Nov25 = new(2026, 11, 25);
    public static readonly DateOnly Nov30 = new(2026, 11, 30);
    public static readonly DateOnly Oct15 = new(2026, 10, 15);

    /// <summary>Vendor A: FOREIGN posting group (payables 2100), 30 days, treatment non-eu, no registration or VAT number.</summary>
    public static CreateVendor NewVendorA(Guid? commandId = null) =>
        new(commandId ?? Id(), VendorA, VendorAName, EstonianPostingGroups.Foreign, 30, null, null, "100 Main St, Springfield", VatTreatment: PartyVatTreatment.NonEu);

    /// <summary>SCM1: V's credit memo KR-77 of 20 Nov for its invoice A-0999 of 15 Oct (not in New Day): 2 × 100.00 to 4000 and 1 × 40.00 to 4100, STANDARD.</summary>
    public static PostStandalonePurchaseCreditMemo Scm1(Guid? commandId = null, string vendorCreditMemoNo = "KR-77", DateOnly? postingDate = null) =>
        new(
            commandId ?? Id(),
            VendorV,
            vendorCreditMemoNo,
            Nov20,
            postingDate ?? Nov20,
            [Line(2m, 100.00m, "Paper"), Line(1m, 40.00m, "Courier", OtherExpenses)],
            OriginalInvoiceNo: "A-0999",
            OriginalInvoiceDate: Oct15);

    /// <summary>A standalone credit memo of <paramref name="vendor"/> dated and posted <paramref name="date"/> with these lines.</summary>
    public static PostStandalonePurchaseCreditMemo Standalone(Guid vendor, string vendorCreditMemoNo, DateOnly date, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorCreditMemoNo, date, date, lines);

    /// <summary>SCM4: W's credit note IE-77-CN of 20 Nov: 1 × 200.00 to 4100 at RC-PURCHASE.</summary>
    public static PostStandalonePurchaseCreditMemo Scm4() =>
        Standalone(VendorW, "IE-77-CN", Nov20, Line(1m, 200.00m, "Hosting", OtherExpenses, EstonianTaxCategories.ReverseChargePurchase));

    /// <summary>SCM5, a US vendor's credit note ABCD1234-0005-CN-01 of 21 Nov for ABCD1234-0005: 1 × 216.20 USD to 4100 at RC-PURCHASE.</summary>
    public static PostStandalonePurchaseCreditMemo Scm5(Guid? commandId = null) =>
        new(
            commandId ?? Id(),
            VendorA,
            "ABCD1234-0005-CN-01",
            Nov21,
            Nov21,
            [Line(1m, 216.20m, "Cloud API", OtherExpenses, EstonianTaxCategories.ReverseChargePurchase)],
            OriginalInvoiceNo: "ABCD1234-0005",
            Currency: Usd);

    public static ReversePurchaseCreditMemo Reverse(string creditMemoNo, DateOnly postingDate, Guid? commandId = null) =>
        new(commandId ?? Id(), creditMemoNo, postingDate);

    /// <summary>The pack, vendors V and W, vendor A and USD at 0.8650 from 1 Nov.</summary>
    public static Scenario WithAll() => WithPack().GivenExecuted(NewVendor(), NewVendorW(), NewVendorA(), CreateUsd(), UsdRate(Nov1, UsdRate0865));

    /// <summary>The events of a contract name in a result (the reversal's event is added by the implementation).</summary>
    public static Event[] EventsNamed(ExecutionResult result, string contract) =>
        [.. result.Events.Select(e => e.Event).Where(e => ContractNameAttribute.Of(e.GetType()) == contract)];

    /// <summary>The entries of a document number in a kernel, in journal order.</summary>
    public static JournalEntry[] EntriesOf(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo == documentNo).Select(e => e.Entry)];

    /// <summary>The balance of a vendor's USD source amounts on an account.</summary>
    public static decimal SourceBalance(InMemoryKernel kernel, string account, Guid vendor, string currency) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines)
            .Where(l => l.Account == account && l.Party == PurchaseStreams.Party(vendor) && l.SourceAmount?.Currency.Code == currency)
            .Sum(l => l.SourceAmount!.Value.Amount);
}
