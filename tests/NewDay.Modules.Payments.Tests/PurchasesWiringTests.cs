using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Payments phase 2, once purchasing (#66) is on main: purchase credit memos settle like sales credit memos (Y2, Y3),
/// the customer and vendor lists show the ledger balance the records show (also after payments), the vendor record
/// offers its open items and "Record payment", and the Estonian pack version that brings PR, PM and the payment
/// setup gives a company on the previous version exactly those (as purchases' P4 did for PI and PC).
/// </summary>
public sealed class PurchasesWiringTests
{
    private static PostPurchaseCreditMemo PurchaseCreditMemo(string invoiceNo, DateOnly postingDate, Guid? commandId = null) =>
        new(commandId ?? Id(), invoiceNo, postingDate);

    [Fact]
    public void A_purchase_credit_memo_opens_its_item_and_applies_itself_to_the_open_invoice()
    {
        // [SCENARIO] Y2 on the payables side: PC-1 credits PI-1 (1000.00) in full; one settlement with the credit memo's
        // command id closes both, and nothing beyond the credit memo's own entry posts.
        var creditMemo = PurchaseCreditMemo("PI-1", Nov20);

        var result = WithParties().GivenExecuted(PurchaseInvoice("PI-1", 1000.00m)).When(creditMemo);

        var pc1 = Item(result, "PC-1");
        Assert.Equal((OpenItemKinds.PurchaseCreditMemo, OpenItemRole.CreditMemo, V, Payables), (pc1.Item.Kind, pc1.Item.Role, pc1.Item.Party, pc1.Item.Account));
        Assert.Equal((1000.00m, 0m), (pc1.Item.Amount, pc1.Remaining));
        Assert.Equal(0m, Item(result, "PI-1").Remaining);
        var settlement = result.Kernel.State<SettlementState>(PaymentStreams.Settlement(Company, creditMemo.CommandId));
        Assert.Equal(Json(new SettlementLine[] { new("PC-1", 1000.00m, 1000.00m), new("PI-1", -1000.00m, -1000.00m) }), Json(settlement?.Settlement.Lines));
        Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(0m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public void Crediting_a_part_paid_purchase_invoice_leaves_a_credit_with_the_vendor()
    {
        // [SCENARIO] Y3 on the payables side (issue #67 review note b): PI-1 1000.00, 400.00 paid by PM-1, then credited
        // in full: the settlement takes the 600.00 still open; PC-1 keeps 400.00 open, which the vendor owes back.
        var result = WithParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m), Pay(400.00m, applications: Apply("PI-1")))
            .When(PurchaseCreditMemo("PI-1", Nov20));

        Assert.Equal(0m, Item(result, "PI-1").Remaining);
        Assert.Equal((400.00m, 400.00m), (Item(result, "PC-1").Remaining, Item(result, "PC-1").RemainingAccounting));
        Assert.Equal(400.00m, Balance(result.Kernel, Payables, V));
    }

    [Fact]
    public async Task The_customer_and_vendor_lists_show_the_ledger_balance_after_payments()
    {
        // [SCENARIO] Issue #67 review note a: a list must agree with the record, which reads the ledger. After SI-1 is
        // paid, C's balance is 0 in both; after PI-1 is half paid, V is owed 500.00 in both.
        var kernel = NewKernel(
            NewCustomer(), NewVendor(), V1Invoice(), ReceiveFor(434.00m, Apply("SI-1")), PurchaseInvoice("PI-1", 1000.00m), Pay(500.00m, applications: Apply("PI-1")));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var everything = new QueryRequest(new Dictionary<string, string>(), null, 100);

        var customers = await Assert.Single(kernel.Catalog.Queries, q => q.Name == SalesReadNames.CustomerList).Read(scope, everything, Ct);
        var vendors = await Assert.Single(kernel.Catalog.Queries, q => q.Name == PurchaseReadNames.VendorList).Read(scope, everything, Ct);

        Assert.Equal(0m, Assert.Single(customers.Rows.Cast<CustomerListRow>()).Balance);
        Assert.Equal(500.00m, Assert.Single(vendors.Rows.Cast<VendorListRow>()).Balance);
        Assert.Equal(-500.00m, Balance(kernel, Payables, V));
    }

    [Fact]
    public void The_vendor_record_lists_its_open_items_and_offers_record_payment_made()
    {
        var vendor = Assert.Single(ModuleCatalog.Build(AllModules()).RecordReads, r => r.Entity == PurchaseReadNames.Vendor);

        Assert.Equal("partyId", Assert.Single(vendor.Related, r => r.Query == PaymentReadNames.OpenItemList).Filter);
        var action = Assert.Single(vendor.Actions, a => a.Command == "payment.record-made");
        Assert.Equal("$self", action.Prefill["vendorId"]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void A_company_on_an_earlier_pack_version_gets_exactly_what_is_new_and_the_payment_setup(int version)
    {
        // [SCENARIO] Open question 12 / ADR 0009 item 5: packs add only what is new. A company on version 4 (no sales
        // quote series yet) gets SQ, PR and PM; one on version 5 (CRM's SQ) gets PR and PM; both get the payment setup
        // EE-731, 3510, 4510 from the payments slot, and nothing else runs again.
        string[] newIn5 = ["number-series:" + EstonianNumberSeries.SalesQuote];
        string[] newIn6 = ["number-series:" + EstonianNumberSeries.PaymentReceived, "number-series:" + EstonianNumberSeries.PaymentMade];
        var missing = version == 4 ? [.. newIn5, .. newIn6] : newIn6;
        bool IsNew(SetupStep step) => missing.Contains(step.Key, StringComparer.Ordinal);
        var pack = EstonianSetup.Pack;
        var earlier = new SetupPack(pack.Code, version, "EE", [.. pack.Steps.Where(s => !IsNew(s))]);
        var onEarlier = Scenario.For(new FinanceModule(), new EuLocalizationModule(), new PreviousPack(earlier))
            .GivenExecuted(NewCompany())
            .When(ApplyPack());
        Assert.True(onEarlier.Executed.Committed, "Test setup: the earlier version must apply; got " + Json(onEarlier.Executed.Errors));

        var upgrade = Scenario.For(AllModules());
        foreach (var recorded in onEarlier.Kernel.Log)
        {
            upgrade.Given(recorded.Stream, recorded.Event);
        }

        var result = upgrade.When(ApplyPack());

        Command[] expected =
        [
            .. pack.Steps.Where(IsNew).Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key))),
            new SetPaymentSetup(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, "payment-setup"), EstonianReferenceNumber.SchemeCode, Gains, Losses),
        ];
        Assert.Equal(missing.Length + 1, expected.Length);
        Assert.Equal(Json(expected), Json(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        result.ThenState(FinanceStreams.SetupPack(Company, pack.Code), new AppliedSetupPackState(pack.Code, pack.Version));
        Assert.Equal("PR-", result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, PaymentNumberSeries.Received))?.Prefix);
        Assert.Equal("PM-", result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, PaymentNumberSeries.Made))?.Prefix);
        Assert.Equal(version == 4, result.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, EstonianNumberSeries.SalesQuote)) is not null && onEarlier.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, EstonianNumberSeries.SalesQuote)) is null);
        Assert.Equal(Json(new PaymentSetupState(EstonianReferenceNumber.SchemeCode, Gains, Losses)), Json(result.Kernel.State<PaymentSetupState>(PaymentStreams.Setup(Company))));
    }

    /// <summary>Supplies the Estonian pack code with the previous version's content.</summary>
    private sealed class PreviousPack(SetupPack pack) : IModule
    {
        public string Name => "ee-previous";

        public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(pack));

        private sealed class Supplier(SetupPack pack) : IChainedProvider<SetupPackRequest, SetupPack?>
        {
            public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
                request.PackCode == pack.Code ? pack : previous;
        }
    }
}
