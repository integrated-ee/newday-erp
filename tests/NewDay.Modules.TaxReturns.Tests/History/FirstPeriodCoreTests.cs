using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md §9 (decisions 13, 14, 17), core, with TESTV: the TESTV versions of VH70–VH80
/// ("The TESTV versions of VH1–VH9 repeat VH70–VH72 in the core tests, with the test module's legacy answer").
/// <para>
/// The old company (created before this change) has no <c>vat.first-period-set</c>; the test module answers the legacy
/// first period of TESTV with 2026-07-01. It has a 24 % sale to C on the 10th of every month January–November 2026 and
/// TESTV filed by hand for July–October 2026. Today is 4 Dec 2026.
/// </para>
/// <para>
/// Scenarios covered here (TESTV versions): VH70, VH71, VH72, VH73, VH74, VH75, VH75a, VH78, VH79, VH80, plus the
/// contract, the person-only guard on simulate, the idempotent set and the "never earlier than the return's first
/// period" floor. The EE versions are in <c>Estonia/History/EstonianFirstPeriodTests</c>.
/// </para>
/// </summary>
public sealed class FirstPeriodCoreTests
{
    private static readonly DateOnly Legacy = TestVersionedReturnModule.LegacyFrom;

    private static readonly DateOnly First = TestVersionedReturnModule.V1From;

    /// <summary>The old company with the TESTV history of the class summary.</summary>
    private static InMemoryKernel Old(bool legacy = true, params IModule[] more)
    {
        var kernel = OldKernel([.. VersionModules(legacy: legacy), .. more]);
        foreach (var month in Months(M(2026, 1), M(2026, 11)))
        {
            Run(kernel, Sale(CustomerC, month.AddDays(9), Services(1m, 100.00m)));
        }

        foreach (var month in Months(M(2026, 7), M(2026, 10)))
        {
            Run(kernel, File(Testv, month));
        }

        return kernel;
    }

    private static string[] TestvRows(InMemoryKernel kernel) => [.. RowsOf(Periods(kernel, Dec4), Testv).Order(StringComparer.Ordinal)];

    /// <summary>VH70's TESTV list: 2026-12 (current) back to 2026-07 only.</summary>
    private static string[] Vh70Rows() =>
    [
        .. new[]
        {
            MonthRow(Testv, M(2026, 12), TaxPeriodStatus.Open, overdue: false, ended: false),
            MonthRow(Testv, M(2026, 11), TaxPeriodStatus.Open, overdue: false, ended: true),
            MonthRow(Testv, M(2026, 10), TaxPeriodStatus.Filed, overdue: false, ended: true),
            MonthRow(Testv, M(2026, 9), TaxPeriodStatus.Filed, overdue: false, ended: true),
            MonthRow(Testv, M(2026, 8), TaxPeriodStatus.Filed, overdue: false, ended: true),
            MonthRow(Testv, M(2026, 7), TaxPeriodStatus.Filed, overdue: false, ended: true),
        }.Order(StringComparer.Ordinal),
    ];

