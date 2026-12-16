using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>Paging through the bank's queries and reading its records in memory, for the read tests of docs/specs/bank-web.md §4.</summary>
internal static class BankReads
{
    /// <summary>The O(page) bound of docs/specs/paged-read-models.md.</summary>
    public static int Bound(int limit) => (4 * (limit + 1)) + 20;

    public static QueryDefinition Query(InMemoryKernel kernel, string name) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == name) ?? throw new Xunit.Sdk.XunitException($"The bank module registers no query {name}.");

    public static RecordReadDefinition Record(InMemoryKernel kernel, string entity) =>
        kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == entity) ?? throw new Xunit.Sdk.XunitException($"The bank module registers no record read {entity}.");

    public static QueryRequest Request(
        IReadOnlyDictionary<string, string>? filters = null,
        string? search = null,
        QuerySort? sort = null,
        IReadOnlyDictionary<string, QueryRange>? ranges = null,
        IReadOnlyDictionary<string, QueryAmountRange>? amounts = null,
        string? after = null,
        int limit = QueryDefinition.DefaultLimit,
        bool person = true) =>
        new(filters ?? new Dictionary<string, string>(StringComparer.Ordinal), after, limit)
        {
            // A person reads (docs/specs/agent-redaction.md decision 13): the flag fails closed, so a person's request sets it.
            SeesUntrustedText = person,
            Search = search,
            Sort = sort,
            Ranges = ranges ?? new Dictionary<string, QueryRange>(StringComparer.Ordinal),
            AmountRanges = amounts ?? new Dictionary<string, QueryAmountRange>(StringComparer.Ordinal),
        };

    /// <summary>Every page of a query; with <paramref name="bounded"/> each page must read O(page).</summary>
    public static async Task<List<T>> AllAsync<T>(InMemoryKernel kernel, string name, QueryRequest request, IStateStore? store = null, bool bounded = false)
    {
        var query = Query(kernel, name);
        var counting = new CountingStateStore(store ?? kernel);
        var rows = new List<T>();
        var after = request.After;
        for (var guard = 0; guard < 10_000; guard++)
        {
            counting.Reset();
            var page = await query.Read(Scope(kernel, counting), request with { After = after }, Ct);
            if (bounded)
            {
                Assert.True(counting.StatesRead <= Bound(request.Limit), $"{name}: a page of {request.Limit} read {counting.StatesRead} states (category rows {counting.CategoryRows}).");
            }

            rows.AddRange(page.Rows.Cast<T>());
            if (page.Next is null)
            {
                return rows;
            }

            after = page.Next;
        }

        throw new InvalidOperationException($"{name} did not end.");
    }

    public static Task<List<T>> AllAsync<T>(InMemoryKernel kernel, string name, params (string Name, string Value)[] filters) =>
        AllAsync<T>(kernel, name, Request(filters.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal)));

    public static async Task<RecordSnapshot?> ReadAsync(InMemoryKernel kernel, string entity, string id) =>
        await Record(kernel, entity).Read(Scope(kernel), id, Ct);

    public static Dictionary<string, JsonElement> Views(InMemoryKernel kernel) =>
        kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);
}

/// <summary>
/// Spec docs/specs/bank-web.md §3 and §4 (BW32–BW52): the bank's lists (bank accounts, statements, entries with their
/// match state, proposals, payment files), their filters, ranges, search and default orders, the records with the
/// actions that accept, reject, post, unmatch and reverse, and the payment file download. In memory.
/// </summary>
public sealed class BankReadTests
{
    private static string Stmt(string statementId) => BankReadNames.StatementRecordId(Lhv, statementId);

    private static readonly string S1Record = Stmt(S1Id);

    /// <summary>BW40's givens: S1, L1 matched to PR-1 (B30), L4 posted as BP-1 (BW2).</summary>
    private static InMemoryKernel Given40()
    {
        var kernel = WithS1();
        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")), Post(E4, To(FinancialCosts)));
        return kernel;
    }

