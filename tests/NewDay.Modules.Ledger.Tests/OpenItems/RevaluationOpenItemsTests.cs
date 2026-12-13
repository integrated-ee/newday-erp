using System.Reflection;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §6 (#301), in memory: the revaluation reads only the items still open (decisions 21–25), and covers
/// items posted before the first period (decision 27). Scenarios G56–G62, the bucket function and its test vectors
/// (decision 22), and the value reads of decision 25. The PostgreSQL scenarios G63–G66 are in
/// <see cref="RevaluationOpenItemsPostgresTests"/> and <see cref="RevaluationLockTableTests"/>.
/// </summary>
public sealed class RevaluationOpenItemsTests
{
    private static PostRevaluation Revalue(DateOnly? date = null) => new(Id(), date ?? Nov30);

    private static RevaluedItem Pi1At095(string no = "PI-1") => new(no, V, Payables, Usd, -1000.00m, -920.00m, 0.95m, -950.00m, -30.00m);

    private static RevaluedItem Si1At095(string no = "SI-1") => new(no, C, Receivables, Usd, 124.00m, 114.08m, 0.95m, 117.80m, 3.72m);

    private static RevaluedItem Si0At095(string no) => new(no, C, Receivables, Usd, 120.00m, 108.00m, 0.95m, 114.00m, 6.00m);

    /// <summary>What simulate and execute must agree on.</summary>
    private static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors }).ToArray());

    /// <summary>Simulates (which must change nothing, rows included), then executes; both must agree.</summary>
    internal static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, params Command[] commands)
    {
        var before = (kernel.Log.Count, kernel.Journal.Count, Json(RowSnapshot(kernel)));
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(commands));
        Assert.Equal(before, (kernel.Log.Count, kernel.Journal.Count, Json(RowSnapshot(kernel))));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(commands));
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    private static RevaluationPosted Posted(ExecutionResult result)
    {
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return Assert.Single(result.Events.Select(e => e.Event).OfType<RevaluationPosted>());
    }

    // --- decision 22: the bucket -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SI-1", 0x760B917Fu, 4)]
    [InlineData("PI-1", 0x23ABDB34u, 15)]
    [InlineData("SC-1", 0xC1082BD1u, 9)]
    [InlineData("SI-2", 0x770B9312u, 9)]
    public void D22_the_test_vectors_of_the_spec(string documentNo, uint hash, int bucket)
    {
        // The spec's vectors pin the test's own FNV-1a (so it is the function the spec means), then the module's.
        Assert.Equal(hash, Fnv1a(documentNo));
        Assert.Equal(bucket, BucketOf(documentNo));
        Assert.Equal(bucket, LedgerItemRows.Bucket(documentNo));
    }

    [Theory]
    [InlineData(" SI-1", 5)] // not trimmed: SI-1 is 04
    [InlineData("si-1", 6)]  // not case-folded
    [InlineData("Õ-1", 0)] // UTF-8 bytes C3 95, not UTF-16 or Latin-1
    [InlineData("SI-0", 7)]
    [InlineData("SI-3", 14)]
    [InlineData("SI-8", 15)]
    [InlineData("PR-1", 1)]
    public void D22_the_bucket_is_over_the_raw_number_as_UTF_8(string documentNo, int bucket)
    {
        Assert.Equal(bucket, BucketOf(documentNo));
        Assert.Equal(bucket, LedgerItemRows.Bucket(documentNo));
    }

    [Fact]
    public void D22_the_bucket_of_any_number_is_the_spec_function_and_in_0_to_15() =>
        Gen.String.Sample(
            no =>
            {
                var bucket = LedgerItemRows.Bucket(no);
                Assert.InRange(bucket, 0, 15);
                Assert.Equal(BucketOf(no), bucket);
            },
            iter: 500);

    [Fact]
    public void D22_a_thousand_sequential_numbers_spread_over_all_sixteen_buckets()
    {
        // Why the halves are folded: SI-0..SI-9 all have the top four bits 7; the fold must still spread them.
        var counts = Enumerable.Range(1, 1000).GroupBy(i => LedgerItemRows.Bucket("SI-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(16, counts.Count);
        Assert.All(counts.Values, c => Assert.InRange(c, 30, 100));
    }

    [Fact]
    public void D21_the_rows_are_keyed_company_bucket_and_month_as_the_spec_writes_them()
    {
        Assert.Equal((OpenCategory, ActivityCategory, 16), (LedgerItemRows.OpenItemsCategory, LedgerItemRows.ItemActivityCategory, LedgerItemRows.Buckets));
        Assert.Equal($"ledger.open-items/{Company.Value:D}:04", LedgerItemRows.OpenItems(Company, 4).ToString());
        Assert.Equal($"ledger.open-items/{Company.Value:D}:15", LedgerItemRows.OpenItems(Company, 15).ToString());
        Assert.Equal($"ledger.item-activity/{Company.Value:D}:09:2026-11", LedgerItemRows.ItemActivity(Company, 9, Nov(1)).ToString());
        Assert.Equal(OpenRow(0), LedgerItemRows.OpenItems(Company, 0));
        Assert.Equal(ActivityRow(15, Dec1), LedgerItemRows.ItemActivity(Company, 15, Dec1));
    }

    // --- G56–G58: items posted before the first period (decision 27) ----------------------------------------------------

    [Fact]
    public void G56_an_item_posted_before_the_first_period_is_revalued_like_any_other()
    {
        // [SCENARIO] G56: SI-0 (200.00 USD at 0.90 on 15 Dec 2025, 80.00 paid 20 Dec 2025) is open 120.00 / 108.00; at
        // 0.95 it is 114.00, +6.00. The release before read the month rows from January 2026 on and never saw it.
        var (kernel, si0, si1, pi1) = Si0Kernel();

        var result = SimulateThenExecute(kernel, Revalue());

        var items = OrderedAsLines(Pi1At095(pi1), Si0At095(si0), Si1At095(si1));
        Assert.Equal(Json(new RevaluationPosted("RV-1", Nov30, Dec1, items, 9.72m, 30.00m)), Json(Posted(result)));
        var entries = result.JournalEntries;
        Assert.Equal(2, entries.Count);
        Assert.Equal((Nov30, "RV-1", Dec1, "RV-1"), (entries[0].PostingDate, entries[0].DocumentNo, entries[1].PostingDate, entries[1].DocumentNo));
        (string, decimal)[] first = [.. items.Select(i => (i.Account, i.Difference)), (UnrealizedGains, -9.72m), (UnrealizedLosses, 30.00m)];
        Assert.Equal(first, AccountsAndAmounts(entries[0]));
        Assert.Equal(first.Select(l => (l.Item1, -l.Item2)).ToArray(), AccountsAndAmounts(entries[1]));
        Assert.Equal(Json(items.Select(i => new { i.DocumentNo, i.Party })), Json(entries[0].Lines.Take(3).Select(l => new { DocumentNo = l.Description, l.Party })));
        Assert.All(entries[0].Lines.Take(3), l => Assert.Equal(new Money(0.00m, UsdCurrency), l.SourceAmount));
        Assert.All(entries, e => Assert.True(e.PostingDate >= new DateOnly(2026, 1, 1), "Nothing posts before the first period."));
    }

    [Fact]
    public void G57_an_item_closed_before_the_first_period_is_not_revalued_and_its_stream_is_not_read()
    {
        // [SCENARIO] G57 first: SI-0 paid in full on 20 Dec 2025: no event since, so no row leads to it.
        var (kernel, si0, si1, pi1) = Si0Kernel(si0Paid: 200.00m);

        var result = SimulateThenExecute(kernel, Revalue());

        Assert.Equal(Json(OrderedAsLines(Pi1At095(pi1), Si1At095(si1))), Json(Posted(result).Items));
        Assert.DoesNotContain(PaymentStreams.OpenItem(Company, si0).ToString(), ReadStreams(result));
        Assert.Contains(PaymentStreams.OpenItem(Company, si1).ToString(), ReadStreams(result));
    }

    [Fact]
    public void G57_an_item_from_before_the_first_period_paid_after_the_date_is_found_through_Decembers_activity_row()
    {
        // [SCENARIO] G57 second: SI-0's last 120.00 USD received and applied on 3 Dec 2026: closed now, open on 30 Nov.
        var (kernel, si0, si1, pi1) = Si0Kernel();
        _ = Run(kernel, Receive(120.00m, Dec(3), si0));
        Assert.Equal(0m, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, si0))!.Remaining);

        var result = SimulateThenExecute(kernel, Revalue());

        var posted = Posted(result);
        Assert.Equal(Json(OrderedAsLines(Pi1At095(pi1), Si0At095(si0), Si1At095(si1))), Json(posted.Items));
        Assert.Equal((9.72m, 30.00m), (posted.Gains, posted.Losses));
        Assert.Contains(ActivityRow(BucketOf(si0), Dec1).ToString(), ReadStreams(result));
    }

    [Fact]
    public void G58_a_holding_revaluation_that_left_out_an_item_before_the_first_period_blocks_the_close_until_posted_again()
    {
        // [SCENARIO] G58: RV-1 as the release before computed it (PI-1 and SI-1 only), seeded with its accounts record and
        // the RV series at 1. Closing November compares it with what revaluation.post would give now, which includes SI-0.
        var (kernel, si0, si1, pi1) = Si0Kernel();
        var rv1 = new RevaluationPosted("RV-1", Nov30, Dec1, OrderedAsLines(Pi1At095(pi1), Si1At095(si1)), 3.72m, 30.00m);
        kernel.Seed(LedgerStreams.Revaluation(Company, "RV-1"), rv1);
        SeedRevaluationAccounts(kernel, "RV-1", UnrealizedGains, UnrealizedLosses);
        kernel.DefineNumberSeries(new NumberSeriesDefinition(LedgerNumberSeries.Revaluation, "RV-", 0), 1, Company);

        var refused = SimulateThenExecute(kernel, new ClosePeriod(Id(), Nov(1)));

        Assert.False(refused.Committed);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, refused.Errors[0].Code);
        var blocker = Assert.Single(refused.Errors.Skip(1));
        Assert.Equal(LedgerErrors.RevaluationNotPosted, blocker.Code);
        Assert.Equal(Json(new Dictionary<string, string> { ["date"] = "2026-11-30", ["no"] = "RV-1" }), Json(blocker.Args));
        Assert.Equal("revaluation.reverse", blocker.Suggestion?.Command);

        _ = Run(kernel, new ReverseRevaluation(Id(), "RV-1"));
        var rv2 = SimulateThenExecute(kernel, Revalue());
        Assert.Equal("RV-2", Assert.Single(rv2.Numbers).Value);
        var posted = Posted(rv2);
        Assert.Equal(Json(OrderedAsLines(Pi1At095(pi1), Si0At095(si0), Si1At095(si1))), Json(posted.Items));
        Assert.Equal((9.72m, 30.00m), (posted.Gains, posted.Losses));

        var closed = SimulateThenExecute(kernel, new ClosePeriod(Id(), Nov(1)));
        Assert.True(closed.Committed && closed.Succeeded, Json(closed.Errors));
        Assert.Equal(Nov(1), Assert.Single(closed.Events.Select(e => e.Event).OfType<PeriodClosed>()).Start);
    }

    /// <summary>
    /// Seeds the record <c>ledger.revaluation-accounts</c> (decision 15) that G58 names. Its state type and key are internal
    /// to the module, so they are reached by name: <c>RevaluationAccounts(GainsAccount, LossesAccount)</c> under
    /// <c>LedgerIndexes.RevaluationAccountsOf(company, no)</c>.
    /// </summary>
    private static void SeedRevaluationAccounts(InMemoryKernel kernel, string no, string gains, string losses)
    {
        var assembly = typeof(LedgerModule).Assembly;
        var type = assembly.GetType("NewDay.Modules.Ledger.RevaluationAccounts", throwOnError: true)!;
        var state = Activator.CreateInstance(type, gains, losses)!;
        var indexes = assembly.GetType("NewDay.Modules.Ledger.LedgerIndexes", throwOnError: true)!;
        var stream = (StreamId)indexes.GetMethod("RevaluationAccountsOf", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [Company, no])!;
        Assert.Equal("ledger.revaluation-accounts", stream.Category);
        kernel.SeedRecord(stream, state);
    }

    // --- G59: the rows ------------------------------------------------------------------------------------------------------

    [Fact]
    public void G59_the_rows_list_the_invoices_and_credit_memos_open_now_and_each_months_activity()
    {
        // [SCENARIO] G59. Buckets (decision 22): SI-1 04, PI-1 15, SC-1 and SI-2 09; PR-1 01 and PR-2 08 are payments.
        var kernel = Section6Kernel(SaleOf(50.00m, Nov(6), currency: null), Receive(50.00m, Nov(10)), StandaloneMemo(10.00m, Nov(20)));
        Assert.Equal((4, 15, 9, 9), (BucketOf("SI-1"), BucketOf("PI-1"), BucketOf("SC-1"), BucketOf("SI-2")));
        Assert.NotNull(kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SC-1")));
        Assert.Equal(Eur, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-2"))!.Item.Currency);

        // (1)
        Assert.Equal(Json(new LedgerOpenItems([E("SI-1", Usd, Nov(5))], [M(Usd, Nov(1), Nov(5))])), Json(kernel.State<LedgerOpenItems>(OpenRow(4))));
        Assert.Equal(
            Json(new LedgerOpenItems([E("SC-1", Usd, Nov(20)), E("SI-2", Eur, Nov(6))], [M(Eur, Nov(1), Nov(6)), M(Usd, Nov(1), Nov(20))])),
            Json(kernel.State<LedgerOpenItems>(OpenRow(9))));
        Assert.Equal(Json(new LedgerOpenItems([E("PI-1", Usd, Nov(5))], [M(Usd, Nov(1), Nov(5))])), Json(kernel.State<LedgerOpenItems>(OpenRow(15))));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(ActivityOf(kernel, 4, Nov(1))));
        Assert.Equal(Json(new[] { E("SC-1", Usd, Nov(20)), E("SI-2", Eur, Nov(6)) }), Json(ActivityOf(kernel, 9, Nov(1))));
        Assert.Equal(Json(new[] { E("PI-1", Usd, Nov(5)) }), Json(ActivityOf(kernel, 15, Nov(1))));
        // Nothing else is listed: never PR-1 or another payment.
        Assert.Equal(
            new[] { OpenRow(4).ToString(), OpenRow(9).ToString(), OpenRow(15).ToString(), ActivityRow(4, Nov(1)).ToString(), ActivityRow(9, Nov(1)).ToString(), ActivityRow(15, Nov(1)).ToString() }.Order(StringComparer.Ordinal).ToArray(),
            ActualRowContent(kernel).Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(Json(ExpectedRowContent(kernel)), Json(ActualRowContent(kernel)));

        // (2) SI-1 paid in full on 3 Dec: it leaves 04's entries; December's activity lists it; 04 gains (USD, Dec, 5 Nov).
        var payment = Receive(124.00m, Dec(3), "SI-1");
        _ = SimulateThenExecute(kernel, payment);
        Assert.Empty(OpenEntries(kernel, 4));
        Assert.Equal(Json(new[] { M(Usd, Nov(1), Nov(5)), M(Usd, Dec1, Nov(5)) }), Json(MonthsOf(kernel, 4)));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(ActivityOf(kernel, 4, Dec1)));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(ActivityOf(kernel, 4, Nov(1))));

        // (3) the settlement unapplied on 4 Dec: SI-1 is back; December lists it once.
        _ = SimulateThenExecute(kernel, new UnapplySettlement(Id(), payment.CommandId, Dec(4)));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(OpenEntries(kernel, 4)));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(ActivityOf(kernel, 4, Dec1)));
        Assert.Equal(Json(new[] { M(Usd, Nov(1), Nov(5)), M(Usd, Dec1, Nov(5)) }), Json(MonthsOf(kernel, 4)));

        // (4) SC-1 reversed on 4 Dec: it leaves 09's entries; 09:2026-12 lists it; 09 gains (USD, Dec, 20 Nov).
        _ = SimulateThenExecute(kernel, new ReverseSalesCreditMemo(Id(), "SC-1", Dec(4)));
        Assert.Equal(Json(new[] { E("SI-2", Eur, Nov(6)) }), Json(OpenEntries(kernel, 9)));
        Assert.Equal(Json(new[] { M(Eur, Nov(1), Nov(6)), M(Usd, Nov(1), Nov(20)), M(Usd, Dec1, Nov(20)) }), Json(MonthsOf(kernel, 9)));
        Assert.Equal(Json(new[] { E("SC-1", Usd, Nov(20)) }), Json(ActivityOf(kernel, 9, Dec1)));
        Assert.Equal(Json(ExpectedRowContent(kernel)), Json(ActualRowContent(kernel)));

        // (5) step 2's command simulated again with a new command id: no row changes (states and versions).
        var rows = Json(RowSnapshot(kernel));
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(payment with { CommandId = Id() }));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(rows, Json(RowSnapshot(kernel)));
    }

    [Fact]
    public void G59_every_item_event_of_a_bucket_raises_the_version_of_its_existing_rows_even_when_nothing_listed_changes()
    {
        // Decision 21: the key sees only the stream and the event, so PR-2's events (bucket 08) reach 08's rows, and a row
        // that exists is written with its state unchanged. SI-5 (EUR, bucket 08) makes 08's open row exist first.
        var kernel = Section6Kernel(SaleOf(50.00m, Nov(6), currency: null), SaleOf(10.00m, Nov(6), currency: null), SaleOf(10.00m, Nov(6), currency: null), SaleOf(40.00m, Nov(6), currency: null));
        Assert.Equal(8, BucketOf("SI-5"));
        Assert.Equal(8, BucketOf("PR-2"));
        _ = Run(kernel, Receive(1.00m, Nov(9))); // PR-1 (bucket 01): no row of 01 existed, so none is written
        Assert.Null(kernel.State<LedgerOpenItems>(OpenRow(1)));
        var before = kernel.Load(OpenRow(8));
        Assert.NotNull(before.State);

        _ = Run(kernel, Receive(1.00m, Nov(9))); // PR-2 opened: a payment item event of bucket 08

        var after = kernel.Load(OpenRow(8));
        Assert.Equal(Json(before.State), Json(after.State));
        Assert.Equal(before.Version + 1, after.Version);
    }

    // --- G60: a write-off that holds on the date ------------------------------------------------------------------------------

    [Fact]
    public void G60_a_write_off_unapplied_after_the_date_still_holds_on_it()
    {
        // [SCENARIO] G60: 123.00 of SI-1's 124.00 USD paid 20 Nov at 0.92 (113.16); the last 1.00 USD (0.92) written off on
        // 21 Nov; that write-off unapplied on 1 Dec. A run that took SI-1 as open now would list it (1.00, 0.92, 0.95, 0.95, 0.03).
        var kernel = Section6Kernel(WriteOffSetup(), Receive(123.00m, Nov(20), "SI-1"));
        Assert.Equal((1.00m, 0.92m), (kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))!.Remaining, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))!.RemainingAccounting));
        var writeOff = new WriteOffOpenItem(Id(), "SI-1", Nov(21), "Rounding by the payer");

        _ = SimulateThenExecute(kernel, writeOff);
        Assert.DoesNotContain(OpenEntries(kernel, 4), e => e.DocumentNo == "SI-1");
        Assert.Equal(Json(new[] { Pi1At095() }), Json(Posted(SimulateThenExecute(kernel, Revalue())).Items));

        _ = Run(kernel, new ReverseRevaluation(Id(), "RV-1"));
        _ = Run(kernel, new UnapplySettlement(Id(), writeOff.CommandId, Dec1));
        Assert.Equal(Json(new[] { E("SI-1", Usd, Nov(5)) }), Json(OpenEntries(kernel, 4)));
        Assert.Equal(1.00m, kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))!.Remaining);

        var rv2 = SimulateThenExecute(kernel, Revalue());
        Assert.Equal("RV-2", Assert.Single(rv2.Numbers).Value);
        Assert.Equal(Json(new[] { Pi1At095() }), Json(Posted(rv2).Items));
    }

    // --- G61: a plan ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void G61_a_revaluation_sees_the_invoice_of_an_earlier_step_of_its_plan()
    {
        // [SCENARIO] G61: SI-9 (here the next number, SI-2) 10.00 USD posted 29 Nov at 0.92 = 9.20; at 0.95 9.50: +0.30.
        var kernel = Section6Kernel();
        var rows = Json(RowSnapshot(kernel));
        Command[] plan = [SaleOf(10.00m, Nov(29)), Revalue()];

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(plan));
        Assert.Equal(rows, Json(RowSnapshot(kernel)));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(plan));

        Assert.Equal(Describe(simulated), Describe(executed));
        var si9 = NumberOf(executed, SalesNumberSeries.Invoice);
        var posted = Posted(executed);
        Assert.Equal(Json(OrderedAsLines(Pi1At095(), Si1At095(), new RevaluedItem(si9, C, Receivables, Usd, 10.00m, 9.20m, 0.95m, 9.50m, 0.30m))), Json(posted.Items));
        Assert.Equal((4.02m, 30.00m), (posted.Gains, posted.Losses));
        Assert.Equal(Json(posted), Json(Assert.Single(simulated.Events.Select(e => e.Event).OfType<RevaluationPosted>())));
    }

    // --- decision 24: rates only where something is open on the date --------------------------------------------------------

    [Fact]
    public void D24_a_currency_whose_candidates_are_all_settled_on_the_date_needs_no_rate()
    {
        // SI-2 124.00 GBP (ECB rates of 5 and 20 Nov only, so outdated on 30 Nov) is paid 20 Nov and the settlement unapplied
        // 2 Dec: open now, so a candidate through its open row, but open 0.00 on 30 Nov. No GBP rate is looked up (as
        // today): the run posts the USD items instead of refusing currency.rate-outdated.
        var kernel = Section6Kernel(
            new CreateCurrency(Id(), Gbp, "Pound sterling", 2),
            new ImportExchangeRates(Id(), "ECB", Nov(5), Eur, [new ImportedRate(Gbp, 1.15m)], RateQuotation.BasePerUnit),
            new ImportExchangeRates(Id(), "ECB", Nov(20), Eur, [new ImportedRate(Gbp, 1.14m)], RateQuotation.BasePerUnit),
            SalesInvoice(currency: Gbp));
        var payment = Receive(124.00m, Nov(20), "SI-2", currency: Gbp);
        _ = Run(kernel, payment);
        _ = Run(kernel, new UnapplySettlement(Id(), payment.CommandId, Dec(2)));
        Assert.Contains(OpenEntries(kernel, BucketOf("SI-2")), e => e.DocumentNo == "SI-2" && e.Currency == Gbp);

        var result = SimulateThenExecute(kernel, Revalue());

        Assert.Equal(Json(new[] { Pi1At095(), Si1At095() }), Json(Posted(result).Items));
        var rejected = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))));
        Assert.DoesNotContain(rejected.Errors, e => e.Code == LedgerErrors.RateMissing);
    }

    // --- decision 25: value reads -----------------------------------------------------------------------------------------------

    [Fact]
    public void D25_the_revaluation_reads_rows_and_items_as_values_with_the_canonical_selection()
    {
        // Givens: §6 (SI-1 04, PI-1 15); SI-2 124.00 USD 6 Nov and SC-1 10.00 USD 20 Nov (both 09), SI-2 part paid 3 Dec;
        // SI-3 40.00 EUR 7 Nov (14, base currency); SI-4 20.00 USD posted 2 Dec (11, after the date).
        var kernel = Section6Kernel(SalesInvoice(postingDate: Nov(6)), StandaloneMemo(10.00m, Nov(20)), SaleOf(40.00m, Nov(7), currency: null), SaleOf(20.00m, Dec(2)));
        _ = Run(kernel, Receive(62.00m, Dec(3), "SI-2"));
        Assert.Equal((9, 9, 14, 11), (BucketOf("SI-2"), BucketOf("SC-1"), BucketOf("SI-3"), BucketOf("SI-4")));

        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Revalue()));
        Assert.True(result.Succeeded, Json(result.Errors));
        var reads = result.Steps.SelectMany(s => s.Reads).ToArray();

        // Every open row, every activity row and every item is a value read, never a version read.
        Assert.All(
            reads.Where(r => r.Stream.Category is OpenCategory or ActivityCategory || r.Stream.Category == PaymentStreams.OpenItemCategory),
            r => Assert.IsType<ValueRead>(r));
        string Value(StreamId stream) => Assert.IsType<string>(Assert.Single(reads.OfType<ValueRead>(), r => r.Stream == stream).Value);

        // All 16 open rows are read; the selection of each is "{entries}#{months}", foreign currency only.
        Assert.Equal(Enumerable.Range(0, 16).Select(b => OpenRow(b).ToString()), reads.Where(r => r.Stream.Category == OpenCategory).Select(r => r.Stream.ToString()).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal("USD|2026-11-05|SI-1#USD|2026-11", Value(OpenRow(4)));
        Assert.Equal("USD|2026-11-20|SC-1;USD|2026-11-06|SI-2#USD|2026-11;USD|2026-12", Value(OpenRow(9)));
        Assert.Equal("USD|2026-11-05|PI-1#USD|2026-11", Value(OpenRow(15)));
        Assert.Equal("#", Value(OpenRow(14))); // EUR only
        Assert.Equal("#", Value(OpenRow(11))); // SI-4 and its month (earliest 2 Dec) are after the date
        Assert.Equal("#", Value(OpenRow(0)));

        // Only the selected (bucket, month) activity rows, each with its selected entries.
        Assert.Equal(
            new[] { ActivityRow(4, Nov(1)), ActivityRow(9, Nov(1)), ActivityRow(9, Dec1), ActivityRow(15, Nov(1)) }.Select(s => s.ToString()).Order(StringComparer.Ordinal),
            reads.Where(r => r.Stream.Category == ActivityCategory).Select(r => r.Stream.ToString()).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal("USD|2026-11-05|SI-1", Value(ActivityRow(4, Nov(1))));
        Assert.Equal("USD|2026-11-20|SC-1;USD|2026-11-06|SI-2", Value(ActivityRow(9, Nov(1))));
        Assert.Equal("USD|2026-11-06|SI-2", Value(ActivityRow(9, Dec1)));
        Assert.Equal("USD|2026-11-05|PI-1", Value(ActivityRow(15, Nov(1))));

        // The candidates' items are read; neither the EUR item nor the one posted after the date; no retired row.
        Assert.Equal(
            new[] { "PI-1", "SC-1", "SI-1", "SI-2" }.Select(n => PaymentStreams.OpenItem(Company, n).ToString()).Order(StringComparer.Ordinal),
            reads.Where(r => r.Stream.Category == PaymentStreams.OpenItemCategory).Select(r => r.Stream.ToString()).Distinct().Order(StringComparer.Ordinal));
        Assert.DoesNotContain(reads, r => r.Stream.Category is "ledger.currency-items" or "ledger.currencies");
    }

    [Fact]
    public void D25_separators_in_a_document_number_are_escaped_in_the_selection_and_read_back_exactly()
    {
        // Decision 25: '%', '|', ';' and '#' inside a number are percent-escaped, '%' first, so the selection reads back
        // the raw number. The SI series' prefix holds all four (and "%7C", which must not decode to '|'). The invoice,
        // 50.00 USD posted 10 Nov at 0.92 (46.00), is paid on 3 Dec: closed now, open on 30 Nov, so it is found only
        // through December's activity row, whose selection must give back its exact number.
        var kernel = Section6Kernel();
        kernel.DefineNumberSeries(new NumberSeriesDefinition(SalesNumberSeries.Invoice, "X|;#%7C-", 0), 1, Company);
        var no = NumberOf(Run(kernel, SaleOf(50.00m, Nov(10))), SalesNumberSeries.Invoice);
        Assert.Equal("X|;#%7C-2", no);
        _ = Run(kernel, Receive(50.00m, Dec(3), no));
        var bucket = BucketOf(no);

        var result = SimulateThenExecute(kernel, Revalue());

        Assert.Equal(
            Json(OrderedAsLines(Pi1At095(), Si1At095(), new RevaluedItem(no, C, Receivables, Usd, 50.00m, 46.00m, 0.95m, 47.50m, 1.50m))),
            Json(Posted(result).Items));
        var reads = result.Steps.SelectMany(s => s.Reads).OfType<ValueRead>().ToArray();
        Assert.Equal("USD|2026-11-10|X%7C%3B%23%257C-2", Assert.Single(reads, r => r.Stream == ActivityRow(bucket, Dec1)).Value);
        Assert.Contains("USD|2026-12", Assert.IsType<string>(Assert.Single(reads, r => r.Stream == OpenRow(bucket)).Value), StringComparison.Ordinal);
        Assert.Contains(PaymentStreams.OpenItem(Company, no).ToString(), ReadStreams(result));
    }

    [Fact]
    public void D25_an_item_value_holds_no_collection_so_the_kernel_can_compare_it()
    {
        // RecordingReadContext refuses a value with a collection; the item's value is a record of scalars (decision 25).
        var kernel = Section6Kernel();
        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Revalue()));
        Assert.True(result.Succeeded, Json(result.Errors));

        var item = Assert.Single(result.Steps.SelectMany(s => s.Reads).OfType<ValueRead>(), r => r.Stream == PaymentStreams.OpenItem(Company, "SI-1"));
        Assert.NotNull(item.Value);
        Assert.DoesNotContain(
            item.Value!.GetType().GetProperties(),
            p => p.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType));
        Assert.True(item.StillHolds(kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "SI-1"))));
    }

    // --- G62: the reads do not grow with history -----------------------------------------------------------------------------

    /// <summary>The spec's sizes: 1,800 and 19,800 history items. <see cref="G62Scale"/> divides them for a quicker run.</summary>
    private const int SmallHistory = 1_800;
    private const int LargeHistory = 19_800;
    private const int G62Scale = 1;

    [Fact]
    public void G62_a_company_with_ten_times_the_history_reads_exactly_the_same_states()
    {
        // [SCENARIO] G62: both companies have the same 200 USD invoices and credit memos open on 30 Nov 2026 and the same
        // November events (10 October invoices paid in full in November); they differ only in USD items posted and paid in
        // full from January 2025 to September 2026. The open items are posted first, so both number them alike.
        var small = ScaleCompany(SmallHistory / G62Scale);
        var large = ScaleCompany(LargeHistory / G62Scale);
        var command = Revalue();

        var smallSimulated = small.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var largeSimulated = large.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var smallExecuted = small.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        var largeExecuted = large.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(largeExecuted.Committed && largeExecuted.Succeeded, Json(largeExecuted.Errors));
        Assert.Equal(Describe(smallSimulated), Describe(largeSimulated));
        Assert.Equal(Describe(smallExecuted), Describe(largeExecuted));
        Assert.Equal(Describe(largeSimulated), Describe(largeExecuted));
        Assert.Equal(200, Posted(largeExecuted).Items.Count);

        // The same states, not just as many: the 16 open rows, November's activity rows, the 200 open and 10 November items.
        var reads = ReadStreams(largeExecuted);
        Assert.Equal(ReadStreams(smallExecuted), reads);
        Assert.Equal(16, reads.Count(r => r.StartsWith(OpenCategory + "/", StringComparison.Ordinal)));
        Assert.InRange(reads.Count(r => r.StartsWith(ActivityCategory + "/", StringComparison.Ordinal)), 1, 16);
        Assert.All(reads.Where(r => r.StartsWith(ActivityCategory + "/", StringComparison.Ordinal)), r => Assert.EndsWith(":2026-11", r, StringComparison.Ordinal));
        Assert.Equal(
            large.Open.Concat(large.ClosedInNovember).Select(n => PaymentStreams.OpenItem(Company, n).ToString()).Order(StringComparer.Ordinal),
            reads.Where(r => r.StartsWith(PaymentStreams.OpenItemCategory + "/", StringComparison.Ordinal)));
        Assert.DoesNotContain(reads, r => large.History.Any(h => r == PaymentStreams.OpenItem(Company, h).ToString()));
    }

    /// <summary>A company with a calendar from January 2025 (G62, G65): the open items and November events, then <paramref name="history"/> closed USD items.</summary>
    internal sealed record ScaledCompany(InMemoryKernel Kernel, string[] Open, string[] ClosedInNovember, string[] History);

    private static ScaledCompany ScaleCompany(int history)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var command in ScaleScript.Givens())
        {
            _ = Run(kernel, command);
        }

        var (open, november) = ScaleScript.OpenAndNovember(command => Run(kernel, command));
        var closed = ScaleScript.History(history, creditMemos: false, plan =>
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(plan));
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
            return result;
        });
        return new ScaledCompany(kernel, open, november, closed);
    }
}

