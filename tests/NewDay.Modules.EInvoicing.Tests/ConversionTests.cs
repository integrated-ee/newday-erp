using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec §7 (N49–N58): from an inbound e-invoice to a posted purchase invoice, by a person.</summary>
public sealed class ConversionTests
{
    private static readonly ProposedPurchaseLine[] Proposal =
    [
        new(1, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
        new(2, "4100", EstonianTaxCategories.Standard),
    ];

    [Fact]
    public void N49_a_person_assigns_the_vendor_of_an_unmatched_inbound_e_invoice()
    {
        // [SCENARIO] N49
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id)).When(new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV));

        result.ThenEventsIn(Inbound(D1Id), new InboundEInvoiceVendorAssigned(D1Id, VendorV));
        Assert.Equal(VendorV, result.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!.VendorId);
    }

    [Fact]
    public void N49_assigning_is_refused_to_an_agent_for_a_contradicting_or_unknown_vendor_and_for_an_unknown_or_closed_inbound()
    {
        // [SCENARIO] N49
        var kernel = NewKernel(null, SetUp(), NewVendorW(), Receive(D1(), D1Id));

        Assert.Equal(EInvoiceErrors.NeedsPerson, Assert.Single(Run(kernel, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV), Agent).Errors).Code);
        Assert.Equal("vendorId", Error(Run(kernel, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorW)), EInvoiceErrors.VendorMismatch).Field);
        Assert.Equal("vendorId", Error(Run(kernel, new AssignInboundEInvoiceVendor(Id(), D1Id, Guid.NewGuid())), EInvoiceErrors.VendorNotFound).Field);
        Assert.Equal("inboundId", Error(Run(kernel, new AssignInboundEInvoiceVendor(Id(), Guid.NewGuid(), VendorV)), EInvoiceErrors.InboundNotFound).Field);

        RunOk(kernel, new DiscardInboundEInvoice(Id(), D1Id, "Wrong file"));
        Assert.Equal("inboundId", Error(Run(kernel, new AssignInboundEInvoiceVendor(Id(), D1Id, VendorV)), EInvoiceErrors.InboundClosed).Field);
        Assert.Null(InboundState(kernel, D1Id)!.VendorId);
    }

    [Fact]
    public void N50_an_agent_records_a_proposal()
    {
        // [SCENARIO] N50: agents may propose; nothing is posted.
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).As(Agent).When(new ProposeInboundPurchaseInvoice(Id(), D1Id, Proposal));

        result.ThenEventsIn(Inbound(D1Id), new InboundPurchaseInvoiceProposed(D1Id, Proposal));
        Assert.Equal(Json(Proposal), Json(result.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!.Proposal));
        Assert.Empty(result.Kernel.Journal);
    }

    [Theory]
    [InlineData("missing", EInvoiceErrors.ProposalLinesInvalid, "lines")]
    [InlineData("repeated", EInvoiceErrors.ProposalLinesInvalid, "lines")]
    [InlineData("no such line", EInvoiceErrors.ProposalLinesInvalid, "lines")]
    [InlineData("unknown account", "account.not-found", "lines[0].account")]
    [InlineData("unknown category", "tax.category-not-found", "lines[0].taxCategory")]
    public void N50_a_proposal_names_each_received_line_once_with_a_real_account_and_category(string broken, string code, string field)
    {
        // [SCENARIO] N50
        ProposedPurchaseLine[] lines = broken switch
        {
            "missing" => [Proposal[0]],
            "repeated" => [Proposal[0], Proposal[0]],
            "no such line" => [Proposal[0], Proposal[1], new ProposedPurchaseLine(3, "4100", EstonianTaxCategories.Standard)],
            "unknown account" => [Proposal[0] with { Account = "9999" }, Proposal[1]],
            _ => [Proposal[0] with { TaxCategory = "NOPE" }, Proposal[1]],
        };

        WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).When(new ProposeInboundPurchaseInvoice(Id(), D1Id, lines)).ThenRefused(code, field);
    }

    [Fact]
    public void N51_a_person_posts_the_purchase_invoice_and_the_inbound_e_invoice_is_converted_in_the_same_commit()
    {
        // [SCENARIO] N51: exactly purchases P21's entry, the link on the posted event, and the conversion contributed.
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).When(BookD1(D1Id));

        result.ThenNumbers("PI-1")
            .ThenLines((EstonianAccounts.Payables, -421.60m), (EstonianAccounts.Purchases, 300.00m), ("4100", 40.00m), (EstonianAccounts.VatDeductible, 81.60m))
            .ThenEventsIn(Inbound(D1Id), new InboundEInvoiceConverted(D1Id, "PI-1", VendorV))
            .ThenLedgerBalances();
        Assert.Equal(D1Id, OneEvent<PurchaseInvoicePosted>(result.Executed).InboundEInvoiceId);
        var state = result.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!;
        Assert.Equal((InboundEInvoiceStatus.Converted, "PI-1"), (state.Status, state.PurchaseInvoiceNo));
    }

    [Fact]
    public void N51_a_purchase_invoice_without_a_link_is_untouched_by_e_invoicing()
    {
        // [SCENARIO] N51: no link, no e-invoicing event (purchases P21 unchanged).
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).When(BookD1(D1Id) with { InboundEInvoiceId = null });

        result.ThenNumbers("PI-1");
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is InboundEInvoiceConverted);
        Assert.Null(OneEvent<PurchaseInvoicePosted>(result.Executed).InboundEInvoiceId);
        Assert.Equal(InboundEInvoiceStatus.Received, result.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!.Status);
    }

    [Fact]
    public void N52_an_agent_cannot_convert_and_nothing_is_posted_or_drawn()
    {
        // [SCENARIO] N52
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));
        var logged = kernel.Log.Count;

        var result = Run(kernel, BookD1(D1Id), Agent);

        Assert.False(result.Committed);
        Assert.Equal("inboundEInvoiceId", Error(result, EInvoiceErrors.NeedsPerson).Field);
        Assert.Equal(logged, kernel.Log.Count);
        Assert.Empty(kernel.Journal);
        Assert.Equal(0, kernel.LastSequence(Company, PurchaseNumberSeries.Invoice));
    }

    [Fact]
    public void N53_the_vendor_number_total_and_currency_must_be_the_e_invoices()
    {
        // [SCENARIO] N53
        Scenario Given() => WithCompany()
            .GivenExecuted(SetUp(), NewVendorW(), new CreateCurrency(Id(), "USD", "US dollar", 2), new SetExchangeRate(Id(), "USD", Nov1, 0.92m))
            .GivenExecuted(Receive(D1(), D1Id, VendorV));

        Given().When(BookD1(D1Id, vendor: VendorW)).ThenRefused(EInvoiceErrors.InboundVendorMismatch, "vendorId");
        Given().When(BookD1(D1Id, number: "A-1002")).ThenRefused(EInvoiceErrors.InboundNumberMismatch, "vendorInvoiceNo");
        Given().When(BookD1(D1Id, lines: [new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard), new PurchaseLine("Courier", 1m, 39.00m, "4100", EstonianTaxCategories.Standard)]))
            .ThenRefused(EInvoiceErrors.InboundTotalMismatch, "lines");
        Given().When(BookD1(D1Id, currency: "USD")).ThenRefused(EInvoiceErrors.InboundCurrencyMismatch, "currency");

        // " a-1001 " is the same number (trimmed, case-insensitive), as for duplicates.
        Assert.True(Given().When(BookD1(D1Id, number: " a-1001 ")).Executed.Succeeded);
    }

    [Fact]
    public void N54_closed_credit_note_unreadable_and_unknown_inbound_e_invoices_cannot_be_booked()
    {
        // [SCENARIO] N54
        var creditNote = D1("CN-1") with { Kind = EInvoiceKind.CreditNote, PrecedingInvoice = new EInvoicePrecedingInvoice("A-1000", null) };
        Guid converted = Guid.NewGuid(), discarded = Guid.NewGuid(), credit = Guid.NewGuid(), unreadable = Guid.NewGuid();
        var kernel = NewKernel(
            null,
            SetUp(),
            Receive(D1(), converted, VendorV, messageId: "m-1"),
            Receive(D1("A-2001"), discarded, VendorV, messageId: "m-2"),
            new DiscardInboundEInvoice(Id(), discarded, "Duplicate on paper"),
            Receive(creditNote, credit, VendorV, messageId: "m-3"),
            Receive(null, unreadable, messageId: "m-4"));
        RunOk(kernel, BookD1(converted));

        Assert.Equal("inboundEInvoiceId", Error(Run(kernel, BookD1(converted, number: "A-1001")), EInvoiceErrors.InboundClosed).Field);
        Assert.Equal("inboundEInvoiceId", Error(Run(kernel, BookD1(discarded, number: "A-2001")), EInvoiceErrors.InboundClosed).Field);
        Assert.Equal("inboundEInvoiceId", Error(Run(kernel, BookD1(credit, number: "CN-1")), EInvoiceErrors.InboundNotAnInvoice).Field);
        Assert.Equal("inboundEInvoiceId", Error(Run(kernel, BookD1(unreadable, number: "X-1")), EInvoiceErrors.InboundUnreadable).Field);
        Assert.Equal("inboundEInvoiceId", Error(Run(kernel, BookD1(Guid.NewGuid(), number: "X-2")), EInvoiceErrors.InboundNotFound).Field);
        Assert.Single(kernel.Journal);
    }

    [Fact]
    public void N55_an_unmatched_e_invoice_is_booked_for_a_vendor_whose_registration_number_is_the_sellers()
    {
        // [SCENARIO] N55
        WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id)).When(BookD1(D1Id))
            .ThenEventsIn(Inbound(D1Id), new InboundEInvoiceConverted(D1Id, "PI-1", VendorV));

        WithCompany().GivenExecuted(SetUp(), NewVendorW(), Receive(D1(), D1Id)).When(BookD1(D1Id, vendor: VendorW))
            .ThenRefused(EInvoiceErrors.InboundVendorMismatch, "vendorId");
    }

    [Fact]
    public void N56_a_person_discards_with_a_reason_and_reopens_back_to_the_status_before()
    {
        // [SCENARIO] N56: D1 with a total that breaks BR-CO-15 needs attention; discarding and reopening keeps that.
        var discard = new DiscardInboundEInvoice(Id(), D1Id, "Entered by hand as PI-7");
        var discarded = WithCompany().GivenExecuted(SetUp(), Receive(D1(total: 421.00m), D1Id, VendorV)).When(discard);
        discarded.ThenEventsIn(Inbound(D1Id), new InboundEInvoiceDiscarded(D1Id, "Entered by hand as PI-7"));
        var state = discarded.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!;
        Assert.Equal((InboundEInvoiceStatus.Discarded, "Entered by hand as PI-7"), (state.Status, state.DiscardReason));

        var reopened = WithCompany().GivenExecuted(SetUp(), Receive(D1(total: 421.00m), D1Id, VendorV), discard).When(new ReopenInboundEInvoice(Id(), D1Id, "Not entered after all"));
        reopened.ThenEventsIn(Inbound(D1Id), new InboundEInvoiceReopened(D1Id, "Not entered after all"));
        var after = reopened.Kernel.State<InboundEInvoiceState>(Inbound(D1Id))!;
        Assert.Equal((InboundEInvoiceStatus.NeedsAttention, (string?)null), (after.Status, after.DiscardReason));
    }

    [Fact]
    public void N56_discarding_and_reopening_are_refused_without_a_reason_to_agents_and_in_the_wrong_state()
    {
        // [SCENARIO] N56
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));

        Assert.Equal("reason", Error(Run(kernel, new DiscardInboundEInvoice(Id(), D1Id, "  ")), EInvoiceErrors.ReasonRequired).Field);
        Assert.Equal(EInvoiceErrors.NeedsPerson, Assert.Single(Run(kernel, new DiscardInboundEInvoice(Id(), D1Id, "spam"), Agent).Errors).Code);
        Assert.Equal("inboundId", Error(Run(kernel, new ReopenInboundEInvoice(Id(), D1Id, "why not")), EInvoiceErrors.NotDiscarded).Field);
        Assert.Equal("inboundId", Error(Run(kernel, new DiscardInboundEInvoice(Id(), Guid.NewGuid(), "x")), EInvoiceErrors.InboundNotFound).Field);

        RunOk(kernel, new DiscardInboundEInvoice(Id(), D1Id, "Wrong"));
        Assert.Equal(EInvoiceErrors.NeedsPerson, Assert.Single(Run(kernel, new ReopenInboundEInvoice(Id(), D1Id, "Right after all"), Agent).Errors).Code);
        Assert.Equal("reason", Error(Run(kernel, new ReopenInboundEInvoice(Id(), D1Id, "")), EInvoiceErrors.ReasonRequired).Field);

        var converted = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));
        RunOk(converted, BookD1(D1Id));
        Assert.Equal("inboundId", Error(Run(converted, new DiscardInboundEInvoice(Id(), D1Id, "late")), EInvoiceErrors.InboundClosed).Field);
    }

    [Fact]
    public void N56_reopening_is_refused_when_the_same_number_was_received_meanwhile()
    {
        // [SCENARIO] N56
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV, messageId: "m-1"));
        RunOk(kernel, new DiscardInboundEInvoice(Id(), D1Id, "Garbled PDF"));
        RunOk(kernel, Receive(D1(), Guid.NewGuid(), VendorV, messageId: "m-2"));

        var result = Run(kernel, new ReopenInboundEInvoice(Id(), D1Id, "Use the first one"));

        Assert.Equal("invoice.number", Error(result, EInvoiceErrors.DuplicateNumber).Field);
        Assert.Equal(InboundEInvoiceStatus.Discarded, InboundState(kernel, D1Id)!.Status);
    }

    [Fact]
    public void N57_a_booked_e_invoice_cannot_be_booked_again_by_hand()
    {
        // [SCENARIO] N57: purchases P25 still guards the vendor's number.
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));
        RunOk(kernel, BookD1(D1Id));

        var result = Run(kernel, BookD1(D1Id) with { CommandId = Id(), InboundEInvoiceId = null });

        Assert.Equal("vendorInvoiceNo", Error(result, "purchase-invoice.duplicate-vendor-invoice").Field);
    }

    [Fact]
    public async Task N58_the_inbound_record_shows_the_fields_and_the_proposal_and_offers_create_purchase_invoice()
    {
        // [SCENARIO] N58
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));
        Given(kernel, Agent, new ProposeInboundPurchaseInvoice(Id(), D1Id, [Proposal[0], Proposal[1] with { Account = "4100" }]));
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == EInvoicingReadNames.Inbound);
        Assert.Equal(EInvoicingStreams.InboundCategory, record.Category);

        var snapshot = await record.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), D1Id.ToString("D"), Ct);

        Assert.NotNull(snapshot);
        var view = JsonElement.Parse(KernelJson.Serialize(snapshot.Values));
        Assert.Equal("received", view.GetProperty("status").GetString());
        Assert.Equal("A-1001", view.GetProperty("number").GetString());
        Assert.Equal("2026-11-03", view.GetProperty("issueDate").GetString());
        Assert.Equal("2026-11-17", view.GetProperty("dueDate").GetString());
        Assert.Equal("EUR", view.GetProperty("currency").GetString());
        Assert.Equal(VendorV, view.GetProperty("vendorId").GetGuid());
        Assert.Equal(421.60m, view.GetProperty("total").GetDecimal());
        var lines = view.GetProperty("lines").EnumerateArray().ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
            (lines[0].GetProperty("description").GetString(), lines[0].GetProperty("quantity").GetDecimal(), lines[0].GetProperty("unitPrice").GetDecimal(), lines[0].GetProperty("account").GetString(), lines[0].GetProperty("taxCategory").GetString()));
        Assert.Equal(("Courier", "4100"), (lines[1].GetProperty("description").GetString(), lines[1].GetProperty("account").GetString()));

        var create = Assert.Single(record.Actions, a => a.Command == "purchase.post-invoice");
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["inboundEInvoiceId"] = "$self",
                ["vendorId"] = "vendorId",
                ["vendorInvoiceNo"] = "number",
                ["documentDate"] = "issueDate",
                ["dueDate"] = "dueDate",
                ["currency"] = "currency",
                ["lines"] = "lines",
                ["postingDate"] = "$today",
            }.OrderBy(p => p.Key, StringComparer.Ordinal),
            create.Prefill.OrderBy(p => p.Key, StringComparer.Ordinal));
        Assert.Equal("purchaseInvoiceNo", create.UnlessField);
        Assert.Contains(record.Actions, a => a.Command == "e-invoice.assign-vendor");
        Assert.Contains(record.Actions, a => a.Command == "e-invoice.discard-inbound");
        Assert.Contains(record.Actions, a => a.Command == "e-invoice.reopen-inbound");
        Assert.Contains(kernel.Catalog.Queries, q => q.Name == EInvoicingReadNames.InboundList);
    }

    [Fact]
    public async Task N58_without_a_proposal_the_lines_carry_the_suggested_tax_category_and_no_account()
    {
        // [SCENARIO] N58
        var kernel = NewKernel(null, SetUp(), Receive(D1(), D1Id, VendorV));
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == EInvoicingReadNames.Inbound);

        var snapshot = await record.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), D1Id.ToString("D"), Ct);

        var line = JsonElement.Parse(KernelJson.Serialize(snapshot!.Values)).GetProperty("lines")[0];
        Assert.Equal(EstonianTaxCategories.Standard, line.GetProperty("taxCategory").GetString());
        Assert.True(!line.TryGetProperty("account", out var account) || account.ValueKind == JsonValueKind.Null);
    }
}
