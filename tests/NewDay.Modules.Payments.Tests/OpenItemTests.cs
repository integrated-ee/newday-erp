using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y1–Y4: every posted receivable or payable document opens its open item in the same transaction,
/// without changing what the document itself posts; a credit memo applies itself to its invoice as far as
/// the invoice is open.
/// </summary>
public sealed class OpenItemTests
{
    [Fact]
    public void Y1_posting_SI_1_opens_its_item_with_434_open_and_reference_13_and_posts_nothing_more()
    {
        // [SCENARIO] Y1: the item names the customer and the receivables account, keeps the invoice's dates and
        // amounts, and gets the reference from the company's scheme (EE-731 after the Estonian pack: SI-1 -> 13).
        var result = WithParties()
            .When(V1Invoice())
            .ThenEventsIn(PaymentStreams.OpenItem(Company, "SI-1"), Si1Opened())
            .ThenState(PaymentStreams.OpenItem(Company, "SI-1"), new OpenItemState(Si1Opened(), 434.00m, 434.00m, [], null))
            .ThenLines((Receivables, 434.00m), ("3000", -350.00m), ("2410", -84.00m))
            .ThenLedgerBalances();

        // Sales' own events are unchanged and come first; payments adds exactly the item.
        Assert.Equal(
            new[] { "sales.invoice-posted", "payments.item-opened" },
            result.Executed.Events.Select(e => ContractNameAttribute.Of(e.Event.GetType())).ToArray());
        Assert.True(Item(result, "SI-1").IsOpen);
    }

    [Fact]
    public void Y1_the_item_of_a_foreign_currency_invoice_keeps_both_amounts_and_the_rate()
    {
        // [SCENARIO] V7's USD invoice: 124.00 USD at 0.92 = 114.08 EUR on the receivable line, so the item too.
        var result = WithUsd().When(Invoice124(currency: Usd));

        var item = Item(result, "SI-1");
        Assert.Equal(Usd, item.Item.Currency);
        Assert.Equal(0.92m, item.Item.ExchangeRate);
        Assert.Equal((124.00m, 114.08m), (item.Item.Amount, item.Item.AmountAccounting));
        Assert.Equal((124.00m, 114.08m), (item.Remaining, item.RemainingAccounting));
        Assert.Equal(item.Item.AmountAccounting, Assert.Single(result.Executed.JournalEntries).Lines[0].Amount.Amount);
    }