    private static string[] Vh72Rows() =>
    [
        .. Vh70Rows().Concat(Months(M(2026, 1), M(2026, 6)).Select(m => MonthRow(Testv, m, TaxPeriodStatus.Open, overdue: true, ended: true))).Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void VH70_an_old_company_keeps_its_legacy_first_period_its_list_and_its_close()
    {
        // [SCENARIO] VH70 (TESTV): nothing before the legacy first period is listed or warned on close.
        var kernel = Old();

        Assert.Equal(Vh70Rows(), TestvRows(kernel));
        Assert.DoesNotContain(NotFiled(Close(kernel, M(2026, 6))), w => w.Code == Testv);
        var record = StartRecord(kernel, Testv);
        Assert.NotNull(record);
        Assert.Equal((Testv, Testv, Legacy, TaxReturnStartSources.Legacy), (record.Id, record.ReturnCode, record.FirstPeriod, record.Source));
        Assert.Empty(record.Changes);
    }

    [Fact]
    public void VH70_without_a_legacy_answer_the_old_companys_first_period_is_the_returns_first_period()
    {
        // Decision 13: with no recorded value and no legacy answer, the return's first period.
        var kernel = Old(legacy: false);

        var record = StartRecord(kernel, Testv)!;

        Assert.Equal((First, TaxReturnStartSources.Definition), (record.FirstPeriod, record.Source));
        Assert.Equal(Vh72Rows(), TestvRows(kernel));
    }

    [Fact]
    public void VH70_a_legacy_answer_before_the_returns_first_period_is_raised_to_it()
    {
        // Decision 13: never earlier than the return's first period.
        var kernel = Old(legacy: false, new EarlyLegacyModule());

        Assert.Equal(First, StartRecord(kernel, Testv)!.FirstPeriod);
        Assert.Equal(Vh72Rows(), TestvRows(kernel));
    }

    [Fact]
    public void VH71_a_person_may_still_file_a_period_before_the_first_period_and_only_that_row_is_added()
    {
        // [SCENARIO] VH71 (TESTV).
        var kernel = Old();

        var filed = Filed(Run(kernel, File(Testv, M(2026, 3))));

        Assert.Equal(["S", "X"], filed.Return.Boxes.Select(b => b.Code));
        Assert.Equal(100.00m, Box(filed.Return, "S"));
        Assert.Equal(
            [.. Vh70Rows().Append(MonthRow(Testv, M(2026, 3), TaxPeriodStatus.Filed, overdue: false, ended: true)).Order(StringComparer.Ordinal)],
            TestvRows(kernel));
        Assert.Equal((Legacy, TaxReturnStartSources.Legacy), (StartRecord(kernel, Testv)!.FirstPeriod, StartRecord(kernel, Testv)!.Source));
    }

    [Fact]
    public void VH72_setting_an_earlier_first_period_records_it_and_makes_the_months_due()
    {
        // [SCENARIO] VH72 (TESTV).
        var kernel = Old();

        var result = Run(kernel, SetFirst(Testv, First));

        var set = Assert.Single(FirstPeriodSets(result));
        Assert.Equal(StartStream(Company, Testv), set.Stream);
        Assert.Equal(Json(new TaxFirstPeriodSet(Testv, First, Legacy, TaxFirstPeriodSources.Person)), Json(set.Event));
        Assert.Empty(result.Warnings);
        Assert.Equal(Vh72Rows(), TestvRows(kernel));
        Assert.Equal([(Testv, "2026-06-01")], NotFiled(Close(kernel, M(2026, 6))).Where(w => w.Code == Testv));
        var record = StartRecord(kernel, Testv)!;
        Assert.Equal((First, TaxReturnStartSources.Recorded), (record.FirstPeriod, record.Source));
        Assert.Equal(Json(new[] { new TaxReturnStartChange(First, Legacy, TaxFirstPeriodSources.Person) }), Json(record.Changes));
    }

    [Fact]
    public void VH73_the_compensating_change_restores_VH70_warns_about_the_hidden_periods_and_a_repeat_emits_nothing()
    {
        // [SCENARIO] VH73 (TESTV).
        var kernel = Old();
        Run(kernel, SetFirst(Testv, First));

        var back = Run(kernel, SetFirst(Testv, Legacy));
        var again = Try(kernel, SetFirst(Testv, Legacy));

        Assert.Equal(Json(new TaxFirstPeriodSet(Testv, Legacy, First, TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(back)).Event));
        var hides = OneWarning(back.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods);
        Assert.Equal("firstPeriod", hides.Field);
        Assert.Equal(["periods", "returnCode"], hides.Args!.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Testv, hides.Args["returnCode"]);
        Assert.Equal(Months(M(2026, 1), M(2026, 6)), DatesIn(hides.Args["periods"]));
        Assert.Equal(Vh70Rows(), TestvRows(kernel));
        Assert.Equal(
            Json(new[] { new TaxReturnStartChange(First, Legacy, TaxFirstPeriodSources.Person), new TaxReturnStartChange(Legacy, First, TaxFirstPeriodSources.Person) }),
            Json(StartRecord(kernel, Testv)!.Changes));

        Assert.True(again.Succeeded, Json(again.Errors));
        Assert.Empty(again.Events);
    }

    [Fact]
    public void Setting_the_legacy_value_of_an_old_company_emits_nothing()
    {
        // Decision 13: setting the effective value again emits nothing, whatever its source.
        var kernel = Old();
        var before = Snapshot(kernel);

        var result = Try(kernel, SetFirst(Testv, Legacy));

        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Empty(result.Events);
        Assert.Equal(before.States, Snapshot(kernel).States);
    }

    [Theory]
    [InlineData("NOPE", "2026-01-01", "vat.return-unknown", "returnCode")]
    [InlineData(Testv, "2026-01-15", "vat.period-start-invalid", "firstPeriod")]
    [InlineData(Testv, "2025-12-01", "vat.period-before-definition", "firstPeriod")]
    public void VH74_an_unknown_return_or_a_date_that_starts_no_period_of_it_is_refused_and_nothing_is_written(string code, string date, string error, string field)
    {
        // [SCENARIO] VH74 (TESTV).
        var kernel = Old();
        var before = Snapshot(kernel);

        var refused = Try(kernel, SetFirst(code, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));
        var simulated = Simulate(kernel, SetFirst(code, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));

        Assert.Equal((error, field), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));
        Assert.Equal((error, field), (Assert.Single(simulated.Errors).Code, simulated.Errors[0].Field));
        Assert.False(refused.Committed);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void VH79_only_a_person_sets_the_first_period_in_execute_and_in_simulate(ActorKind kind)
    {
        // [SCENARIO] VH79 (TESTV) / decision 17: the guard runs in simulate and execute alike.
        var kernel = Old();
        var before = Snapshot(kernel);
        var context = kind == ActorKind.Agent ? TestContexts.AgentForUser : As(kind);

        var executed = Try(kernel, SetFirst(Testv, First), context);
        var simulated = kernel.Simulate(context, CommandPlan.Of(SetFirst(Testv, First)));

        foreach (var result in new[] { executed, simulated })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.PersonRequired, "file-by-person"), (error.Code, error.Rule));
            Assert.Empty(result.Events);
        }

        Assert.False(executed.Committed);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public async Task VH79_the_change_read_shows_what_would_become_due_and_what_would_be_hidden_and_writes_nothing()
    {
        // [SCENARIO] VH79 (TESTV): earlier makes 2026-01 … 2026-06 due; later than every filing hides 2026-11 only.
        var kernel = Old();
        var before = Snapshot(kernel);
        var reader = ReaderAt(kernel, Dec4);

        var earlier = await reader.FirstPeriodChangeAsync(Testv, First, Ct);
        var later = await reader.FirstPeriodChangeAsync(Testv, M(2026, 12), Ct);

        Assert.Equal(
            Json(new TaxFirstPeriodChange(Testv, Legacy, TaxReturnStartSources.Legacy, First, [], Months(M(2026, 1), M(2026, 6)))),
            Json(earlier));
        Assert.Equal(
            Json(new TaxFirstPeriodChange(Testv, Legacy, TaxReturnStartSources.Legacy, M(2026, 12), [M(2026, 11)], [])),
            Json(later));
        Assert.Equal(before, Snapshot(kernel));
    }

    [Theory]
    [InlineData("NOPE", "2026-01-01", "vat.return-unknown", "returnCode")]
    [InlineData(Testv, "2026-01-15", "vat.period-start-invalid", "firstPeriod")]
    [InlineData(Testv, "2025-12-01", "vat.period-before-definition", "firstPeriod")]
    public async Task VH79_the_change_read_refuses_as_the_command_does(string code, string date, string error, string field)
    {
        // Decision 17: the read's errors are the command's guards except the person check.
        var kernel = Old();

        var refused = await Assert.ThrowsAsync<TaxReturnReadException>(() =>
            ReaderAt(kernel, Dec4).FirstPeriodChangeAsync(code, DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Ct));

        Assert.Equal((error, field), (refused.Error.Code, refused.Error.Field));
    }

    [Fact]
    public void VH78_a_persons_simulation_returns_VH72s_event_and_writes_nothing()
    {
        // [SCENARIO] VH78 (TESTV).
        var kernel = Old();

        var simulated = Simulate(kernel, SetFirst(Testv, First));

        Assert.Equal(Json(new TaxFirstPeriodSet(Testv, First, Legacy, TaxFirstPeriodSources.Person)), Json(Assert.Single(FirstPeriodSets(simulated)).Event));
        Assert.Equal(StartStream(Company, Testv), Assert.Single(FirstPeriodSets(simulated)).Stream);
        Assert.Equal(Vh70Rows(), TestvRows(kernel));
    }

    [Fact]
    public void VH80_moving_it_later_hides_only_the_periods_without_their_own_filing_and_a_filed_one_stays_normal()
    {
        // [SCENARIO] VH80 (TESTV): first period 2026-01; March filed in New Day; then back to the legacy value.
        var kernel = Old();
        Run(kernel, SetFirst(Testv, First));
        Run(kernel, File(Testv, M(2026, 3)));
        var command = SetFirst(Testv, Legacy);

        var simulated = Simulate(kernel, command);
        var executed = Run(kernel, command);

        DateOnly[] hidden = [M(2026, 1), M(2026, 2), M(2026, 4), M(2026, 5), M(2026, 6)];
        Assert.Equal(hidden, DatesIn(OneWarning(executed.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods).Args!["periods"]));
        Assert.Equal(hidden, DatesIn(OneWarning(simulated.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods).Args!["periods"]));
        Assert.Equal(
            [.. Vh70Rows().Append(MonthRow(Testv, M(2026, 3), TaxPeriodStatus.Filed, overdue: false, ended: true)).Order(StringComparer.Ordinal)],
            TestvRows(kernel));

        // March has its own filing: a late March document raises the amendment and the close warns as for any filed period.
        var late = Run(kernel, SaleDated(CustomerC, Dec4, D(2026, 3, 20), Services(1m, 40.00m)));
        Assert.Contains(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>(), d => d.ReturnCode == Testv && d.PeriodStart == M(2026, 3));
        Assert.Contains(Close(kernel, M(2026, 3)), w => w.Code == TaxReturnErrors.AmendmentPending && w.Args!["returnCode"] == Testv);
    }

    [Fact]
    public void VH80_a_document_dated_in_a_hidden_period_raises_no_amendment()
    {
        // Decision 13: a period before the first period without a counting filing is treated as filed elsewhere.
        var kernel = Old();

        var late = Run(kernel, SaleDated(CustomerC, Dec4, D(2026, 5, 20), Services(1m, 40.00m)));

        Assert.DoesNotContain(late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>(), d => d.ReturnCode == Testv);
    }

    [Fact]
    public void VH75_company_create_records_the_later_of_each_returns_first_period_and_the_first_fiscal_year()
    {
        // [SCENARIO] VH75 (TESTV, a company in LV: no Estonian return is offered).
        var kernel = new InMemoryKernel(ModuleCatalog.Build(VersionModules()));
        var early = new CompanyId(Guid.NewGuid());
        var late = new CompanyId(Guid.NewGuid());

        var earlyResult = Run(kernel, new CreateCompany(Id(), early.Value, "Early SIA", null, "EUR", "LV", D(2025, 1, 1)), TestContexts.Default with { Company = early });
        var lateResult = Run(kernel, new CreateCompany(Id(), late.Value, "Late SIA", null, "EUR", "LV", D(2026, 3, 1)), TestContexts.Default with { Company = late });

        Assert.Contains(earlyResult.Events, e => e.Event is CompanyCreated);
        var e1 = Assert.Single(FirstPeriodSets(earlyResult));
        Assert.Equal((StartStream(early, Testv), Json(new TaxFirstPeriodSet(Testv, First, null, TaxFirstPeriodSources.CompanyCreated))), (e1.Stream, Json(e1.Event)));
        var e2 = Assert.Single(FirstPeriodSets(lateResult));
        Assert.Equal((StartStream(late, Testv), Json(new TaxFirstPeriodSet(Testv, M(2026, 3), null, TaxFirstPeriodSources.CompanyCreated))), (e2.Stream, Json(e2.Event)));
    }

    [Fact]
    public void VH75_the_new_company_then_reads_its_recorded_first_period()
    {
        // Decision 14: a company created after the change has TESTV recorded from 2026-01-01; the legacy answer is not asked.
        var kernel = NewCompanyKernel(VersionModules(), D(2026, 1, 1));

        var record = StartRecord(kernel, Testv)!;

        Assert.Equal((First, TaxReturnStartSources.Recorded), (record.FirstPeriod, record.Source));
        Assert.Equal(Json(new[] { new TaxReturnStartChange(First, null, TaxFirstPeriodSources.CompanyCreated) }), Json(record.Changes));
    }

    [Fact]
    public void VH75_company_create_simulates_to_the_same_events()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(VersionModules()));
        var company = new CompanyId(Guid.NewGuid());
        var command = new CreateCompany(Id(), company.Value, "Sim SIA", null, "EUR", "LV", D(2026, 1, 1));
        var context = TestContexts.Default with { Company = company };

        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        var executed = Run(kernel, command, context);

        Assert.Equal(Json(FirstPeriodSets(simulated).Select(s => s.Event)), Json(FirstPeriodSets(executed).Select(s => s.Event)));
        Assert.Single(FirstPeriodSets(executed));
    }

    [Fact]
    public void VH75a_company_create_writes_the_new_companys_streams_in_its_own_or_a_tenant_wide_context()
    {
        // [SCENARIO] VH75a (TESTV): in a tenant with company A, B is created in its own context and C in a context with
        // no company (the contexts Finance allows; A's context is refused with company.context-mismatch).
        var kernel = OldKernel(VersionModules());
        var a = Company;
        var aBefore = Json(StartRecord(kernel, Testv));
        var b = new CompanyId(Guid.NewGuid());
        var c = new CompanyId(Guid.NewGuid());

        var inB = Run(kernel, new CreateCompany(Id(), b.Value, "B SIA", null, "EUR", "LV", D(2026, 1, 1)), TestContexts.Default with { Company = b });
        var inNone = Run(kernel, new CreateCompany(Id(), c.Value, "C SIA", null, "EUR", "LV", D(2026, 1, 1)), TestContexts.Default with { Company = new CompanyId(Guid.Empty) });

        Assert.Equal([StartStream(b, Testv)], FirstPeriodSets(inB).Select(s => s.Stream));
        Assert.Equal([StartStream(c, Testv)], FirstPeriodSets(inNone).Select(s => s.Stream));
        Assert.DoesNotContain(inB.Events.Concat(inNone.Events), e => e.Stream.Key.Contains(a.Value.ToString("D"), StringComparison.Ordinal));
        Assert.Equal(aBefore, Json(StartRecord(kernel, Testv)));
        Assert.Equal(Legacy, StartRecord(kernel, Testv)!.FirstPeriod);
    }

    [Fact]
    public void The_command_and_event_are_contracts_with_English_and_Estonian_labels()
    {
        // H1: generated contracts (English and Estonian labels, MCP tool, scope vat.file).
        var catalog = ModuleCatalog.Build(VersionModules());

        Assert.Equal("vat.set-first-period", catalog.Commands[typeof(SetTaxFirstPeriod)]);
        Assert.Equal("vat.first-period-set", catalog.Events[typeof(TaxFirstPeriodSet)]);
        foreach (var type in new[] { typeof(SetTaxFirstPeriod), typeof(TaxFirstPeriodSet) })
        {
            Assert.Equal(["en", "et"], type.GetCustomAttributes<LabelAttribute>().Select(l => l.Language).Order(StringComparer.Ordinal));
        }

        var record = Assert.Single(catalog.RecordReads, r => r.Entity == TaxReturnReadNames.Start);
        Assert.Equal((TaxReturnStreams.StartCategory, typeof(TaxReturnStartView)), (record.Category, record.ViewType));
    }

    /// <summary>Answers a legacy first period for TESTV that is earlier than the return's first period.</summary>
    private sealed class EarlyLegacyModule : IModule
    {
        public string Name => "test-early-legacy";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.LegacyFirstPeriod, new Early());

        private sealed class Early : IChainedProvider<TaxReturnLegacyFirstPeriodRequest, DateOnly?>
        {
            public DateOnly? Provide(TaxReturnLegacyFirstPeriodRequest request, DateOnly? previous, IReadContext reads) =>
                request.ReturnCode == Testv ? M(2025, 6) : previous;
        }
    }
}
