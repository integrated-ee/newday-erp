using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md decisions 16 and 19, core, with TESTV: the line rows gain the posting date,
/// the posting-month index <c>tax-returns.late-lines</c> holds every line whose tax-date month is earlier than its
/// posting month (and the opposite-sign row of a reversal of such a document), and the return of the posting month warns
/// <c>vat.before-first-period</c> for a document dated before the effective first period, decided at read time and
/// netted per original document.
/// <para>
/// The old company of <see cref="FirstPeriodCoreTests"/> without history: TESTV's effective first period is the legacy
/// 2026-07-01. Scenarios covered here (TESTV versions): VH77a, VH77c, VH77d (a) and (b). The KMD versions (and VH77,
/// VH77b, which need the Estonian late purchase rule) are in <c>Estonia/History/EstonianLateLinesTests</c>; VH77e is
/// <see cref="LateLinesPostgresTests"/>.
/// </para>
/// </summary>
public sealed class LateLinesCoreTests
{
    private static readonly DateOnly June20 = D(2026, 6, 20);
    private static readonly DateOnly December = M(2026, 12);
    private static readonly DateOnly January = M(2027, 1);
    private static readonly DateOnly Legacy = TestVersionedReturnModule.LegacyFrom;

    private static InMemoryKernel Old() => OldKernel(VersionModules());

    private static PostSalesInvoice ForgottenSale() => SaleDated(CustomerC, Dec4, June20, Services(1m, 500.00m));

    private static PostStandaloneSalesCreditMemo ForgottenCredit() =>
        new(Id(), CustomerC, Dec4, "MA-77", [Services(1m, 100.00m)], DocumentDate: June20, OriginalInvoiceDate: D(2026, 6, 1));

    private static TaxPeriodDetail DecemberDetail(InMemoryKernel kernel) => Detail(kernel, Testv, December, D(2026, 12, 20));

