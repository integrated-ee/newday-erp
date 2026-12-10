using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> (issue #247), sales side: a posted invoice or credit memo keeps the
/// customer's name, registration number, VAT number, address and record version as they were at posting,
/// filled by the handler from the customer version it read in its own plan. A later change of the customer
/// never changes the posted document; a credit memo copies its invoice's snapshot; invoices posted before
/// snapshots existed read with none and are never rewritten.
/// </summary>
public sealed class PartySnapshotTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static readonly StreamId CustomerStream = SalesStreams.Customer(Company, CustomerC);

    private static readonly StreamId Si1 = SalesStreams.Invoice(Company, "SI-1");

    /// <summary>Customer C version 1 as <see cref="NewCustomer"/> creates it.</summary>
    public static readonly PartySnapshot C1 = new(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1);

    /// <summary>Customer C version 2 after <see cref="Move"/>: renamed, moved, new VAT number; registration number kept.</summary>
    public static readonly PartySnapshot C2 = new("Acme Group OÜ", "10000001", "EE199999999", "Narva mnt 5, Tartu", 2);

    /// <summary>Renames customer C, gives it a new VAT number and moves it (version 2 when run on version 1).</summary>
    private static UpdateCustomer Move() => new(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu"));

    /// <summary>SI-1 as an invoice posted before snapshots existed stored it: no <c>customer</c> member at all.</summary>
    private static SalesInvoicePosted OldSi1() => SalesInvoiceTests.V1Posted() with { Customer = null, PostingGroup = null, PaymentTermsDays = null }; // stored before snapshots, posting groups and terms were recorded

    // --- S1, S2: the invoice carries the snapshot ----------------------------------------------------

    [Fact]
    public void S1_the_invoice_carries_the_customers_name_registration_vat_number_address_and_version_at_posting()
    {
        // [SCENARIO] S1: customer C version 1 -> sales.invoice-posted names it with every field of version 1, in the
        // event and in the invoice's state. The legacy CustomerName stays the snapshot's name.
        var result = WithCustomer().When(V1Invoice());

        var posted = Posted<SalesInvoicePosted>(result.Executed);
        Assert.Equal(C1, posted.Customer);
        Assert.Equal(posted.Customer!.Name, posted.CustomerName);
        Assert.Equal(C1, result.Kernel.State<SalesInvoiceState>(Si1)!.Invoice.Customer);
    }

    [Fact]
    public void S2_simulating_the_invoice_shows_the_snapshot_and_writes_nothing()
    {
        // [SCENARIO] S2: simulate runs the same handler, so the preview names the customer as the invoice will.
        var kernel = NewKernel(null, NewCustomer());

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(V1Invoice()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(C1, Posted<SalesInvoicePosted>(simulated).Customer);
        Assert.Null(kernel.State<SalesInvoiceState>(Si1));
    }

    [Fact]
    public void S4_a_customer_without_registration_vat_number_or_address_gives_nulls_not_empty_texts()
    {
        // [SCENARIO] S4: optional fields the customer does not have are null in the snapshot (the record shows "—").
        var result = WithPack()
            .GivenExecuted(new CreateCustomer(Id(), CustomerD, "Beta AS", EstonianPostingGroups.Domestic, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic))
            .When(V1Invoice() with { CustomerId = CustomerD });

        Assert.Equal(new PartySnapshot("Beta AS", null, null, null, 1), Posted<SalesInvoicePosted>(result.Executed).Customer);
    }

    // --- S3, S5, S6, S7: which version the snapshot is ------------------------------------------------

    [Fact]
    public async Task S3_changing_the_customer_after_posting_changes_nothing_on_the_posted_invoice()
    {
        // [SCENARIO] S3: SI-1 posted on version 1; the customer moves (version 2). SI-1's stream, state and record
        // still show version 1; the next invoice carries version 2.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice());
        var stateBefore = Json(kernel.State<SalesInvoiceState>(Si1));

        Run(kernel, TestContexts.Default, Move());

        Assert.Equal(stateBefore, Json(kernel.State<SalesInvoiceState>(Si1)));
        var events = kernel.Log.Where(e => e.Stream == Si1).ToArray();
        Assert.Equal(C1, Assert.IsType<SalesInvoicePosted>(Assert.Single(events).Event).Customer);
        var view = await View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        Assert.Equal((CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", (long?)1), (view.Customer.Label, view.CustomerRegistrationNumber, view.CustomerVatNumber, view.CustomerAddress, view.CustomerVersion));

        var si2 = Run(kernel, TestContexts.Default, V1Invoice());
        Assert.Equal(C2, Posted<SalesInvoicePosted>(si2).Customer);
    }

    [Fact]
    public void S5_a_change_earlier_in_the_same_plan_is_what_the_invoice_names()
    {
        // [SCENARIO] S5: the snapshot comes from the customer as read inside the plan, after the plan's own update.
        var result = WithCustomer().When(Move(), V1Invoice());

        Assert.Equal(C2, Posted<SalesInvoicePosted>(result.Executed).Customer);
    }

    [Fact]
    public void S6_the_snapshot_version_is_the_customer_version_the_invoice_recorded_as_read()
    {
        // [SCENARIO] S6: the snapshot is a recorded read (pure handler): the audit of the posting lists the customer's
        // stream read at exactly the snapshot's version, so phase 2 reruns the invoice if the customer changed (K7).
        var kernel = NewKernel(null, NewCustomer());
        var first = V1Invoice();
        var second = V1Invoice();

        Run(kernel, TestContexts.Default, first);
        Run(kernel, TestContexts.Default, Move());
        Run(kernel, TestContexts.Default, second);

        AssertReadAt(kernel, first.CommandId, 1);
        AssertReadAt(kernel, second.CommandId, 2);
    }

    [Fact]
    public void S7_after_a_restore_the_invoice_names_the_restored_data_and_the_new_version_number()
    {
        // [SCENARIO] S7: restore-version 1 saves version 3 equal to version 1; the snapshot cites version 3, the
        // version actually read, with version 1's data.
        var result = WithCustomer()
            .GivenExecuted(Move(), new RestoreCustomerVersion(Id(), CustomerC, 1))
            .When(V1Invoice());

        Assert.Equal(C1 with { Version = 3 }, Posted<SalesInvoicePosted>(result.Executed).Customer);
    }

    [Fact]
    public void S8_a_retry_after_the_customer_changed_returns_the_original_snapshot_and_writes_nothing()
    {
        // [SCENARIO] S8 (K2): the same command id again returns the stored result, still naming version 1.
        var kernel = NewKernel(null, NewCustomer());
        var invoice = V1Invoice();
        Run(kernel, TestContexts.Default, invoice);
        Run(kernel, TestContexts.Default, Move());
        var logged = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(invoice));

        Assert.True(retry.Duplicate);
        Assert.Equal(C1, Posted<SalesInvoicePosted>(retry).Customer);
        Assert.Equal(logged, kernel.Log.Count);
    }

    // --- S9: the credit memo copies the invoice's snapshot ----------------------------------------------

    [Fact]
    public async Task S9_a_credit_memo_names_the_customer_as_the_invoice_did_not_as_it_is_now()
    {
        // [SCENARIO] S9: SI-1 on version 1, customer moved to version 2, then SC-1: SC-1 copies SI-1's snapshot.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Move());

        var result = Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov20));

        Assert.Equal(C1, Posted<SalesCreditMemoPosted>(result).Customer);
        Assert.Equal(C1, kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo.Customer);
        var view = await View<SalesCreditMemoView>(kernel, SalesReadNames.CreditMemo, "SC-1");
        Assert.Equal((CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", (long?)1), (view.Customer.Label, view.CustomerRegistrationNumber, view.CustomerVatNumber, view.CustomerAddress, view.CustomerVersion));
    }

    // --- S10-S12: invoices posted before snapshots ---------------------------------------------------------

    /// <summary>
    /// SI-1 exactly as the PostgreSQL event store holds an invoice posted before this change (KernelJson of the
    /// event without the <c>customer</c> member). Never edit: it is the old contract.
    /// </summary>
    private const string StoredOldInvoiceJson = """
        {"no":"SI-1","customerId":"00000000-0000-4000-8000-00000000c0c1","customerName":"Acme OÜ","reference":null,"postingDate":"2026-11-05","documentDate":"2026-11-05","vatDate":"2026-11-05","dueDate":"2026-11-19","currency":"EUR","exchangeRate":1,"net":350.00,"tax":84.00,"total":434.00,"totalAccounting":434.00,"receivablesAccount":"1200","lines":[{"lineNo":1,"description":"Consulting","quantity":3,"unitPrice":100.00,"amount":300.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":72.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}},{"lineNo":2,"description":"Travel","quantity":1,"unitPrice":50.00,"amount":50.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":12.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}}],"taxLines":[{"entryLine":2,"category":"STANDARD","treatment":"normal","rate":24,"rateValidFrom":"2025-07-01","taxDate":"2026-11-05","base":350.00,"amount":84.00,"baseAccounting":350.00,"amountAccounting":84.00,"account":"2410"}]}
        """;

    /// <summary>SI-1's state row as the PostgreSQL state store holds it from before this change.</summary>
    private const string StoredOldInvoiceStateJson = """
        {"invoice":{"no":"SI-1","customerId":"00000000-0000-4000-8000-00000000c0c1","customerName":"Acme OÜ","reference":null,"postingDate":"2026-11-05","documentDate":"2026-11-05","vatDate":"2026-11-05","dueDate":"2026-11-19","currency":"EUR","exchangeRate":1,"net":350.00,"tax":84.00,"total":434.00,"totalAccounting":434.00,"receivablesAccount":"1200","lines":[{"lineNo":1,"description":"Consulting","quantity":3,"unitPrice":100.00,"amount":300.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":72.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}},{"lineNo":2,"description":"Travel","quantity":1,"unitPrice":50.00,"amount":50.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":12.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}}],"taxLines":[{"entryLine":2,"category":"STANDARD","treatment":"normal","rate":24,"rateValidFrom":"2025-07-01","taxDate":"2026-11-05","base":350.00,"amount":84.00,"baseAccounting":350.00,"amountAccounting":84.00,"account":"2410"}]},"creditMemoNo":null}
        """;

    [Fact]
    public void S10_an_invoice_event_stored_before_snapshots_still_reads_with_no_snapshot_and_every_other_field_intact()
    {
        // [SCENARIO] S10: the event store reads an event with the type the catalog registers for its contract name and
        // KernelJson.Options (strict: required members, no unknown ones). An old event must still read, unchanged.
        var type = ModuleCatalog.Build(AllModules()).EventType("sales.invoice-posted");
        Assert.Equal(typeof(SalesInvoicePosted), type);

        var read = Assert.IsType<SalesInvoicePosted>(JsonSerializer.Deserialize(StoredOldInvoiceJson, type!, KernelJson.Options));

        Assert.Null(read.Customer);
        Assert.Equal(Json(OldSi1()), Json(read));
    }

    [Fact]
    public void S10_an_invoice_state_stored_before_snapshots_still_reads_with_no_snapshot()
    {
        var read = Assert.IsType<SalesInvoiceState>(JsonSerializer.Deserialize<SalesInvoiceState>(StoredOldInvoiceStateJson, KernelJson.Options));

        Assert.Null(read.Invoice.Customer);
        Assert.Equal(Json(new SalesInvoiceState(OldSi1(), null)), Json(read));
    }

    [Fact]
    public async Task S10_the_record_of_an_old_invoice_shows_no_snapshot_fields_and_the_name_it_was_posted_with()
    {
        // [SCENARIO] S10: the view leaves the missing fields null (the record shows "—"); it never fills them from the
        // customer as it is today (here moved to version 2).
        var kernel = NewKernel(null, NewCustomer(), Move());
        kernel.Seed(Si1, OldSi1());

        var view = await View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");

        Assert.Equal(CustomerName, view.Customer.Label);
        Assert.Null(view.CustomerRegistrationNumber);
        Assert.Null(view.CustomerVatNumber);
        Assert.Null(view.CustomerAddress);
        Assert.Null(view.CustomerVersion);
    }

    [Fact]
    public void S11_crediting_an_old_invoice_copies_its_missing_snapshot_and_does_not_take_the_customers_current_data()
    {
        // [SCENARIO] S11: the credit memo names the buyer as the invoice did; the invoice named no snapshot, so neither
        // does the credit memo (not version 2 of the customer).
        var result = WithCustomer()
            .GivenExecuted(Move())
            .Given(Si1, OldSi1())
            .When(CreditMemo("SI-1", Nov20));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Null(Posted<SalesCreditMemoPosted>(result.Executed).Customer);
        Assert.Equal(CustomerName, Posted<SalesCreditMemoPosted>(result.Executed).CustomerName);
    }

    [Fact]
    public void S12_replaying_old_and_new_invoices_and_credit_memos_through_their_stored_json_rebuilds_identical_state()
    {
        // [SCENARIO] S12: old SI-1 (no snapshot) seeded as stored, then SI-2 and credit memos for both, with a customer
        // change in between. Folding the log again, from events and from their stored JSON, gives the same state.
        var kernel = NewKernel(null, NewCustomer());
        kernel.Seed(Si1, OldSi1());
        kernel.DefineNumberSeries(new NumberSeriesDefinition(SalesNumberSeries.Invoice, "SI-", 0), lastSequence: 1, company: Company);
        Run(kernel, TestContexts.Default, V1Invoice());
        Run(kernel, TestContexts.Default, Move());
        Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov20));
        Run(kernel, TestContexts.Default, CreditMemo("SI-2", Nov20));

        Assert.Null(kernel.State<SalesInvoiceState>(Si1)!.Invoice.Customer);
        Assert.Equal(C1, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-2"))!.Invoice.Customer);
        Assert.Null(kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo.Customer);
        Assert.Equal(C1, kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-2"))!.CreditMemo.Customer);

        ReplayAssert.RebuildsIdenticalState(kernel);
        var fromJson = new InMemoryKernel(kernel.Catalog);
        foreach (var recorded in kernel.Log)
        {
            var type = kernel.Catalog.EventType(recorded.ContractName)!;
            fromJson.Seed(recorded.Stream, (Event)JsonSerializer.Deserialize(KernelJson.Serialize(recorded.Event), type, KernelJson.Options)!);
        }

        Assert.Equal(DocumentStates(kernel), DocumentStates(fromJson));
    }

    // --- S13: explain cites the snapshot on the receivables line -------------------------------------------

    [Fact]
    public async Task S13_explaining_the_receivables_line_cites_the_snapshot_from_the_invoice()
    {
        // [SCENARIO] S13: the receivables line of SI-1 explains whom it names; each fact's source is SI-1's stream, and
        // they are what SI-1 recorded even after the customer moved. Revenue and VAT lines get no party facts.
        var kernel = NewKernel(null, NewCustomer(), V1Invoice(), Move());

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SI-1")), Ct);

        Assert.NotNull(explanation);
        var entry = Assert.Single(explanation.Entries);
        var receivable = entry.Lines[0];
        Assert.Equal(EstonianAccounts.Receivables, receivable.Line.Account);
        Assert.Equal(CustomerName, Fact(receivable, PartySnapshotFacts.Name).Value);
        Assert.Equal("10000001", Fact(receivable, PartySnapshotFacts.RegistrationNumber).Value);
        Assert.Equal("EE100000001", Fact(receivable, PartySnapshotFacts.VatNumber).Value);
        Assert.Equal("Tartu mnt 1, Tallinn", Fact(receivable, PartySnapshotFacts.Address).Value);
        Assert.Equal("1", Fact(receivable, PartySnapshotFacts.Version).Value);
        Assert.All(receivable.Facts.Where(f => f.Code.StartsWith("party.", StringComparison.Ordinal)), f => Assert.Equal(Si1, f.Source));
        Assert.All(receivable.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
        Assert.All(entry.Lines.Skip(1), l => Assert.DoesNotContain(l.Facts, f => f.Code.StartsWith("party.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task S13_a_field_the_customer_did_not_have_is_left_out_of_the_explanation()
    {
        var kernel = NewKernel(null, new CreateCustomer(Id(), CustomerD, "Beta AS", EstonianPostingGroups.Domestic, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic), V1Invoice() with { CustomerId = CustomerD });

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("SI-1")), Ct);

        var receivable = Assert.Single(explanation!.Entries).Lines[0];
        Assert.Equal("Beta AS", Fact(receivable, PartySnapshotFacts.Name).Value);
        Assert.Equal("1", Fact(receivable, PartySnapshotFacts.Version).Value);
        Assert.DoesNotContain(receivable.Facts, f => f.Code is PartySnapshotFacts.RegistrationNumber or PartySnapshotFacts.VatNumber or PartySnapshotFacts.Address);
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private static TEvent Posted<TEvent>(ExecutionResult result)
        where TEvent : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<TEvent>());

    private static ExplainFact Fact(ExplainedLine line, string code) => Assert.Single(line.Facts, f => f.Code == code);

    private static void AssertReadAt(InMemoryKernel kernel, Guid commandId, long version)
    {
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == commandId);
        var posted = Assert.Single(kernel.Log.Where(e => e.CommandId == commandId).Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal(version, posted.Customer?.Version);
        Assert.Contains(audit.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == CustomerStream && r.Version == version);
    }

    private static string DocumentStates(InMemoryKernel kernel) => Json(kernel.Streams()
        .Where(s => s.Key.Category is SalesStreams.InvoiceCategory or SalesStreams.CreditMemoCategory)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    /// <summary>Reads a record the way <c>GET /records/{entity}/{id}</c> does.</summary>
    internal static async Task<TView> View<TView>(InMemoryKernel kernel, string entity, string id)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var snapshot = await record.Read(scope, id, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<TView>(snapshot.Values);
    }
}
