using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> (issue #247), purchase side: a posted purchase invoice or credit memo
/// keeps the vendor's name, registration number, VAT number, address and record version as they were at posting
/// (never its bank accounts), filled from the vendor version the posting read. Same rules as the sales side.
/// </summary>
public sealed class PurchasePartySnapshotTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static readonly StreamId VendorStream = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly StreamId Pi1 = PurchaseStreams.Invoice(Company, "PI-1");

    /// <summary>Vendor V version 1 as <see cref="NewVendor"/> creates it.</summary>
    public static readonly PartySnapshot V1 = new(VendorVName, VendorVReg, VendorVVat, VendorVAddress, 1);

    /// <summary>Vendor W version 1: no registration number.</summary>
    public static readonly PartySnapshot W1 = new(VendorWName, null, "IE6388047V", "1 Dock Road, Dublin", 1);

    /// <summary>Vendor V version 2 after <see cref="Move"/>.</summary>
    public static readonly PartySnapshot V2 = new("Kontoritarbed Grupp OÜ", VendorVReg, "EE199999998", "Tähe 4, Tartu", 2);

    private static UpdateVendor Move() => new(Id(), VendorV, Name: "Kontoritarbed Grupp OÜ", VatNumber: Optional.Of("EE199999998"), Address: Optional.Of("Tähe 4, Tartu"));

    private static PurchaseInvoicePosted OldPi1() => PurchaseInvoiceTests.P21Posted() with { Vendor = null, PostingGroup = null, PaymentTermsDays = null }; // stored before snapshots, posting groups and terms were recorded

    // --- S14-S16 ---------------------------------------------------------------------------------------

    [Fact]
    public void S14_the_purchase_invoice_carries_the_vendor_as_it_was_at_posting_also_in_the_simulation()
    {
        // [SCENARIO] S14: vendor V version 1 -> purchase.invoice-posted names it with every field of version 1; the
        // simulation shows the same snapshot.
        var result = WithVendor().When(P21Invoice());

        Assert.Equal(V1, PostedInvoice(result).Vendor);
        Assert.Equal(V1, Assert.Single(result.Simulated.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).Vendor);
        Assert.Equal(V1, result.Kernel.State<PurchaseInvoiceState>(Pi1)!.Invoice.Vendor);
        Assert.Equal(VendorVName, PostedInvoice(result).VendorName);
    }

    [Fact]
    public void S15_a_vendor_without_a_registration_number_gives_null_in_the_snapshot()
    {
        var result = WithVendors().When(P27Invoice());

        Assert.Equal(W1, PostedInvoice(result).Vendor);
    }

    [Fact]
    public void S16_a_confirmed_bank_account_moves_the_version_but_the_snapshot_never_carries_bank_accounts()
    {
        // [SCENARIO] S16: V created with a pending account (v1), a person confirms it (v2). The invoice cites version 2
        // with the same name and numbers; no IBAN appears anywhere in the event (payments read bank accounts live).
        var kernel = NewKernel(null, NewVendor(bankAccounts: [new VendorBankAccount(IbanA)]));
        FourEyes.Confirm(kernel, 1);

        var posted = Assert.Single(Run(kernel, TestContexts.Default, P21Invoice()).Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());
        Assert.Equal(V1 with { Version = 2 }, posted.Vendor);
        Assert.DoesNotContain(IbanA, Json(posted), StringComparison.Ordinal);
    }

    // --- S17: after posting, and the credit memo ---------------------------------------------------------

    [Fact]
    public async Task S17_changing_the_vendor_after_posting_changes_neither_the_invoice_nor_its_credit_memo()
    {
        // [SCENARIO] S17: PI-1 on version 1; V moves (version 2); PC-1 copies PI-1's snapshot. Both records show
        // version 1 in the header; the next invoice cites version 2.
        var kernel = NewKernel(null, NewVendor(), P21Invoice());
        var before = Json(kernel.State<PurchaseInvoiceState>(Pi1));
        Run(kernel, TestContexts.Default, Move());
        Assert.Equal(before, Json(kernel.State<PurchaseInvoiceState>(Pi1)));

        var pc1 = Run(kernel, TestContexts.Default, CreditMemo("PI-1", Nov20, "KR-5"));

        Assert.Equal(V1, Assert.Single(pc1.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>()).Vendor);
        var invoiceView = await View<PurchaseInvoiceView>(kernel, PurchaseReadNames.Invoice, "PI-1");
        Assert.Equal((VendorVName, VendorVReg, VendorVVat, VendorVAddress, (long?)1), (invoiceView.Vendor.Label, invoiceView.VendorRegistrationNumber, invoiceView.VendorVatNumber, invoiceView.VendorAddress, invoiceView.VendorVersion));
        var creditMemoView = await View<PurchaseCreditMemoView>(kernel, PurchaseReadNames.CreditMemo, "PC-1");
        Assert.Equal((VendorVName, VendorVReg, VendorVVat, VendorVAddress, (long?)1), (creditMemoView.Vendor.Label, creditMemoView.VendorRegistrationNumber, creditMemoView.VendorVatNumber, creditMemoView.VendorAddress, creditMemoView.VendorVersion));

        var pi2 = Run(kernel, TestContexts.Default, P21Invoice(vendorInvoiceNo: "A-1002"));
        Assert.Equal(V2, Assert.Single(pi2.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).Vendor);
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == pi2.Steps[0].Command.CommandId);
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == VendorStream && r.Version == 2);
    }

    // --- S18: purchase documents posted before snapshots ---------------------------------------------------

    /// <summary>PI-1 as the event store holds a purchase invoice posted before this change. Never edit.</summary>
    private const string StoredOldInvoiceJson = """
        {"no":"PI-1","vendorId":"00000000-0000-4000-8000-00000000f0f1","vendorName":"Kontoritarbed OÜ","vendorInvoiceNo":"A-1001","postingDate":"2026-11-05","documentDate":"2026-11-03","vatDate":"2026-11-03","dueDate":"2026-11-17","currency":"EUR","exchangeRate":1,"net":340.00,"tax":81.60,"total":421.60,"totalAccounting":421.60,"payablesAccount":"2100","lines":[{"lineNo":1,"description":"Paper","quantity":2,"unitPrice":150.00,"amount":300.00,"account":"4000","taxCategory":"STANDARD","taxRate":24,"chargedTax":72.00,"selfAssessedTax":0,"taxDate":"2026-11-03","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}},{"lineNo":2,"description":"Courier","quantity":1,"unitPrice":40.00,"amount":40.00,"account":"4100","taxCategory":"STANDARD","taxRate":24,"chargedTax":9.60,"selfAssessedTax":0,"taxDate":"2026-11-03","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}}],"taxLines":[{"deductibleEntryLine":3,"reverseChargeEntryLine":null,"category":"STANDARD","treatment":"normal","rate":24,"rateValidFrom":"2025-07-01","taxDate":"2026-11-03","base":340.00,"amount":81.60,"baseAccounting":340.00,"amountAccounting":81.60,"deductibleAccount":"1310","reverseChargeAccount":null}]}
        """;

    [Fact]
    public void S18_a_purchase_invoice_event_stored_before_snapshots_still_reads_with_no_snapshot()
    {
        var type = ModuleCatalog.Build(AllModules()).EventType("purchase.invoice-posted");
        Assert.Equal(typeof(PurchaseInvoicePosted), type);

        var read = Assert.IsType<PurchaseInvoicePosted>(JsonSerializer.Deserialize(StoredOldInvoiceJson, type!, KernelJson.Options));

        Assert.Null(read.Vendor);
        Assert.Equal(Json(OldPi1()), Json(read));
    }

    [Fact]
    public async Task S18_an_old_purchase_invoice_shows_no_snapshot_fields_its_credit_memo_copies_none_and_replay_is_identical()
    {
        // [SCENARIO] S18: old PI-1 (no snapshot) next to a new PI-2; V moved in between. The old record leaves the
        // fields null ("—"), never today's vendor; its credit memo has no snapshot; PI-2's has version 1. Replay
        // (from events and from their JSON) rebuilds identical state.
        var kernel = NewKernel(null, NewVendor());
        kernel.Seed(Pi1, OldPi1());
        kernel.DefineNumberSeries(new NumberSeriesDefinition(PurchaseNumberSeries.Invoice, "PI-", 0), lastSequence: 1, company: Company);
        Run(kernel, TestContexts.Default, P21Invoice(vendorInvoiceNo: "A-1002"));
        Run(kernel, TestContexts.Default, Move());
        var pc1 = Run(kernel, TestContexts.Default, CreditMemo("PI-1", Nov20));
        var pc2 = Run(kernel, TestContexts.Default, CreditMemo("PI-2", Nov20));

        Assert.Null(Assert.Single(pc1.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>()).Vendor);
        Assert.Equal(V1, Assert.Single(pc2.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>()).Vendor);
        var old = await View<PurchaseInvoiceView>(kernel, PurchaseReadNames.Invoice, "PI-1");
        Assert.Equal((VendorVName, (string?)null, (string?)null, (string?)null, (long?)null), (old.Vendor.Label, old.VendorRegistrationNumber, old.VendorVatNumber, old.VendorAddress, old.VendorVersion));

        ReplayAssert.RebuildsIdenticalState(kernel);
        var fromJson = new InMemoryKernel(kernel.Catalog);
        foreach (var recorded in kernel.Log)
        {
            fromJson.Seed(recorded.Stream, (Event)JsonSerializer.Deserialize(KernelJson.Serialize(recorded.Event), kernel.Catalog.EventType(recorded.ContractName)!, KernelJson.Options)!);
        }

        Assert.Equal(DocumentStates(kernel), DocumentStates(fromJson));
    }

    // --- S19: explain ----------------------------------------------------------------------------------------

    [Fact]
    public async Task S19_explaining_the_payables_line_cites_the_vendor_snapshot_from_the_invoice()
    {
        var kernel = NewKernel(null, NewVendor(), P21Invoice(), Move());

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("PI-1")), Ct);

        var entry = Assert.Single(explanation!.Entries);
        var payable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Payables, payable.Line.Account);
        Assert.Equal(VendorVName, Fact(payable, PartySnapshotFacts.Name).Value);
        Assert.Equal(VendorVReg, Fact(payable, PartySnapshotFacts.RegistrationNumber).Value);
        Assert.Equal(VendorVVat, Fact(payable, PartySnapshotFacts.VatNumber).Value);
        Assert.Equal(VendorVAddress, Fact(payable, PartySnapshotFacts.Address).Value);
        Assert.Equal("1", Fact(payable, PartySnapshotFacts.Version).Value);
        Assert.All(payable.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)), f => Assert.Equal(Pi1, f.Source));
        Assert.All(entry.Lines.Skip(1), l => Assert.DoesNotContain(l.Facts, f => f.Code.StartsWith("party.", StringComparison.Ordinal)));
    }

    // --- Invariant ---------------------------------------------------------------------------------------------

    private static readonly Gen<Command> UpdateGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 2], Gen.Int[0, 2], Gen.Int[0, 2], (id, n, v, a) =>
            (Command)new UpdateVendor(id, VendorV, new[] { null, VendorVName, "Kontoritarbed Grupp OÜ" }[n], VatNumber: new[] { null, Optional.Of(""), Optional.Of("EE199999998") }[v], Address: new[] { null, Optional.Of(""), Optional.Of("Tähe 4, Tartu") }[a]));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 1000], Gen.Int[5, 30], (id, no, day) =>
            (Command)new PostPurchaseInvoice(id, VendorV, FormattableString.Invariant($"V-{no}"), Nov3, new DateOnly(2026, 11, day), [Line(1m, 100.00m)]));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 6], (id, invoice) => (Command)new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{invoice}"), Nov20));

    [Fact]
    public void Every_posted_purchase_documents_snapshot_is_the_vendor_version_its_posting_read()
    {
        // [INVARIANT] Random vendor updates, invoices and credit memos (plans of up to three): each invoice's snapshot
        // is the data of the vendor version it recorded as read; each credit memo carries its invoice's snapshot.
        // KernelProperties also checks simulate = execute, balance and replay.
        KernelProperties.Check(
            () => NewKernel(null, NewVendor()),
            Gen.OneOf(UpdateGen, UpdateGen, InvoiceGen, InvoiceGen, CreditMemoGen),
            kernel =>
            {
                foreach (var recorded in kernel.Log.Where(e => e.Event is PurchaseInvoicePosted))
                {
                    var snapshot = ((PurchaseInvoicePosted)recorded.Event).Vendor;
                    Assert.NotNull(snapshot);
                    var state = Assert.IsType<VendorState>(Assert.Single(kernel.RecordVersions, v => v.Record == VendorStream && v.Version == snapshot.Version).State);
                    Assert.Equal((state.Name, state.RegistrationNumber, state.VatNumber, state.Address), (snapshot.Name, snapshot.RegistrationNumber, snapshot.VatNumber, snapshot.Address));
                    var audit = Assert.Single(kernel.Audit, a => a.CommandId == recorded.CommandId);
                    AssertVendorRead(kernel, audit, snapshot.Version);
                }

                foreach (var creditMemo in kernel.Log.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>())
                {
                    Assert.Equal(kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, creditMemo.InvoiceNo!))!.Invoice.Vendor, creditMemo.Vendor);
                }
            },
            iterations: 50,
            maxLength: 12);
    }

    // --- helpers -------------------------------------------------------------------------------------------------

    /// <summary>
    /// The posting's audit names the party version its snapshot came from (spec party-snapshot invariant, strict since
    /// #252, spec kernel-ids-audit K13): the read is at the snapshot's version, and when an earlier step of the same plan
    /// wrote that version, it is marked with that step (the last earlier step that saved the party).
    /// </summary>
    private static void AssertVendorRead(InMemoryKernel kernel, AuditRecord posting, long snapshotVersion)
    {
        var earlierSteps = kernel.Audit
            .Where(a => a.PlanId == posting.PlanId && a.Step < posting.Step)
            .ToDictionary(a => a.CommandId, a => a.Step);
        var writers = kernel.RecordVersions
            .Where(v => v.Record == VendorStream && earlierSteps.ContainsKey(v.CommandId))
            .Select(v => earlierSteps[v.CommandId])
            .ToArray();
        int? planStep = writers.Length == 0 ? null : writers.Max();

        var reads = posting.Reads.Where(r => r.Kind == AuditReadKind.Version && r.Stream == VendorStream).ToArray();
        Assert.NotEmpty(reads);
        Assert.All(reads, r => Assert.Equal(new AuditRead(AuditReadKind.Version, VendorStream, snapshotVersion, PlanStep: planStep), r));
    }

    private static ExplainFact Fact(ExplainedLine line, string code) => Assert.Single(line.Facts, f => f.Code == code);

    private static string DocumentStates(InMemoryKernel kernel) => Json(kernel.Streams()
        .Where(s => s.Key.Category is PurchaseStreams.InvoiceCategory or PurchaseStreams.CreditMemoCategory)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    private static async Task<TView> View<TView>(InMemoryKernel kernel, string entity, string id)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await record.Read(scope, id, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<TView>(snapshot.Values);
    }
}