    [Fact]
    public void Line_rows_carry_the_documents_posting_date()
    {
        // Decision 16: TaxReturnLine gains PostingDate, the document's own (for a credit memo or reversal, its own).
        var kernel = Old();

        var sale = Run(kernel, ForgottenSale());
        var credit = Run(kernel, ForgottenCredit());
        var reversal = Run(kernel, new ReverseSalesCreditMemo(Id(), Posted(credit).No, D(2026, 12, 10)));

        Assert.All(sale.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)), l => Assert.Equal((June20, (DateOnly?)Dec4), (l.TaxDate, l.PostingDate)));
        Assert.All(credit.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)), l => Assert.Equal((DateOnly?)Dec4, l.PostingDate));
        var reversed = reversal.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)).ToArray();
        Assert.NotEmpty(reversed);
        Assert.All(reversed, l => Assert.Equal((D(2026, 12, 10), (DateOnly?)D(2026, 12, 10)), (l.TaxDate, l.PostingDate)));
    }

    [Fact]
    public void VH77a_a_forgotten_sale_keeps_its_tax_point_is_in_no_box_and_the_posting_months_return_and_close_warn()
    {
        // [SCENARIO] VH77a (TESTV): sale to C dated 20 Jun 2026, posted 4 Dec 2026, 500.00 at 24 %.
        var kernel = Old();

        var posting = Run(kernel, ForgottenSale());

        var invoice = Posted(posting);
        Assert.All(OneEvent<SalesInvoicePosted>(posting).TaxLines, t => Assert.Equal((June20, 24m), (t.TaxDate, t.Rate)));
        Assert.DoesNotContain(posting.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>(), d => d.ReturnCode == Testv);

        var preview = DecemberDetail(kernel).Preview;
        var warning = Assert.Single(BeforeFirst(preview.Warnings, Testv));
        Assert.Equal("lines", warning.Field);
        Assert.Equal(BeforeFirstArgs(Testv, invoice.No, June20, Legacy), SortedArgs(warning));
        Assert.Equal((0.00m, 0.00m, 0.00m), (Box(preview.Return, "S"), Box(preview.Return, "S0"), Box(preview.Return, "X")));

        var close = Close(kernel, December);
        var onClose = Assert.Single(BeforeFirst(close, Testv));
        Assert.Equal(SortedArgs(warning), SortedArgs(onClose));
    }

    [Fact]
    public void VH77a_posting_a_forgotten_sale_simulates_to_the_same_events()
    {
        var kernel = Old();
        var command = ForgottenSale();

        var simulated = Simulate(kernel, command);
        var executed = Run(kernel, command);

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
    }

    [Fact]
    public void A_sale_posted_in_its_own_month_or_dated_after_the_first_period_raises_no_warning()
    {
        // Decision 16: only documents dated before the effective first period warn; a timely one is not in the index.
        var kernel = Old();
        Run(kernel, Sale(CustomerC, D(2026, 12, 2), Services(1m, 70.00m)));
        Run(kernel, SaleDated(CustomerC, Dec4, D(2026, 8, 20), Services(1m, 30.00m)));

        Assert.Empty(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Testv));
        var row = LateLines(kernel, December);
        Assert.NotNull(row);
        var line = Assert.Single(row.Lines);
        Assert.Equal((D(2026, 8, 20), 30.00m), (line.TaxDate, line.Base));
    }

    [Fact]
    public void VH77c_the_index_holds_facts_and_a_later_first_period_removes_the_warning_without_rewriting_anything()
    {
        // [SCENARIO] VH77c (TESTV).
        var kernel = Old();
        var invoice = Posted(Run(kernel, ForgottenSale()));

        var row = LateLines(kernel, December);
        Assert.NotNull(row);
        var line = Assert.Single(row.Lines);
        Assert.Equal(
            (TaxLateLineKinds.Sale, TaxDocumentKinds.SalesInvoice, invoice.No, June20, Dec4, 500.00m, 120.00m, (TaxDocumentRef?)null),
            (line.Kind, line.DocumentKind, line.DocumentNo, line.TaxDate, line.PostingDate, line.Base, line.Tax, line.Reverses));
        Assert.Equal(CustomerC.ToString("D"), line.Party!.Id);
        var indexBefore = Json(row);

        Run(kernel, SetFirst(Testv, M(2026, 1)));

        Assert.Empty(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Testv));
        Assert.Equal(indexBefore, Json(LateLines(kernel, December)));
        var june = Detail(kernel, Testv, M(2026, 6));
        Assert.Equal(500.00m, Box(june.Preview.Return, "S"));
        Assert.Contains(BoxValue(june.Preview.Return, "S").Sources, s => s.DocumentNo == invoice.No);
        Assert.Contains(Periods(kernel, Dec4), r => r.ReturnCode == Testv && r.Start == M(2026, 6) && r.Status == TaxPeriodStatus.Open && r.Overdue);
        Assert.Empty(BeforeFirst(Close(kernel, December), Testv));
    }

    [Fact]
    public void VH77c_the_posting_months_preview_reads_that_months_index_stream_and_no_other()
    {
        // [SCENARIO] VH77c (read set): December's preview reads late-lines 2026-12 and no other month's.
        var kernel = Old();
        Run(kernel, ForgottenSale());
        Run(kernel, SaleDated(CustomerC, D(2026, 11, 5), June20, Services(1m, 10.00m)));
        var store = new RecordingStateStore(kernel);
        var reader = new TaxReturnReader(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, store, kernel, kernel.Explainer()) { Today = D(2026, 12, 20) });

        var detail = Wait(reader.PeriodAsync(Testv, December, Ct));

        Assert.Single(BeforeFirst(detail.Preview.Warnings, Testv));
        var december = TaxReturnStreams.MonthKey(Company, December);
        var streams = store.Streams.Where(s => s.Category == TaxReturnStreams.LateLinesCategory).Select(s => s.Key).Distinct().ToArray();
        var lists = store.Lists.Where(l => l.Category == TaxReturnStreams.LateLinesCategory).Select(l => l.Prefix).Distinct().ToArray();
        Assert.True(streams.Length + lists.Length > 0, "December's preview must read the late-lines index.");
        Assert.All(streams, k => Assert.Equal(december, k));
        Assert.All(lists, p => Assert.StartsWith(december, p, StringComparison.Ordinal));
    }

    [Fact]
    public void VH77d_a_reversal_in_the_same_month_nets_the_credit_memo_out_and_counts_in_its_own_period()
    {
        // [SCENARIO] VH77d (a), TESTV: standalone credit memo dated 20 Jun 2026, posted 4 Dec 2026 (−100.00 / −24.00),
        // reversed on 10 Dec 2026.
        var kernel = Old();
        var credit = Posted(Run(kernel, ForgottenCredit()));

        var before = Assert.Single(LateLines(kernel, December)!.Lines);
        Assert.Equal((TaxLateLineKinds.Sale, credit.No, June20, -100.00m, -24.00m), (before.Kind, before.DocumentNo, before.TaxDate, before.Base, before.Tax));
        var beforeWarning = Assert.Single(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Testv));
        Assert.Equal(credit.No, beforeWarning.Args!["documentNo"]);

        var reversal = Run(kernel, new ReverseSalesCreditMemo(Id(), credit.No, D(2026, 12, 10)));
        var reversalDoc = TaxReturnLines.DocumentOf(OneEvent<SalesCreditMemoReversed>(reversal))!;

        var lines = LateLines(kernel, December)!.Lines;
        Assert.Equal(2, lines.Count);
        var reversed = Assert.Single(lines, l => l.Reverses is not null);
        Assert.Equal(
            (reversalDoc.Kind, reversalDoc.No, credit, June20, D(2026, 12, 10), 100.00m, 24.00m),
            (reversed.DocumentKind, reversed.DocumentNo, reversed.Reverses!, reversed.TaxDate, reversed.PostingDate, reversed.Base, reversed.Tax));
        Assert.Equal(0.00m, lines.Sum(l => l.Base));
        var preview = DecemberDetail(kernel).Preview;
        Assert.Empty(BeforeFirst(preview.Warnings, Testv));
        Assert.Equal(100.00m, Box(preview.Return, "S0"));
    }

    [Fact]
    public void VH77d_a_reversal_in_a_later_month_warns_there_naming_the_reversal_and_the_original_month_keeps_its_warning()
    {
        // [SCENARIO] VH77d (b), TESTV: reversed on 5 Jan 2027 instead.
        var kernel = Old();
        var credit = Posted(Run(kernel, ForgottenCredit()));
        var decemberIndex = Json(LateLines(kernel, December));

        var reversal = Run(kernel, new ReverseSalesCreditMemo(Id(), credit.No, D(2027, 1, 5)));
        var reversalDoc = TaxReturnLines.DocumentOf(OneEvent<SalesCreditMemoReversed>(reversal))!;

        Assert.Equal(decemberIndex, Json(LateLines(kernel, December)));
        Assert.Equal(credit.No, Assert.Single(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Testv)).Args!["documentNo"]);

        var row = Assert.Single(LateLines(kernel, January)!.Lines);
        Assert.Equal((reversalDoc.No, credit, June20, 100.00m, 24.00m), (row.DocumentNo, row.Reverses!, row.TaxDate, row.Base, row.Tax));
        var january = Detail(kernel, Testv, January, D(2027, 1, 20)).Preview;
        var warning = Assert.Single(BeforeFirst(january.Warnings, Testv));
        Assert.Equal(
            BeforeFirstArgs(Testv, reversalDoc.No, June20, Legacy, reverses: credit.No),
            SortedArgs(warning));
        Assert.Equal(100.00m, Box(january.Return, "S0"));
    }

    [Fact]
    public void The_index_replays_to_the_same_rows()
    {
        // Decision 16: built by the synchronous projection from the posted events, so replay rebuilds it.
        var kernel = Old();
        Run(kernel, ForgottenSale());
        var credit = Posted(Run(kernel, ForgottenCredit()));
        Run(kernel, new ReverseSalesCreditMemo(Id(), credit.No, D(2027, 1, 5)));

        var replayed = kernel.Replay();

        Assert.Equal(Json(LateLines(kernel, December)), Json(LateLines(replayed, December)));
        Assert.Equal(Json(LateLines(kernel, January)), Json(LateLines(replayed, January)));
        Assert.NotNull(LateLines(replayed, January));
    }
}
