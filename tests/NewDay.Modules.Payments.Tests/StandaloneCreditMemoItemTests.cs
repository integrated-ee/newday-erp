using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md SCM30–SCM36 (#405): a credit memo whose invoice is not in New Day opens a credit
/// item of the existing kinds (<c>purchase-credit-memo</c>, <c>sales-credit-memo</c>, role credit memo) that applies to
/// nothing by itself, settles against the party's open invoices with <c>settlement.apply-credit-memo</c> (realised
/// exchange differences as payments §4), and is reversed with its document while nothing is applied.
/// </summary>
public sealed class StandaloneCreditMemoItemTests
{
    private static readonly DateOnly Nov22 = new(2026, 11, 22);
    private static readonly DateOnly Nov23 = new(2026, 11, 23);
    private static readonly DateOnly Nov25 = new(2026, 11, 25);
    private static readonly Guid VendorW = new("00000000-0000-4000-8000-00000000d0e2");

    /// <summary>A standalone credit memo of vendor V (unless given) with one EXEMPT line of <paramref name="amount"/>, so its total is the amount.</summary>
    private static PostStandalonePurchaseCreditMemo PurchaseMemo(decimal amount, DateOnly date, string number = "KR-1", string? currency = null, Guid? vendorId = null, Guid? commandId = null) =>
        new(commandId ?? Id(), vendorId ?? VendorV, number, date, date, [new PurchaseLine("Returned goods", 1m, amount, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], "OLD-1", null, currency);

    /// <summary>A standalone credit memo to customer C with one EXEMPT SERVICES line of <paramref name="amount"/>.</summary>
    private static PostStandaloneSalesCreditMemo SalesMemo(decimal amount, DateOnly date, Guid? customerId = null, string? currency = null, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId ?? CustomerC, date, "2025-0142", [new SalesLine("Discount", 1m, amount, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)], Currency: currency);

    private static ApplyCreditMemo ApplyMemo(string creditMemoNo, DateOnly date, params PaymentApplication[] applications) => new(Id(), creditMemoNo, date, applications);

    [Fact]
    public void SCM30_a_standalone_purchase_credit_memo_opens_a_credit_item_applied_to_nothing()
    {
        // [SCENARIO] SCM30.
        var result = WithParties().When(PurchaseMemo(297.60m, Nov20));

        Assert.True(result.Executed.Committed, "The standalone credit memo must post: " + Json(result.Executed.Errors));
        var opened = Assert.Single(PaymentEvents(result.Executed));
        Assert.Equal(
            Json(new OpenItemOpened("PC-1", OpenItemKinds.PurchaseCreditMemo, OpenItemRole.CreditMemo, V, VendorName, Payables, Nov20, Nov20, Nov20, Eur, 1m, 297.60m, 297.60m, null)),
            Json(opened));
        var pc1 = Item(result, "PC-1");
        Assert.Equal((297.60m, 297.60m), (pc1.Remaining, pc1.RemainingAccounting));
        Assert.Empty(pc1.Settlements);
        Assert.Equal(297.60m, Balance(result.Kernel, Payables, V));
        Assert.Contains(OpenItemReads.All(result.Kernel, OpenItemReads.Filters(VendorV), 10), r => r.Number == "PC-1" && r.Remaining == 297.60m);
    }

    [Fact]
    public void SCM31_the_credit_item_settles_part_of_an_open_invoice_of_the_same_vendor()
    {
        // [SCENARIO] SCM31.
        var apply = ApplyMemo("PC-1", Nov22, Apply("PI-1"));

        var result = WithParties().GivenExecuted(PurchaseInvoice("PI-1", 1000.00m), PurchaseMemo(297.60m, Nov20)).When(apply);

        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, apply.CommandId));
        Assert.Equal(Json(new SettlementLine[] { new("PC-1", 297.60m, 297.60m), new("PI-1", -297.60m, -297.60m) }), Json(settlement?.Settlement.Lines));
        Assert.Equal(0m, Item(result, "PC-1").Remaining);
        Assert.Equal((-702.40m, -702.40m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Empty(result.Executed.JournalEntries); // no exchange difference in EUR
        Assert.Equal(-702.40m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void SCM32_a_USD_credit_item_applied_to_a_USD_invoice_booked_at_another_rate_realises_the_difference()
    {
        // [SCENARIO] SCM32: PI-1 1000.00 USD at 0.92 (920.00); PC-1 216.20 USD at 0.8650 (187.01). PI-1's part
        // round(920.00 × 216.20 / 1000.00) = 198.90; D = 187.01 − 198.90 = −11.89: a gain of 11.89.
        var result = WithUsd(UsdRate(new DateOnly(2026, 11, 21), 0.8650m))
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m, currency: Usd), PurchaseMemo(216.20m, Nov21, currency: Usd))
            .When(ApplyMemo("PC-1", Nov21, Apply("PI-1")));

        Assert.True(result.Executed.Committed, "The application must commit: " + Json(result.Executed.Errors));
        Assert.Equal((216.20m, 187.01m), (Item(result, "PC-1").Item.Amount, Item(result, "PC-1").Item.AmountAccounting));
        var exchange = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("PC-1", Nov21), (exchange.DocumentNo, exchange.PostingDate));
        Assert.Equal(new[] { (Payables, 11.89m), (Gains, -11.89m) }, AccountsAndAmounts(exchange));
        Assert.Equal(V, exchange.Lines[0].Party);
        Assert.Equal(0m, exchange.Lines[0].SourceAmount?.Amount);
        Assert.Equal((0m, 0m), (Item(result, "PC-1").Remaining, Item(result, "PC-1").RemainingAccounting));
        Assert.Equal((-783.80m, -721.10m), (Item(result, "PI-1").Remaining, Item(result, "PI-1").RemainingAccounting));
        Assert.Equal(-721.10m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void SCM33_the_credit_item_applies_only_to_the_same_party_and_currency()
    {
        // [SCENARIO] SCM33.
        var givens = WithUsd()
            .GivenExecuted(
                NewVendor(VendorW, "Teine Tarnija OÜ"),
                PurchaseMemo(297.60m, Nov20),
                PurchaseInvoice("PI-1", 500.00m, vendorId: VendorW),
                PurchaseInvoice("PI-2", 500.00m, currency: Usd),
                V1Invoice());

        givens.When(ApplyMemo("PC-1", Nov22, Apply("PI-1"))).ThenRefused("settlement.party-mismatch", "applications[0].documentNo");
        givens.When(ApplyMemo("PC-1", Nov22, Apply("PI-2"))).ThenRefused("settlement.currency-mismatch", "applications[0].documentNo");
        givens.When(ApplyMemo("PC-1", Nov22, Apply("SI-1"))).ThenRefused("settlement.party-mismatch", "applications[0].documentNo");
    }

    [Fact]
    public void SCM34_reversing_an_unapplied_standalone_credit_memo_reverses_its_item_in_the_same_commit()
    {
        // [SCENARIO] SCM34.
        var result = WithParties().GivenExecuted(PurchaseMemo(297.60m, Nov20)).When(new ReversePurchaseCreditMemo(Id(), "PC-1", Nov25));

        Assert.True(result.Executed.Committed, "The reversal must commit: " + Json(result.Executed.Errors));
        Assert.Equal(Json(new OpenItemReversed("PC-1", Nov25)), Json(Assert.Single(PaymentEvents(result.Executed))));
        Assert.Equal(Nov25, Item(result, "PC-1").ReversedOn);
        Assert.Equal((0m, 0m), (Item(result, "PC-1").Remaining, Item(result, "PC-1").RemainingAccounting));
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
        Assert.Contains(OpenItemReads.All(result.Kernel, OpenItemReads.Filters(VendorV, OpenItemStatus.Reversed), 10), r => r.Number == "PC-1");
    }

    [Fact]
    public void SCM35_an_applied_credit_memo_cannot_be_reversed_until_its_settlement_is_unapplied()
    {
        // [SCENARIO] SCM35.
        var apply = ApplyMemo("PC-1", Nov22, Apply("PI-1"));
        var kernel = NewKernel(NewVendor(), PurchaseInvoice("PI-1", 1000.00m), PurchaseMemo(297.60m, Nov20), apply);

        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ReversePurchaseCreditMemo(Id(), "PC-1", Nov25)));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == "open-item.applied");
        Assert.Equal(("creditMemoNo", "settlement.unapply"), (error.Field, error.Suggestion?.Command));
        Assert.Single(Entries(kernel, "PC-1"));

        Run(kernel, Unapply(apply.CommandId, Nov23));
        Run(kernel, new ReversePurchaseCreditMemo(Id(), "PC-1", Nov25));
        Assert.Equal((-1000.00m, -1000.00m), (Item(kernel, "PI-1").Remaining, Item(kernel, "PI-1").RemainingAccounting));
        Assert.Equal(Nov25, Item(kernel, "PC-1").ReversedOn);
        Assert.Equal(-1000.00m, Balance(kernel, Payables, V));
    }

    [Fact]
    public void SCM36_a_standalone_sales_credit_memo_opens_a_credit_item_that_settles_against_an_invoice()
    {
        // [SCENARIO] SCM36.
        var kernel = NewKernel(NewCustomer(), NewVendor(), V1Invoice());

        var posted = Run(kernel, SalesMemo(124.00m, Nov20));

        Assert.Equal(
            Json(new OpenItemOpened("SC-1", OpenItemKinds.SalesCreditMemo, OpenItemRole.CreditMemo, C, CustomerName, Receivables, Nov20, Nov20, Nov20, Eur, 1m, -124.00m, -124.00m, null)),
            Json(Assert.Single(PaymentEvents(posted))));
        Assert.Equal(434.00m, Item(kernel, "SI-1").Remaining); // not applied by itself

        Run(kernel, ApplyMemo("SC-1", Nov22, Apply("SI-1")));

        Assert.Equal(310.00m, Item(kernel, "SI-1").Remaining);
        Assert.Equal(0m, Item(kernel, "SC-1").Remaining);
        Assert.Equal(310.00m, Balance(kernel, Receivables, C));
    }

    [Fact]
    public void SCM36_reversing_an_unapplied_standalone_sales_credit_memo_reverses_its_item()
    {
        var kernel = NewKernel(NewCustomer(), NewVendor(), SalesMemo(124.00m, Nov20));

        var reversed = Run(kernel, new ReverseSalesCreditMemo(Id(), "SC-1", Nov25));

        Assert.Equal(Json(new OpenItemReversed("SC-1", Nov25)), Json(Assert.Single(PaymentEvents(reversed))));
        Assert.Equal(0m, Balance(kernel, Receivables, C));
    }
}