    private static BankEntryListRow RowL1() => new(E1.ToString("D"), Nov10, Lhv, S1Record, 1, 434.00m, Eur, CustomerName, "13", null, "A1", BankEntryListStatus.Matched, "PR-1");

    private static BankEntryListRow RowL2() => new(E2.ToString("D"), Nov12, Lhv, S1Record, 2, 124.00m, Eur, CustomerName, null, "Arve SI-2, viitenumber 26", "A2", BankEntryListStatus.Proposed, null);

    private static BankEntryListRow RowL3() => new(E3.ToString("D"), Nov20, Lhv, S1Record, 3, -1000.00m, Eur, VendorName, null, "A-1001", "A3", BankEntryListStatus.Proposed, null);

    private static BankEntryListRow RowL4() => new(E4.ToString("D"), Nov30, Lhv, S1Record, 4, -2.50m, Eur, null, null, "Teenustasu", "A4", BankEntryListStatus.Posted, "BP-1");

    [Fact]
    public void BW40_the_queries_are_registered_with_their_entities_filters_ranges_search_and_default_orders()
    {
        // [SCENARIO] §4 table (design rule 5: the contract comes from the row types).
        var kernel = WithParties();

        (string Name, string Entity, string[] Filters, string[] Ranges, string[] Search, string? DefaultSort)[] expected =
        [
            (BankReadNames.AccountList, BankReadNames.Account, ["blocked"], [], ["code", "name", "iban"], "code"),
            (BankReadNames.StatementList, BankReadNames.Statement, ["bankAccount", "status"], ["toDate"], ["statementId"], "-toDate"),
            (BankReadNames.EntryList, BankReadNames.Entry, ["bankAccount", "statement", "status"], ["bookingDate", "amount"], ["counterpartyName", "reference", "remittanceText", "bankReference"], "-bookingDate"),
            (BankReadNames.ProposalList, BankReadNames.Entry, ["bankAccount", "rule"], ["bookingDate"], ["counterpartyName"], "-bookingDate"),
            (BankReadNames.PaymentFileList, BankReadNames.PaymentFile, ["bankAccount", "status"], ["executionDate"], ["messageId"], "-executionDate"),
        ];
        foreach (var (name, entity, filters, ranges, search, defaultSort) in expected)
        {
            var query = BankReads.Query(kernel, name);
            Assert.Equal(entity, query.Entity);
            Assert.Equal(filters.Order(StringComparer.Ordinal), query.Filters.Order(StringComparer.Ordinal));
            Assert.Equal(ranges.Order(StringComparer.Ordinal), query.Ranges.Order(StringComparer.Ordinal));
            Assert.Equal(search.Order(StringComparer.Ordinal), query.Searchable.Order(StringComparer.Ordinal));
            Assert.Equal(defaultSort, query.DefaultSort?.ToParameter());
        }
    }

    [Fact]
    public async Task BW40_the_entry_list_shows_every_entry_newest_first_with_its_match_state_and_what_cleared_it()
    {
        // [SCENARIO] BW40
        var rows = await BankReads.AllAsync<BankEntryListRow>(Given40(), BankReadNames.EntryList);

        Assert.Equal([RowL4(), RowL3(), RowL2(), RowL1()], rows);
    }

