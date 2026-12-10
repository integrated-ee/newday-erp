using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md §9 with the Estonian returns: Old OÜ (created before this change, fiscal
/// years from 2024, sales to C and EU sales to N on the 10th of every month January 2024 – November 2026, KMD and VD
/// filed by hand for July 2025 – October 2026; today 4 Dec 2026) keeps the legacy first period 2025-07-01; a person
/// may move it; new companies record theirs on <c>company.create</c>; lines dated before the first period are moved
/// (purchases) or warned (sales, reverse charge) through the posting-month index.
/// <para>
/// Scenarios covered here: VH70, VH71, VH72, VH73, VH74, VH75, VH75a, VH76 (without the generator: the setup steps it
/// runs), VH77, VH77a, VH77b, VH77c, VH77d, VH78, VH79, VH80. Deferred: VH76's generator run and V4 (#406). VH77e is in
/// <c>History/LateLinesPostgresTests</c> (core).
/// </para>
/// </summary>
public sealed class EstonianFirstPeriodTests
{
    private static readonly DateOnly Legacy = M(2025, 7);
    private static readonly DateOnly June20 = D(2025, 6, 20);
    private static readonly DateOnly December = M(2026, 12);
    private static readonly DateOnly January = M(2027, 1);

    private static string[] KmdRows(InMemoryKernel kernel) => [.. RowsOf(Periods(kernel, Dec4), Kmd).Order(StringComparer.Ordinal)];

    private static string[] VdRows(InMemoryKernel kernel) => [.. RowsOf(Periods(kernel, Dec4), Vd).Order(StringComparer.Ordinal)];

    /// <summary>VH70's KMD list: 2026-12 (current), 2026-11 open, 2025-07 … 2026-10 filed.</summary>
    private static string[] Vh70Rows() =>
    [
        .. new[]
        {
            MonthRow(Kmd, M(2026, 12), TaxPeriodStatus.Open, overdue: false, ended: false),
            MonthRow(Kmd, M(2026, 11), TaxPeriodStatus.Open, overdue: false, ended: true),
        }
        .Concat(Months(M(2025, 7), M(2026, 10)).Select(m => MonthRow(Kmd, m, TaxPeriodStatus.Filed, overdue: false, ended: true)))
        .Order(StringComparer.Ordinal),
    ];

    private static string[] Vh72Rows() =>
    [
        .. Vh70Rows().Concat(Months(M(2024, 1), M(2025, 6)).Select(m => MonthRow(Kmd, m, TaxPeriodStatus.Open, overdue: true, ended: true))).Order(StringComparer.Ordinal),
    ];

    private static TaxPeriodDetail DecemberDetail(InMemoryKernel kernel) => Detail(kernel, Kmd, December, D(2026, 12, 20));

    // ---------------------------------------------------------------- VH70–VH74, VH78–VH80

    [Fact]
    public void VH70_Old_OU_keeps_its_list_its_home_figure_and_its_close_and_the_record_says_legacy()
    {
        // [SCENARIO] VH70.
        var kernel = OldWithHistory();

        Assert.Equal(Vh70Rows(), KmdRows(kernel));
        var home = Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct))!;
        Assert.Equal((Kmd, M(2026, 11), false), (home.ReturnCode, home.Start, home.Overdue));
        Assert.Empty(NotFiled(Close(kernel, M(2024, 12))));
        var record = StartRecord(kernel, Kmd)!;
        Assert.Equal((Legacy, TaxReturnStartSources.Legacy), (record.FirstPeriod, record.Source));
        Assert.Empty(record.Changes);
    }

    [Fact]
    public void VH71_a_person_files_KMD_December_2024_as_KMD4_and_only_that_row_is_added()
    {
        // [SCENARIO] VH71.
        var kernel = OldWithHistory();
        var vdBefore = VdRows(kernel);

        var filed = Filed(Run(kernel, File(Kmd, M(2024, 12), TaxFilingChannels.Manual)));

        Assert.Equal("KMD4", System.Xml.Linq.XDocument.Parse(filed.File.Content).Root!.Element("version")!.Value);
        Assert.Equal(
            [.. Vh70Rows().Append(MonthRow(Kmd, M(2024, 12), TaxPeriodStatus.Filed, overdue: false, ended: true)).Order(StringComparer.Ordinal)],
            KmdRows(kernel));
        Assert.Equal(vdBefore, VdRows(kernel));
    }

    [Fact]
    public void VH72_setting_KMD_from_January_2024_opens_the_earlier_periods_and_leaves_VD_alone()
    {
        // [SCENARIO] VH72.
        var kernel = OldWithHistory();
        var vdBefore = VdRows(kernel);

        var result = Run(kernel, SetFirst(Kmd, M(2024, 1)));

        var set = Assert.Single(FirstPeriodSets(result));
        Assert.Equal(
            (StartStream(Company, Kmd), Json(new TaxFirstPeriodSet(Kmd, M(2024, 1), Legacy, TaxFirstPeriodSources.Person))),
            (set.Stream, Json(set.Event)));
        Assert.Equal(Vh72Rows(), KmdRows(kernel));
        var home = Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct))!;
        Assert.Equal((Kmd, M(2024, 1), true), (home.ReturnCode, home.Start, home.Overdue));
        Assert.Equal([(Kmd, "2024-12-01")], NotFiled(Close(kernel, M(2024, 12))));
        var record = StartRecord(kernel, Kmd)!;
        Assert.Equal((M(2024, 1), TaxReturnStartSources.Recorded), (record.FirstPeriod, record.Source));
        Assert.Equal(Json(new[] { new TaxReturnStartChange(M(2024, 1), Legacy, TaxFirstPeriodSources.Person) }), Json(record.Changes));
        Assert.Equal(vdBefore, VdRows(kernel));
        Assert.Equal((Legacy, TaxReturnStartSources.Legacy), (StartRecord(kernel, Vd)!.FirstPeriod, StartRecord(kernel, Vd)!.Source));
    }

    [Fact]
    public void VH73_the_compensating_change_restores_VH70_and_repeating_it_emits_nothing()
    {
        // [SCENARIO] VH73.
        var kernel = OldWithHistory();
        Run(kernel, SetFirst(Kmd, M(2024, 1)));

        var back = Run(kernel, SetFirst(Kmd, Legacy));
        var again = Run(kernel, SetFirst(Kmd, Legacy));

        Assert.Equal(Json(new TaxFirstPeriodSet(Kmd, Legacy, M(2024, 1), TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(back)).Event));
        Assert.Empty(again.Events);
        Assert.Equal(Vh70Rows(), KmdRows(kernel));
        Assert.Equal((Kmd, M(2026, 11)), (Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct))!.ReturnCode, Wait(ReaderAt(kernel, Dec4).PeriodToFileAsync(Dec4, Ct))!.Start));
        Assert.Empty(NotFiled(Close(kernel, M(2024, 12))));
        Assert.Equal(
            Json(new[] { new TaxReturnStartChange(M(2024, 1), Legacy, TaxFirstPeriodSources.Person), new TaxReturnStartChange(Legacy, M(2024, 1), TaxFirstPeriodSources.Person) }),
            Json(StartRecord(kernel, Kmd)!.Changes));
    }

    [Theory]
    [InlineData("NOPE", "2024-01-01", "vat.return-unknown", "returnCode")]
    [InlineData(Kmd, "2024-01-15", "vat.period-start-invalid", "firstPeriod")]
    [InlineData(Kmd, "2023-12-01", "vat.period-before-definition", "firstPeriod")]
    public void VH74_refusals_write_nothing(string code, string date, string error, string field)
    {
        // [SCENARIO] VH74.
        var kernel = OldKernel();
        var before = Snapshot(kernel);

        var result = Try(kernel, SetFirst(code, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal((error, field), (Assert.Single(result.Errors).Code, result.Errors[0].Field));
        Assert.False(result.Committed);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void VH78_a_persons_simulation_returns_VH72s_event_and_writes_nothing()
    {
        // [SCENARIO] VH78.
        var kernel = OldWithHistory();

        var simulated = Simulate(kernel, SetFirst(Kmd, M(2024, 1)));

        Assert.Equal(Json(new TaxFirstPeriodSet(Kmd, M(2024, 1), Legacy, TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(simulated)).Event));
        Assert.Equal(Vh70Rows(), KmdRows(kernel));
    }

    [Fact]
    public async Task VH79_an_agent_cannot_set_the_first_period_but_can_read_what_a_change_would_do()
    {
        // [SCENARIO] VH79.
        var kernel = OldWithHistory();
        var before = Snapshot(kernel);

        var executed = Try(kernel, SetFirst(Kmd, M(2024, 1)), TestContexts.AgentForUser);
        var simulated = kernel.Simulate(TestContexts.AgentForUser, CommandPlan.Of(SetFirst(Kmd, M(2024, 1))));
        var reader = ReaderAt(kernel, Dec4);
        var earlier = await reader.FirstPeriodChangeAsync(Kmd, M(2024, 1), Ct);
        var later = await reader.FirstPeriodChangeAsync(Kmd, December, Ct);

        foreach (var result in new[] { executed, simulated })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.PersonRequired, "file-by-person"), (error.Code, error.Rule));
            Assert.Empty(result.Events);
        }

        Assert.Equal(
            Json(new TaxFirstPeriodChange(Kmd, Legacy, TaxReturnStartSources.Legacy, M(2024, 1), [], Months(M(2024, 1), M(2025, 6)))),
            Json(earlier));
        Assert.Equal(Json(new TaxFirstPeriodChange(Kmd, Legacy, TaxReturnStartSources.Legacy, December, [M(2026, 11)], [])), Json(later));
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void VH80_moving_the_first_period_past_periods_warns_which_it_hides_but_not_one_with_its_own_filing()
    {
        // [SCENARIO] VH80.
        var kernel = OldWithHistory();
        Run(kernel, SetFirst(Kmd, M(2024, 1)));
        Run(kernel, File(Kmd, M(2024, 12)));
        var command = SetFirst(Kmd, Legacy);

        var simulated = Simulate(kernel, command);
        var result = Run(kernel, command);

        var hidden = Months(M(2024, 1), M(2024, 11)).Concat(Months(M(2025, 1), M(2025, 6))).ToArray();
        foreach (var r in new[] { simulated, result })
        {
            var warning = OneWarning(r.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods);
            Assert.Equal(("firstPeriod", Kmd), (warning.Field, warning.Args!["returnCode"]));
            Assert.Equal(hidden, DatesIn(warning.Args["periods"]));
            Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All)); // command-warnings.md section 8
        }

        Assert.Equal(
            [.. Vh70Rows().Append(MonthRow(Kmd, M(2024, 12), TaxPeriodStatus.Filed, overdue: false, ended: true)).Order(StringComparer.Ordinal)],
            KmdRows(kernel));
    }

    // ---------------------------------------------------------------- VH75, VH75a, VH76

    [Fact]
    public void VH75_company_create_records_KMD_and_VD_from_the_later_of_2024_and_the_first_fiscal_year_and_none_in_LV()
    {
        // [SCENARIO] VH75.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TaxReturnTestData.Modules()));
        var demo = new CompanyId(Guid.NewGuid());
        var march = new CompanyId(Guid.NewGuid());
        var latvian = new CompanyId(Guid.NewGuid());

        var demoResult = Run(kernel, new CreateCompany(Id(), demo.Value, "Demo OÜ", "12345678", "EUR", "EE", D(2023, 1, 1)), TestContexts.Default with { Company = demo });
        var marchResult = Run(kernel, new CreateCompany(Id(), march.Value, "March OÜ", "12345670", "EUR", "EE", D(2025, 3, 1)), TestContexts.Default with { Company = march });
        var lvResult = Run(kernel, new CreateCompany(Id(), latvian.Value, "Riga SIA", null, "EUR", "LV", D(2023, 1, 1)), TestContexts.Default with { Company = latvian });

        Assert.Contains(demoResult.Events, e => e.Event is CompanyCreated);
        Assert.Equal(
            Json(new[]
            {
                (StartStream(demo, Kmd).ToString(), new TaxFirstPeriodSet(Kmd, M(2024, 1), null, TaxFirstPeriodSources.CompanyCreated)),
                (StartStream(demo, Vd).ToString(), new TaxFirstPeriodSet(Vd, M(2024, 1), null, TaxFirstPeriodSources.CompanyCreated)),
            }.OrderBy(p => p.Item1, StringComparer.Ordinal)),
            Json(FirstPeriodSets(demoResult).Select(s => (s.Stream.ToString(), s.Event)).OrderBy(p => p.Item1, StringComparer.Ordinal)));
        Assert.Equal(
            [(Kmd, M(2025, 3)), (Vd, M(2025, 3))],
            FirstPeriodSets(marchResult).Select(s => (s.Event.ReturnCode, s.Event.FirstPeriod)).OrderBy(p => p.ReturnCode, StringComparer.Ordinal));
        Assert.Empty(FirstPeriodSets(lvResult));
    }

    [Fact]
    public void VH75a_company_create_writes_the_new_companys_streams_in_its_own_or_a_tenant_wide_context()
    {
        // [SCENARIO] VH75a: B in its own context, C in a context with no company (A's context is refused by Finance with
        // company.context-mismatch, an access guard).
        var kernel = OldWithHistory();
        var aBefore = (Json(StartRecord(kernel, Kmd)), Json(StartRecord(kernel, Vd)));
        var b = new CompanyId(Guid.NewGuid());
        var c = new CompanyId(Guid.NewGuid());

        var inB = Run(kernel, new CreateCompany(Id(), b.Value, "B OÜ", "12345671", "EUR", "EE", D(2026, 1, 1)), TestContexts.Default with { Company = b });
        var inNone = Run(kernel, new CreateCompany(Id(), c.Value, "C OÜ", "12345672", "EUR", "EE", D(2026, 1, 1)), TestContexts.Default with { Company = new CompanyId(Guid.Empty) });

        Assert.Equal([StartStream(b, Kmd), StartStream(b, Vd)], FirstPeriodSets(inB).Select(s => s.Stream).OrderBy(s => s.Key, StringComparer.Ordinal));
        Assert.Equal([StartStream(c, Kmd), StartStream(c, Vd)], FirstPeriodSets(inNone).Select(s => s.Stream).OrderBy(s => s.Key, StringComparer.Ordinal));
        Assert.DoesNotContain(inB.Events.Concat(inNone.Events), e => e.Stream.Key.StartsWith(Company.Value.ToString("D"), StringComparison.Ordinal));
        Assert.Equal(aBefore, (Json(StartRecord(kernel, Kmd)), Json(StartRecord(kernel, Vd))));
    }

    [Fact]
    public void VH76_setup_moves_a_new_companys_first_period_to_December_2024_and_the_hidden_months_close_quietly()
    {
        // [SCENARIO] VH76, the setup steps the generator runs (the generator itself is #406): a company with fiscal years
        // from 2024 records 2024-01-01; the Owner sets KMD and VD to 2024-12-01.
        var kernel = DemoKernel();
        Assert.Equal((M(2024, 1), TaxReturnStartSources.Recorded), (StartRecord(kernel, Kmd)!.FirstPeriod, StartRecord(kernel, Kmd)!.Source));

        foreach (var code in new[] { Kmd, Vd })
        {
            var result = Run(kernel, SetFirst(code, M(2024, 12)));
            Assert.Equal(Json(new TaxFirstPeriodSet(code, M(2024, 12), M(2024, 1), TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(result)).Event));
            if (code == Kmd)
            {
                var warning = OneWarning(result.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods);
                Assert.Equal(Months(M(2024, 1), M(2024, 11)), DatesIn(warning.Args!["periods"]));
            }
            else
            {
                // Review ruling: VD has no nil returns, so its empty months were never due and are not hidden.
                Assert.DoesNotContain(result.Warnings, w => w.Code == TaxReturnErrors.FirstPeriodHidesPeriods);
            }
        }

        foreach (var month in Months(M(2024, 1), M(2024, 11)))
        {
            Assert.Empty(NotFiled(Close(kernel, month)));
        }

        PostSi(kernel, 121, Sale(CustomerC, D(2024, 12, 10), Services(1m, 1200.00m)));
        var december = Assert.Single(Periods(kernel, D(2025, 1, 10)), r => r.ReturnCode == Kmd && r.Start == M(2024, 12));
        Assert.Equal((DateOnly?)D(2025, 1, 20), december.DueDate);
        Assert.Equal("KMD4", System.Xml.Linq.XDocument.Parse(Filed(Run(kernel, File(Kmd, M(2024, 12)))).File.Content).Root!.Element("version")!.Value);
        Close(kernel, M(2024, 12));
    }

    // ---------------------------------------------------------------- VH77, VH77a–VH77d

    [Fact]
    public void VH77_a_forgotten_purchase_dated_before_the_first_period_moves_to_December_2026()
    {
        // [SCENARIO] VH77.
        var kernel = OldWithHistory();
        var keysBefore = Keys(Periods(kernel, Dec4), Kmd, Vd);

        var posting = Run(kernel, Purchase(VendorV, "A-3001", D(2025, 6, 15), Dec4, Bought(1m, 1000.00m)));

        var tax = Assert.Single(OneEvent<PurchaseInvoicePosted>(posting).TaxLines);
        Assert.Equal((22m, 1000.00m, 220.00m, Dec4), (tax.Rate, tax.BaseAccounting, tax.AmountAccounting, tax.TaxDate));
        Assert.DoesNotContain(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        var preview = DecemberDetail(kernel).Preview;
        Assert.Equal(220.00m, Box(preview.Return, "5"));
        var row = Assert.Single(Annex(preview.Return, KmdReturn.PurchasesAnnex).Rows);
        Assert.Equal(("A-3001", D(2025, 6, 15), 1220.00m, 220.00m), (row.ListedNo, row.DocumentDate, row.DocumentTotal, row.Tax));
        Assert.Empty(BeforeFirst(preview.Warnings, Kmd));
        Assert.Equal(keysBefore, Keys(Periods(kernel, Dec4), Kmd, Vd));
        Assert.Null(LateLines(kernel, December));
    }

    [Fact]
    public void VH77a_a_forgotten_sale_keeps_its_tax_point_and_is_warned_in_December_and_on_close()
    {
        // [SCENARIO] VH77a.
        var kernel = OldWithHistory();

        var posting = Run(kernel, SaleDated(CustomerC, Dec4, June20, Services(1m, 500.00m)));
        var invoice = Posted(posting);

        var tax = Assert.Single(OneEvent<SalesInvoicePosted>(posting).TaxLines);
        Assert.Equal((22m, June20), (tax.Rate, tax.TaxDate));
        Assert.DoesNotContain(posting.Events, e => e.Event is TaxReturnAmendmentDue);
        var preview = DecemberDetail(kernel).Preview;
        var warning = Assert.Single(BeforeFirst(preview.Warnings, Kmd));
        Assert.Equal("lines", warning.Field);
        Assert.Equal(BeforeFirstArgs(Kmd, invoice.No, June20, Legacy), SortedArgs(warning));
        Assert.All(preview.Return.Boxes, b => Assert.Equal(0.00m, b.Amount));
        Assert.Equal(invoice.No, Assert.Single(BeforeFirst(Close(kernel, December), Kmd)).Args!["documentNo"]);
    }

    [Fact]
    public void VH77b_a_forgotten_reverse_charge_keeps_its_tax_point_and_is_warned_the_same_way()
    {
        // [SCENARIO] VH77b.
        var kernel = OldWithHistory();

        var posting = Run(kernel, Purchase(VendorW, "IE-95", June20, Dec4, Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")));
        var purchase = Posted(posting);

        var tax = Assert.Single(OneEvent<PurchaseInvoicePosted>(posting).TaxLines);
        Assert.Equal((TaxTreatment.ReverseCharge, June20), (tax.Treatment, tax.TaxDate));
        var preview = DecemberDetail(kernel).Preview;
        Assert.Equal(BeforeFirstArgs(Kmd, purchase.No, June20, Legacy), SortedArgs(Assert.Single(BeforeFirst(preview.Warnings, Kmd))));
        Assert.All(preview.Return.Boxes, b => Assert.Equal(0.00m, b.Amount));
    }

    [Fact]
    public void VH77c_the_index_holds_the_sale_and_the_reverse_charge_only_and_moving_the_first_period_rewrites_nothing()
    {
        // [SCENARIO] VH77c.
        var kernel = OldWithHistory();
        var sale = Posted(Run(kernel, SaleDated(CustomerC, Dec4, June20, Services(1m, 500.00m))));
        var rc = Posted(Run(kernel, Purchase(VendorW, "IE-95", June20, Dec4, Bought(1m, 100.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting"))));
        Run(kernel, Purchase(VendorV, "A-3001", D(2025, 6, 15), Dec4, Bought(1m, 1000.00m)));

        var index = LateLines(kernel, December)!;
        Assert.Equal(
            [(TaxLateLineKinds.Sale, sale.No, June20, 500.00m, 110.00m), (TaxLateLineKinds.ReverseCharge, rc.No, June20, 100.00m, 22.00m)],
            index.Lines.Select(l => (l.Kind, l.DocumentNo, l.TaxDate, l.Base, l.Tax)).OrderBy(l => l.Kind, StringComparer.Ordinal).Reverse());
        var indexJson = Json(index);

        Run(kernel, SetFirst(Kmd, M(2025, 1)));

        Assert.Empty(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Kmd));
        Assert.Equal(indexJson, Json(LateLines(kernel, December)));
        var june = Detail(kernel, Kmd, M(2025, 6));
        Assert.Contains(Periods(kernel, Dec4), r => r.ReturnCode == Kmd && r.Start == M(2025, 6) && r.Status == TaxPeriodStatus.Open && r.Overdue);
        Assert.Equal(500.00m + 100.00m + 100.00m, Box(june.Preview.Return, "1"));
        Assert.Empty(june.LateDocuments);
        Assert.Empty(BeforeFirst(Close(kernel, December), Kmd));
    }

    private static PostStandaloneSalesCreditMemo Scm9() =>
        new(Id(), CustomerC, Dec4, "SCM-9", [Services(1m, 100.00m, EstonianTaxCategories.Standard)], DocumentDate: June20);

    [Fact]
    public void VH77d_a_reversal_in_December_nets_the_credit_memo_out_and_counts_in_Decembers_boxes()
    {
        // [SCENARIO] VH77d (a).
        var kernel = OldWithHistory();
        var credit = Posted(Run(kernel, Scm9()));
        var before = Assert.Single(LateLines(kernel, December)!.Lines);
        Assert.Equal((TaxLateLineKinds.Sale, June20, -100.00m, -22.00m), (before.Kind, before.TaxDate, before.Base, before.Tax));
        Assert.Equal(credit.No, Assert.Single(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Kmd)).Args!["documentNo"]);

        Run(kernel, new ReverseSalesCreditMemo(Id(), credit.No, D(2026, 12, 10)));

        var lines = LateLines(kernel, December)!.Lines;
        var reversal = Assert.Single(lines, l => l.Reverses is not null);
        Assert.Equal((credit, 100.00m, 22.00m), (reversal.Reverses!, reversal.Base, reversal.Tax));
        var preview = DecemberDetail(kernel).Preview;
        Assert.Empty(BeforeFirst(preview.Warnings, Kmd));
        Assert.Equal((100.00m, 22.00m), (Box(preview.Return, "1^2"), Box(preview.Return, "4")));
    }

    [Fact]
    public void VH77d_a_reversal_in_January_warns_in_January_naming_SCM9_and_December_keeps_its_warning()
    {
        // [SCENARIO] VH77d (b).
        var kernel = OldWithHistory();
        var credit = Posted(Run(kernel, Scm9()));
        var decemberIndex = Json(LateLines(kernel, December));

        var reversed = Run(kernel, new ReverseSalesCreditMemo(Id(), credit.No, D(2027, 1, 5)));
        var reversalNo = TaxReturnLines.DocumentOf(OneEvent<SalesCreditMemoReversed>(reversed))!.No;

        Assert.Equal(decemberIndex, Json(LateLines(kernel, December)));
        Assert.Equal(credit.No, Assert.Single(BeforeFirst(DecemberDetail(kernel).Preview.Warnings, Kmd)).Args!["documentNo"]);
        var row = Assert.Single(LateLines(kernel, January)!.Lines);
        Assert.Equal((reversalNo, credit, 100.00m), (row.DocumentNo, row.Reverses!, row.Base));
        var january = Detail(kernel, Kmd, January, D(2027, 1, 20)).Preview;
        Assert.Equal(BeforeFirstArgs(Kmd, reversalNo, June20, Legacy, reverses: credit.No), SortedArgs(Assert.Single(BeforeFirst(january.Warnings, Kmd))));
        Assert.Equal(100.00m, Box(january.Return, "1^2"));
    }
}