    [Fact]
    public void Y2_a_credit_memo_opens_its_item_and_applies_itself_to_the_open_invoice()
    {
        // [SCENARIO] Y2: SC-1 credits SI-1 in full on 20 Nov: item SC-1 -434.00, one settlement with the credit
        // memo's command id, both items closed, and no journal entry beyond the credit memo's own.
        var creditMemo = CreditMemo("SI-1", Nov20);
        var sc1 = new OpenItemOpened("SC-1", OpenItemKinds.SalesCreditMemo, OpenItemRole.CreditMemo, C, CustomerName, Receivables, Nov20, Nov20, Nov20, Eur, 1m, -434.00m, -434.00m, null);
        var settlement = new SettlementApplied(creditMemo.CommandId, "SC-1", C, Receivables, Eur, Nov20, [new("SC-1", -434.00m, -434.00m), new("SI-1", 434.00m, 434.00m)], 0m, null);

        var result = WithSi1().When(creditMemo);

        Assert.Equal(
            Json(new Event[]
            {
                sc1,
                settlement,
                new OpenItemSettled("SC-1", creditMemo.CommandId, Nov20, -434.00m, -434.00m, ["SI-1"]),
                new OpenItemSettled("SI-1", creditMemo.CommandId, Nov20, 434.00m, 434.00m, ["SC-1"]),
            }),
            Json(PaymentEvents(result.Executed)));
        Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(
            Json(new SettlementState(settlement, null)),
            Json(result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, creditMemo.CommandId))));
        Assert.Equal((0m, 0m), (Item(result, "SI-1").Remaining, Item(result, "SI-1").RemainingAccounting));
        Assert.Equal((0m, 0m), (Item(result, "SC-1").Remaining, Item(result, "SC-1").RemainingAccounting));
        Assert.Equal(
            Json(new ItemSettlement(creditMemo.CommandId, Nov20, 434.00m, 434.00m, ["SC-1"], null)),
            Json(Assert.Single(Item(result, "SI-1").Settlements)));
        Assert.Equal(0m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y3_a_credit_memo_of_a_partly_paid_invoice_applies_what_is_open_and_leaves_the_rest_as_credit()
    {
        // [SCENARIO] Y3: SI-1 paid 200.00 by PR-1, then credited in full: the settlement takes 234.00, SC-1 keeps
        // -200.00 open, which the customer's balance shows as a credit.
        var creditMemo = CreditMemo("SI-1", Nov20);

        var result = WithSi1()
            .GivenExecuted(ReceiveFor(200.00m, Apply("SI-1")))
            .When(creditMemo);

        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, creditMemo.CommandId));
        Assert.NotNull(settlement);
        Assert.Equal(Json(new SettlementLine[] { new("SC-1", -234.00m, -234.00m), new("SI-1", 234.00m, 234.00m) }), Json(settlement.Settlement.Lines));
        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.Equal((-200.00m, -200.00m), (Item(result, "SC-1").Remaining, Item(result, "SC-1").RemainingAccounting));
        Assert.Equal(-200.00m, Balance(result.Kernel, Receivables, C));
    }

    [Fact]
    public void Y3_a_credit_memo_of_a_fully_paid_invoice_opens_its_item_and_settles_nothing()
    {
        var result = WithSi1()
            .GivenExecuted(ReceiveFor(434.00m, Apply("SI-1")))
            .When(CreditMemo("SI-1", Nov20));

        Assert.DoesNotContain(PaymentEvents(result.Executed), e => e is SettlementApplied);
        Assert.Equal(-434.00m, Item(result, "SC-1").Remaining);
        Assert.Empty(Item(result, "SC-1").Settlements);
    }

    [Fact]
    public void Y4_a_second_item_with_the_same_document_number_is_refused_and_nothing_is_posted()
    {
        // [SCENARIO] Y4: document numbers identify items across sources; another module (the test payables module,
        // through OpenItems.Open) opening an item numbered SI-1 while the invoice SI-1 has one would merge two
        // documents, so its whole posting is refused.
        var result = WithSi1()
            .GivenExecuted(OtherModuleVendorCreated())
            .When(OtherModuleBill("SI-1", 100.00m))
            .ThenRefused(PaymentErrors.OpenItemExists, "documentNo");

        Assert.Equal(434.00m, Item(result, "SI-1").Item.Amount);
        Assert.DoesNotContain(result.Kernel.Journal, e => e.Entry.Lines.Any(l => l.Account == TestPayablesModule.PayablesAccount));
    }

    [Fact]
    public void Any_module_opens_a_payables_item_through_OpenItems_Open()
    {
        // [SCENARIO] Model: OpenItems.Open is the public way for a module to open items for its documents. The test
        // payables module opens its bill's item in the bill's transaction: negative, on 2100, naming the vendor.
        var vendor = PurchasesGiven.Party(OtherModuleVendor);
        var result = WithParties().GivenExecuted(OtherModuleVendorCreated()).When(OtherModuleBill("B-1", 1000.00m, reference: "RF18539007547034"));

        var item = Item(result, "B-1");
        Assert.Equal((vendor, OtherModuleVendorName, Payables), (item.Item.Party, item.Item.PartyName, item.Item.Account));
        Assert.Equal((OpenItemRole.Invoice, TestPayablesModule.BillKind), (item.Item.Role, item.Item.Kind));
        Assert.Equal((-1000.00m, -1000.00m), (item.Remaining, item.RemainingAccounting));
        Assert.Equal("RF18539007547034", item.Item.PaymentReference);
        Assert.Equal(-1000.00m, Balance(result.Kernel, Payables, vendor));
        Assert.Equal(new[] { "test-payables.bill-posted", "payments.item-opened" }, result.Executed.Events.Select(e => ContractNameAttribute.Of(e.Event.GetType())).ToArray());
    }

    [Fact]
    public void A_purchase_invoice_opens_its_payables_item_naming_the_vendor()
    {
        // [SCENARIO] Model, Y16's given: a posted purchase invoice (PurchasesGiven: the seam to #66) has an open item
        // of -total on 2100 for vendor V, due after its terms, and no payment reference (open question 17).
        var result = WithParties().When(PurchaseInvoice("PI-1", 1000.00m));

        var item = Item(result, "PI-1");
        Assert.Equal((V, VendorName, Payables, PurchasesGiven.InvoiceKind, OpenItemRole.Invoice), (item.Item.Party, item.Item.PartyName, item.Item.Account, item.Item.Kind, item.Item.Role));
        Assert.Equal((Eur, 1m, -1000.00m, -1000.00m), (item.Item.Currency, item.Item.ExchangeRate, item.Item.Amount, item.Item.AmountAccounting));
        Assert.Equal(Nov5, item.Item.PostingDate);
        Assert.Null(item.Item.PaymentReference);
        Assert.True(item.Item.DueDate > Nov5, "a purchase invoice is due after its payment terms");
        Assert.Equal(-1000.00m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void Without_the_payments_module_a_sales_invoice_posts_exactly_as_in_slice_1()
    {
        // [SCENARIO] Model: payments is a module beside sales; Slice 1 does not depend on it.
        var result = Scenario.For(new Finance.FinanceModule(), new SalesModule(), new Localization.EU.EuLocalizationModule(), new Localization.EE.EstonianLocalizationModule())
            .GivenExecuted(NewCompany(), ApplyPack(), NewCustomer())
            .When(V1Invoice());

        Assert.Equal(new[] { "sales.invoice-posted" }, result.Executed.Events.Select(e => ContractNameAttribute.Of(e.Event.GetType())).ToArray());
    }
}