/// <summary>
/// The scale company of G62 and G65 as a script both kernels run: company EE with fiscal years 2025 and 2026, USD at 0.92
/// from 1 Jan 2025 and 0.95 from 30 Nov 2026; 200 USD items open on 30 Nov 2026 (150 sales invoices, 30 purchase invoices,
/// 20 standalone credit memos, posted in October and November); 10 October invoices paid in full in November; then the
/// history: USD invoices posted and closed from January 2025 to September 2026, in plans.
/// </summary>
internal static class ScaleScript
{
    public static Command[] Givens() =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2025, 1, 1)),
        ApplyPack(),
        new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)),
        NewCustomer(),
        NewVendor(),
        CreateUsd(),
        UsdRate(new DateOnly(2025, 1, 1), 0.92m),
        UsdRate(Nov30, 0.95m),
    ];

    /// <summary>Posts the 200 open items and, unless told not to, the 10 closed in November; returns their numbers.</summary>
    public static (string[] Open, string[] ClosedInNovember) OpenAndNovember(Func<Command, ExecutionResult> run, bool novemberClosures = true)
    {
        var open = new List<string>();
        var november = new List<string>();
        for (var i = 0; i < 150; i++)
        {
            var date = i % 2 == 0 ? Oct(1 + (i % 28)) : Nov(1 + (i % 28));
            open.Add(OpenItemsKit.NumberOf(run(OpenItemsKit.SaleOf(10.00m + i, date)), SalesNumberSeries.Invoice));
        }

        for (var i = 0; i < 30; i++)
        {
            open.Add(OpenItemsKit.NumberOf(run(PurchaseInvoice(20.00m + i, postingDate: Nov(1 + i % 28), vendorInvoiceNo: "V-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))), Purchasing.PurchaseNumberSeries.Invoice));
        }

        for (var i = 0; i < 20; i++)
        {
            open.Add(OpenItemsKit.NumberOf(run(OpenItemsKit.StandaloneMemo(5.00m + i, Oct(10 + i))), SalesNumberSeries.CreditMemo));
        }

        for (var i = 0; i < (novemberClosures ? 10 : 0); i++)
        {
            var no = OpenItemsKit.NumberOf(run(OpenItemsKit.SaleOf(30.00m + i, Oct(15))), SalesNumberSeries.Invoice);
            _ = run(Receive(30.00m + i, Nov(16), no));
            november.Add(no);
        }

        return ([.. open], [.. november]);
    }

    /// <summary>
    /// <paramref name="items"/> USD invoices and credit memos posted from January 2025 to September 2026 and closed on their
    /// own date, 25 to a plan: sales invoices paid in full (G62: "posted and paid in full"), or, with
    /// <paramref name="creditMemos"/>, half of them sales invoices each credited in full by the other half (G65: "closed
    /// before November", half the commands). Returns the numbers of every such item.
    /// </summary>
    public static string[] History(int items, bool creditMemos, Func<Command[], ExecutionResult> runPlan)
    {
        const int PerPlan = 25;
        var numbers = new List<string>();
        var invoices = creditMemos ? items / 2 : items;
        for (var start = 0; start < invoices; start += PerPlan)
        {
            var batch = Enumerable.Range(start, Math.Min(PerPlan, invoices - start))
                .Select(i => OpenItemsKit.SaleOf(1.00m + (i % 500), new DateOnly(2025, 1, 2).AddDays(i % 630)))
                .ToArray();
            var drawn = runPlan([.. batch]).Numbers.Where(n => n.Series == SalesNumberSeries.Invoice).Select(n => n.Value).ToArray();
            Assert.Equal(batch.Length, drawn.Length);
            numbers.AddRange(drawn);
            var closers = drawn.Select((no, i) => creditMemos
                ? (Command)new PostSalesCreditMemo(Id(), no, batch[i].PostingDate)
                : Receive(batch[i].Lines[0].UnitPrice, batch[i].PostingDate, no)).ToArray();
            var closed = runPlan(closers);
            if (creditMemos)
            {
                numbers.AddRange(closed.Numbers.Where(n => n.Series == SalesNumberSeries.CreditMemo).Select(n => n.Value));
            }
        }

        return [.. numbers];
    }
}