    [Fact]
    public async Task BW41_the_status_filter_reads_each_match_state()
    {
        // [SCENARIO] BW41
        var kernel = Given40();

        Assert.Equal([RowL1()], await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "matched")));
        Assert.Equal([RowL4()], await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "posted")));
        Assert.Equal([RowL3(), RowL2()], await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "proposed")));
        Assert.Empty(await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "unmatched")));

        Given(kernel, P, new RejectBankEntryProposal(Id(), E2));
        Assert.Equal([RowL2() with { Status = BankEntryListStatus.Unmatched }], await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("status", "unmatched")));
    }

    [Fact]
    public async Task BW42_date_and_amount_ranges_search_sort_and_the_statement_filter()
    {
        // [SCENARIO] BW42
        var kernel = Given40();
        Given(kernel, P, S9());
        static string Ids(IEnumerable<BankEntryListRow> rows) => string.Join(",", rows.Select(r => r.Id));
        var m = new[] { EM1, EM2, EM3, EM4, EM5 }.Select(e => e.ToString("D")).ToArray();
        var l = new[] { E1, E2, E3, E4 }.Select(e => e.ToString("D")).ToArray();

        var dates = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(ranges: new Dictionary<string, QueryRange> { ["bookingDate"] = new(Nov12, Nov20) }));
        Assert.Equal(string.Join(",", m[4], l[2], m[0], l[1]), Ids(dates));

        var amounts = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(amounts: new Dictionary<string, QueryAmountRange> { ["amount"] = new(-100m, 0m) }));
        Assert.Equal(string.Join(",", l[3], m[4], m[0]), Ids(amounts));

        Assert.Equal(string.Join(",", l[1], l[0]), Ids(await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: "acme"))));
        Assert.Equal(l[3], Ids(await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: "teenustasu"))));

        var byAmount = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(sort: QuerySort.Parse("amount")));
        Assert.Equal(string.Join(",", m[1], l[2], m[2], m[4], m[0], l[3], m[3], l[1], l[0]), Ids(byAmount));
        var byAmountDown = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(sort: QuerySort.Parse("-amount")));
        Assert.Equal(Ids(byAmount.AsEnumerable().Reverse()), Ids(byAmountDown));

        var s9 = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, ("bankAccount", Lhv), ("statement", Stmt(S9Id)));
        Assert.Equal(string.Join(",", m[3], m[2], m[1], m[4], m[0]), Ids(s9));
    }

    [Fact]
    public async Task BW43_entry_pages_read_O_page_for_the_default_order_a_status_and_a_bank_account()
    {
        // [SCENARIO] BW43: 2 000 entries on 40 dates, 3 of them posted: a page of 100 never reads the category.
        var kernel = WithParties();
        var lines = Enumerable.Range(0, 2000).Select(i => new BankStatementLine(new DateOnly(2026, 11, 1 + (i % 30)), -(1 + (i % 7)) / 100m - 1m, null, "X" + i)).ToArray();
        // #787 (bank.md decision 28): one import takes at most 500 lines, so the 2,000-line statement is seeded as the events
        // its import wrote before the cap, with the same derived ids and fields and no proposals.
        var big = Statement("BIG", 100_000.00m, lines);
        kernel.Seed(
            BankStreams.Statement(Company, Lhv, "BIG"),
            new BankStatementImported(Lhv, "BIG", LhvIban, Eur, Nov1, Nov30, big.OpeningBalance, big.ClosingBalance, lines.Where(l => l.Amount > 0).Sum(l => l.Amount), -lines.Where(l => l.Amount < 0).Sum(l => l.Amount), lines.Length, BankStatementHash.Of(big)));
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            kernel.Seed(BankStreams.Entry(Company, EntryId("BIG", i + 1)), new BankEntryImported(EntryId("BIG", i + 1), Lhv, "BIG", i + 1, l.BookingDate, l.ValueDate, l.Amount, Eur, l.BankReference, l.EndToEndId, l.CounterpartyName, l.CounterpartyIban, l.Reference, l.RemittanceText, null, null));
        }

        Given(kernel, P, Post(EntryId("BIG", 1), To(FinancialCosts)), Post(EntryId("BIG", 2), To(FinancialCosts)), Post(EntryId("BIG", 3), To(FinancialCosts)));

        var all = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(limit: 100), bounded: true);
        var posted = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(new Dictionary<string, string> { ["status"] = "posted" }, limit: 100), bounded: true);
        var account = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(new Dictionary<string, string> { ["bankAccount"] = Lhv }, limit: 100), bounded: true);

        Assert.Equal(2000, all.Count);
        Assert.Equal(2000, all.Select(r => r.Id).Distinct().Count());
        Assert.Equal(3, posted.Count);
        Assert.Equal(2000, account.Count);
        Assert.True(all.Zip(all.Skip(1)).All(p => p.First.BookingDate >= p.Second.BookingDate), "Newest first.");
    }

    [Fact]
    public async Task BW44_the_proposal_list_shows_open_entries_with_a_proposal_that_was_not_rejected()
    {
        // [SCENARIO] BW44; bank-entry-rules BER3 (#549): each row gains the column proposedBy, "Built-in rule" for an unbound company.
        var kernel = Given40();
        var l3 = ProposalRules.PendingBank.WithProposedBy(new BankProposalListRow(E3.ToString("D"), Nov20, Lhv, -1000.00m, Eur, VendorName, BankProposalRules.EndToEndId, "link-payment", null, "PM-1", null), "Built-in rule");
        var l2 = ProposalRules.PendingBank.WithProposedBy(new BankProposalListRow(E2.ToString("D"), Nov12, Lhv, 124.00m, Eur, CustomerName, BankProposalRules.RemittanceReference, "record-received", CustomerName, null, "SI-2 124.00"), "Built-in rule");

        Assert.Equal([l3, l2], await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList));
        Assert.Equal([l3], await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, ("rule", BankProposalRules.EndToEndId)));

        Given(kernel, P, new RejectBankEntryProposal(Id(), E2));
        Assert.Equal([l3], await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList));
    }

    [Fact]
    public async Task BW45_the_statement_list_newest_first_with_status_and_uncleared_entries()
    {
        // [SCENARIO] BW45
        var kernel = WithS1();
        Given(kernel, P, Statement(S2Id, 555.50m, Credit(1.00m, bankRef: "B9")), new VoidBankStatement(Id(), Lhv, S2Id, "test"));
        var s2 = new BankStatementListRow(Stmt(S2Id), Lhv, S2Id, Nov1, Nov30, Eur, 555.50m, 556.50m, 1, 0, "void");
        var s1 = new BankStatementListRow(S1Record, Lhv, S1Id, Nov1, Nov30, Eur, 1000.00m, 555.50m, 4, 4, "imported");

        Assert.Equal([s2, s1], await BankReads.AllAsync<BankStatementListRow>(kernel, BankReadNames.StatementList));
        Assert.Equal([s2], await BankReads.AllAsync<BankStatementListRow>(kernel, BankReadNames.StatementList, ("status", "void")));
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        Assert.Equal([s1 with { UnclearedEntries = 3 }], await BankReads.AllAsync<BankStatementListRow>(kernel, BankReadNames.StatementList, ("status", "imported")));
    }

    [Fact]
    public async Task BW46_bank_accounts_show_the_statement_balance_the_ledger_balance_and_the_difference()
    {
        // [SCENARIO] BW46: S1 closes at 555.50; 1020 on 30 Nov is +434.00 (PR-1) − 1000.00 (PM-1) = −566.00.
        var kernel = WithS1();
        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));
        Given(kernel, P, new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset), NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"));

        var rows = await BankReads.AllAsync<BankAccountListRow>(kernel, BankReadNames.AccountList);

        Assert.Equal(
            [
                new BankAccountListRow(Lhv, Lhv, LhvName, LhvIban, Eur, BankGl, Nov30, 555.50m, -566.00m, 1121.50m, 3, false),
                new BankAccountListRow("SEB", "SEB", "SEB", SebIban, Eur, SecondBank, null, null, 0m, null, 0, false),
            ],
            rows);
    }

    [Fact]
    public async Task BW47_payment_files_newest_execution_date_first_with_a_status_filter()
    {
        // [SCENARIO] BW47
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m, Nov20), Pay(20.00m, Nov21), Pay(30.00m, Nov19)); // PM-1, PM-2, PM-3
        Guid f1 = new("6f1e0000-0000-4000-8000-0000000000c1"), f2 = new("6f1e0000-0000-4000-8000-0000000000c2"), f3 = new("6f1e0000-0000-4000-8000-0000000000c3");
        Given(
            kernel,
            P,
            new CreatePaymentFile(Id(), f1, Lhv, Nov20, [new PaymentFileLine("PM-1")]),
            new CreatePaymentFile(Id(), f2, Lhv, Nov21, [new PaymentFileLine("PM-2")]),
            new MarkPaymentFileSent(Id(), f2),
            new CreatePaymentFile(Id(), f3, Lhv, Nov19, [new PaymentFileLine("PM-3")]),
            new CancelPaymentFile(Id(), f3, "not needed"));

        var rows = await BankReads.AllAsync<PaymentFileListRow>(kernel, BankReadNames.PaymentFileList);

        Assert.Equal(
            [
                new PaymentFileListRow(f2.ToString("D"), f2.ToString("N"), Lhv, Nov21, Eur, 1, 20.00m, "sent", 1),
                new PaymentFileListRow(f1.ToString("D"), f1.ToString("N"), Lhv, Nov20, Eur, 1, 10.00m, "created", 1),
                new PaymentFileListRow(f3.ToString("D"), f3.ToString("N"), Lhv, Nov19, Eur, 1, 30.00m, "cancelled", 1),
            ],
            rows);
        Assert.Equal([f2.ToString("D")], (await BankReads.AllAsync<PaymentFileListRow>(kernel, BankReadNames.PaymentFileList, ("status", "sent"))).Select(r => r.Id));
    }

    [Fact]
    public async Task BW48_the_entry_record_shows_the_entry_its_proposal_and_what_cleared_it()
    {
        // [SCENARIO] BW48
        var kernel = WithS1();

        var proposed = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(kernel, BankReadNames.Entry, E1.ToString("D")))?.Values);

        Assert.Equal(
            ("LHV LHV-2026-11-001 / 1", BankEntryListStatus.Proposed, "record-received", BankProposalRules.Reference, 434.00m, BankGl),
            (proposed.Title, proposed.Status, proposed.ProposalKind, proposed.ProposalRule, proposed.PaymentAmount, proposed.GlAccount));
        Assert.Equal(new RecordRef(CustomerC.ToString("D"), CustomerName), proposed.ProposalParty);
        Assert.Equal([new BankProposalApplicationView("SI-1", 434.00m)], proposed.ProposalApplications);
        Assert.Null(proposed.Payment);
        Assert.Null(proposed.PostingNo);

        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")), Post(E4, To(FinancialCosts)));
        var matched = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(kernel, BankReadNames.Entry, E1.ToString("D")))?.Values);
        Assert.Equal((BankEntryListStatus.Matched, (string?)null), (matched.Status, matched.ProposalKind));
        Assert.Equal("PR-1", matched.Payment?.Id);

        var snapshot = await BankReads.ReadAsync(kernel, BankReadNames.Entry, E4.ToString("D"));
        var posted = Assert.IsType<BankEntryView>(snapshot?.Values);
        Assert.Equal((BankEntryListStatus.Posted, (string?)"BP-1", -2.50m, 2.50m), (posted.Status, posted.PostingNo, posted.Amount, posted.PaymentAmount));
        Assert.Equal(BankStreams.Entry(Company, E4), snapshot!.Stream);

        var record = BankReads.Record(kernel, BankReadNames.Entry);
        Assert.True(record.Journal, "The record shows the posting's journal.");
        Assert.Equal("postingNo", record.NumberField);
        Assert.Equal("status", record.StatusField);
        Assert.Null(await BankReads.ReadAsync(kernel, BankReadNames.Entry, Guid.NewGuid().ToString("D")));
        Assert.Null(await BankReads.ReadAsync(kernel, BankReadNames.Entry, "not-a-guid"));
    }

    private static RecordAction Action(RecordReadDefinition record, string command, string? whenEquals) =>
        record.Actions.SingleOrDefault(a => a.Command == command && a.WhenEquals == whenEquals)
        ?? throw new Xunit.Sdk.XunitException($"The record offers no {command} when {whenEquals}; it offers {string.Join(", ", record.Actions.Select(a => $"{a.Command}@{a.WhenField}={a.WhenEquals}"))}.");

    private static string Prefill(RecordAction action) => Json(action.Prefill.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value));

    [Fact]
    public void BW32_BW34_the_entry_record_offers_accept_reject_post_unmatch_and_reverse_by_status_and_proposal_kind()
    {
        // [SCENARIO] BW32, BW33, BW34
        var record = BankReads.Record(WithParties(), BankReadNames.Entry);

        var received = Action(record, "payment.record-received", "record-received");
        Assert.Equal("proposalKind", received.WhenField);
        Assert.Equal(("Accept proposal", "Kinnita ettepanek"), (received.Labels?["en"], received.Labels?["et"]));
        Assert.Equal(
            Json(new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["amount"] = "paymentAmount", ["applications"] = "proposalApplications", ["bankAccount"] = "glAccount", ["bankEntryId"] = "$self",
                ["currency"] = "currency", ["customerId"] = "proposalParty", ["postingDate"] = "bookingDate", ["reference"] = "reference",
            }),
            Prefill(received));

        var made = Action(record, "payment.record-made", "record-made");
        Assert.Equal("proposalParty", made.Prefill["vendorId"]);
        Assert.Equal(("paymentAmount", "proposalApplications", "$self"), (made.Prefill["amount"], made.Prefill["applications"], made.Prefill["bankEntryId"]));

        var link = Action(record, "bank-entry.match-payment", "link-payment");
        Assert.Equal(Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["entryId"] = "$self", ["paymentNo"] = "proposalPaymentNo" }), Prefill(link));
        Assert.Equal("Accept proposal", link.Labels?["en"]);

        var reject = Action(record, "bank-entry.reject-proposal", BankEntryListStatus.Proposed);
        Assert.Equal(("status", "$self"), (reject.WhenField, reject.Prefill["entryId"]));
        Assert.Equal(("Reject proposal", "Lükka ettepanek tagasi"), (reject.Labels?["en"], reject.Labels?["et"]));

        foreach (var status in new[] { BankEntryListStatus.Unmatched, BankEntryListStatus.Proposed })
        {
            var post = Action(record, "bank-entry.post-to-account", status);
            Assert.Equal(("status", "$self"), (post.WhenField, post.Prefill["entryId"]));
        }

        Assert.Equal("$self", Action(record, "bank-entry.unmatch", BankEntryListStatus.Matched).Prefill["entryId"]);
        var reverse = Action(record, "bank-entry.reverse-posting", BankEntryListStatus.Posted);
        Assert.Equal(Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["entryId"] = "$self", ["postingDate"] = "bookingDate" }), Prefill(reverse));

        // Duplicate and void entries offer nothing.
        Assert.DoesNotContain(record.Actions, a => a.WhenEquals is BankEntryListStatus.Duplicate or BankEntryListStatus.Void);
        Assert.Equal(10, record.Actions.Count); // accept ×3, reject, post ×2, unmatch, reverse; record refund from vendor and to customer (spec refunds RF52, #401)
    }

    [Fact]
    public async Task BW33_a_vendor_iban_proposal_reads_as_a_payment_made_with_a_positive_amount()
    {
        // [SCENARIO] BW33 (givens of B28): V has A in effect and PI-1 open 1000.00; a debit of 1000.00 to A.
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m), Statement("LHV-V", 2000.00m, Debit(1000.00m, iban: IbanA, bankRef: "V1")));

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(kernel, BankReadNames.Entry, EntryId("LHV-V", 1).ToString("D")))?.Values);

        Assert.Equal(("record-made", 1000.00m, -1000.00m), (view.ProposalKind, view.PaymentAmount, view.Amount));
        Assert.Equal(new RecordRef(VendorV.ToString("D"), VendorName), view.ProposalParty);
        Assert.Equal([new BankProposalApplicationView("PI-1", 1000.00m)], view.ProposalApplications);
    }

    [Fact]
    public async Task BW49_the_statement_record_with_its_entries_and_the_void_action()
    {
        // [SCENARIO] BW49
        var kernel = WithS1();

        var snapshot = await BankReads.ReadAsync(kernel, BankReadNames.Statement, S1Record);

        var view = Assert.IsType<BankStatementView>(snapshot?.Values);
        Assert.Equal(
            ("LHV LHV-2026-11-001", Lhv, S1Id, LhvIban, Eur, Nov1, Nov30, 1000.00m, 555.50m, 558.00m, 1002.50m, 4, 4, "imported"),
            (view.Title, view.BankAccount, view.StatementId, view.Iban, view.Currency, view.FromDate, view.ToDate, view.OpeningBalance, view.ClosingBalance, view.CreditTotal, view.DebitTotal, view.LineCount, view.UnclearedEntries, view.Status));
        Assert.StartsWith("sha256:", view.ContentHash, StringComparison.Ordinal);
        Assert.Equal(BankStreams.Statement(Company, Lhv, S1Id), snapshot!.Stream);
        Assert.Null(await BankReads.ReadAsync(kernel, BankReadNames.Statement, Stmt("nope")));

        var record = BankReads.Record(kernel, BankReadNames.Statement);
        var related = Assert.Single(record.Related);
        Assert.Equal((BankReadNames.EntryList, "statement", "Entries", "Kanded"), (related.Query, related.Filter, related.Labels["en"], related.Labels["et"]));
        var voidAction = Assert.Single(record.Actions);
        Assert.Equal(("bank-statement.void", "status", "imported"), (voidAction.Command, voidAction.WhenField, voidAction.WhenEquals));
        Assert.Equal(Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["bankAccount"] = "bankAccount", ["statementId"] = "statementId" }), Prefill(voidAction));
    }

    [Fact]
    public async Task BW50_the_bank_account_record_with_its_balances_and_related_statements_and_entries()
    {
        // [SCENARIO] BW50
        var kernel = WithS1();

        var view = Assert.IsType<BankAccountView>((await BankReads.ReadAsync(kernel, BankReadNames.Account, Lhv))?.Values);

        Assert.Equal(new BankAccountView(Lhv, LhvName, LhvIban, LhvBic, Eur, BankGl, false, Nov30, 555.50m, -1000.00m, 1555.50m, 4), view);
        var record = BankReads.Record(kernel, BankReadNames.Account);
        Assert.Equal(
            new[] { ("statements", BankReadNames.StatementList, "bankAccount", "Statements", "Väljavõtted"), ("entries", BankReadNames.EntryList, "bankAccount", "Entries", "Kanded") },
            record.Related.Select(r => (r.Id, r.Query, r.Filter, r.Labels["en"], r.Labels["et"])).ToArray());
        Assert.Null(await BankReads.ReadAsync(kernel, BankReadNames.Account, "NOPE"));
    }

    [Fact]
    public async Task BW51_the_payment_file_record_with_its_lines_actions_and_the_pain001_download()
    {
        // [SCENARIO] BW51
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, PurchaseInvoice(1000.00m), Pay(1000.00m, applications: Apply("PI-1")));
        var file = new Guid("6f1e0000-0000-4000-8000-0000000000d1");
        Given(kernel, P, new CreatePaymentFile(Id(), file, Lhv, Nov20, [new PaymentFileLine("PM-1")]));

        var view = Assert.IsType<PaymentFileView>((await BankReads.ReadAsync(kernel, BankReadNames.PaymentFile, file.ToString("D")))?.Values);

        Assert.Equal(
            (file.ToString("N"), Lhv, CompanyName, LhvIban, Nov20, Eur, 1, 1000.00m, "created", 1),
            (view.MessageId, view.BankAccount, view.DebtorName, view.DebtorIban, view.ExecutionDate, view.Currency, view.TransactionCount, view.ControlSum, view.Status, view.Version));
        Assert.Equal(new PaymentFileLineView("PM-1", new RecordRef(VendorV.ToString("D"), VendorName), IbanA, BicA, 1000.00m, null, "A-1001"), Assert.Single(view.Lines));

        var record = BankReads.Record(kernel, BankReadNames.PaymentFile);
        Assert.Equal(
            new[] { ("payment-file.cancel", "status", "created"), ("payment-file.mark-sent", "status", "created"), ("payment-file.regenerate", "status", "created") },
            record.Actions.Select(a => (a.Command, a.WhenField ?? "", a.WhenEquals ?? "")).OrderBy(a => a.Command, StringComparer.Ordinal).ToArray());
        Assert.All(record.Actions, a => Assert.Equal("$self", a.Prefill["fileId"]));
        var download = Assert.Single(record.Downloads);
        Assert.Equal(("/bank/payment-files/{id}", "Download pain.001", "Laadi alla pain.001", "status", "cancelled"), (download.Route, download.Labels["en"], download.Labels["et"], download.UnlessField, download.UnlessEquals));
    }

    [Fact]
    public async Task BW52_another_companys_bank_data_never_shows()
    {
        // [SCENARIO] BW52
        var kernel = Given40();
        var other = new CompanyId(Guid.NewGuid());
        var query = BankReads.Query(kernel, BankReadNames.EntryList);

        var page = await query.Read(Scope(kernel, company: other), BankReads.Request(), Ct);

        Assert.Empty(page.Rows);
        Assert.Null(await BankReads.Record(kernel, BankReadNames.Entry).Read(Scope(kernel, company: other), E1.ToString("D"), Ct));
        Assert.Null(await BankReads.Record(kernel, BankReadNames.Statement).Read(Scope(kernel, company: other), S1Record, Ct));
    }

    [Fact]
    public void BW82_the_bank_views_are_in_the_banking_section_with_their_places_and_filters()
    {
        // [SCENARIO] BW82 (sections and navOrder of #365's docs/specs/reports-and-navigation-ui.md)
        var views = BankReads.Views(WithParties());

        (string Id, string Kind, string? Query, string En, string Et, int NavOrder, string[] Filters)[] expected =
        [
            ("bank-account.list", "grid", BankReadNames.AccountList, "Bank accounts", "Pangakontod", 20, ["blocked"]),
            ("bank-entry.list", "grid", BankReadNames.EntryList, "Bank entries", "Pangakanded", 30, ["status", "bookingDate", "amount"]),
            ("bank-entry.proposals", "grid", BankReadNames.ProposalList, "Match proposals", "Sobitamise ettepanekud", 40, ["rule", "bookingDate"]),
            ("bank-statement.list", "grid", BankReadNames.StatementList, "Bank statements", "Pangaväljavõtted", 50, ["status", "toDate"]),
            ("bank.statement-upload", "page", null, "Upload bank statement", "Laadi üles pangaväljavõte", 60, []),
            ("payment-file.list", "grid", BankReadNames.PaymentFileList, "Payment files", "Maksefailid", 70, ["status", "executionDate"]),
        ];
        foreach (var (id, kind, query, en, et, navOrder, filters) in expected)
        {
            Assert.True(views.TryGetValue(id, out var view), $"No view {id}.");
            Assert.Equal(kind, view.GetProperty("kind").GetString());
            if (query is null)
            {
                Assert.Equal(BankReadNames.UploadPage, view.GetProperty("page").GetString());
            }
            else
            {
                Assert.Equal(query, view.GetProperty("query").GetString());
            }

            Assert.Equal((en, et), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
            var section = view.GetProperty("section");
            Assert.Equal(("banking", "Banking and inbox", "Pank ja sisendkaust", 60), (section.GetProperty("id").GetString(), section.GetProperty("title").GetProperty("en").GetString(), section.GetProperty("title").GetProperty("et").GetString(), section.GetProperty("order").GetInt32()));
            Assert.Equal(navOrder, view.GetProperty("navOrder").GetInt32());
            var viewFilters = view.TryGetProperty("filters", out var f) ? f.EnumerateArray().Select(x => x.GetProperty("field").GetString()!).ToArray() : [];
            Assert.Equal(filters, viewFilters);
        }

        var form = views["bank-entry.post-to-account"];
        Assert.Equal(("form", "bank-entry.post-to-account", "journal-lines"), (form.GetProperty("kind").GetString(), form.GetProperty("command").GetString(), form.GetProperty("preview").GetString()));
    }
}
