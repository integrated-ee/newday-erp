using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// Errata #908 and #991 of docs/specs/vat-returns-history.md, VH90–VH100: when a return's period length changes, the period list, the
/// period page, filing, the reconciliation, the home figure and the close warnings have the same periods, by SRE10 of
/// docs/specs/standard-reports.md.
/// </summary>
public sealed class OnePeriodAnswerTests
{
    private const string Mq = "MQ";

    private const string Qm = "QM";

    /// <summary>The return of VH97 and the property.</summary>
    private const string Rnd = "RND";

    private static readonly DateOnly January = Day(1, 1);

    private static readonly DateOnly August = Day(8, 1);

    private static readonly DateOnly NextYear = Day(1, 15, 2027);

    private static readonly (string Code, int Months, DateOnly From)[] Changing = [(Mq, 1, January), (Mq, 3, August), (Qm, 3, January), (Qm, 1, August)];

    /// <summary>The periods of VH90, oldest first, each with its last day.</summary>
    private static (DateOnly Start, DateOnly End)[] Expected(string code)
    {
        (int Month, int Year, int Length)[] periods = code == Mq
            ? [.. Enumerable.Range(1, 9).Select(m => (m, 2026, 1)), (10, 2026, 3), (1, 2027, 3)]
            : [(1, 2026, 3), (4, 2026, 3), (7, 2026, 3), (10, 2026, 1), (11, 2026, 1), (12, 2026, 1), (1, 2027, 1)];
        return [.. periods.Select(p => (Day(p.Month, 1, p.Year), Day(p.Month, 1, p.Year).AddMonths(p.Length).AddDays(-1)))];
    }

    private static async Task<InMemoryKernel> KernelAsync((string Code, int Months, DateOnly From)[] versions, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. NeutralBooks.Modules(), new LengthsModule(versions)]));
        await GivenAsync(kernel, Company, [.. Setup(), .. more]);
        return kernel;
    }

    private static Command[] SaleEachMonth() => [.. Enumerable.Range(1, 12).Select(m => (Command)Sold(Day(m, 5), 100m))];

    private static async Task<(DateOnly Start, DateOnly End)[]> ListedAsync(InMemoryKernel kernel, string code, DateOnly today) =>
        [.. (await ReaderAt(kernel, today).PeriodsAsync(Ct)).Where(p => p.ReturnCode == code).Select(p => (p.Start, p.End)).Reverse()];

    /// <summary>The page's own first and last day; null when it refuses because no period starts then.</summary>
    private static async Task<(DateOnly Start, DateOnly End)?> PageAsync(InMemoryKernel kernel, string code, DateOnly start, DateOnly today)
    {
        try
        {
            var page = await ReaderAt(kernel, today).PeriodAsync(code, start, Ct);
            return (page.Start, page.End);
        }
        catch (TaxReturnReadException refused)
        {
            Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "periodStart"), (refused.Error.Code, refused.Error.Field));
            return null;
        }
    }

    /// <summary>Whether a period may be filed; a refusal must say that no period starts then.</summary>
    private static async Task<bool> FilesAsync(InMemoryKernel kernel, string code, DateOnly start)
    {
        var log = kernel.Log.Count;
        var file = File(code, start);
        var result = await kernel.SimulateAsync(ContextOf(file, Company), CommandPlan.Of(file), Ct);
        Assert.Equal(log, kernel.Log.Count);
        if (!result.Succeeded)
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "periodStart"), (error.Code, error.Field));
        }

        return result.Succeeded;
    }

    [Theory]
    [InlineData(Mq)]
    [InlineData(Qm)]
    public async Task VH90_the_list_has_the_periods_that_open_on_their_page_and_no_other(string code)
    {
        // [SCENARIO] VH90
        var kernel = await KernelAsync(Changing, SaleEachMonth());

        var listed = await ListedAsync(kernel, code, NextYear);

        Assert.Equal(Expected(code), listed);
        foreach (var month in Months(January, Day(1, 1, 2027)))
        {
            (DateOnly, DateOnly)? row = listed.Any(p => p.Start == month) ? listed.Single(p => p.Start == month) : null;
            Assert.Equal(row, await PageAsync(kernel, code, month, NextYear));
        }
    }

    [Theory]
    [InlineData(Mq)]
    [InlineData(Qm)]
    public async Task VH91_exactly_the_listed_periods_are_filed(string code)
    {
        // [SCENARIO] VH91
        var kernel = await KernelAsync(Changing, SaleEachMonth());
        var starts = Expected(code).Select(p => p.Start).ToArray();

        // A period that has not ended is another matter, so only those that end by November.
        foreach (var month in Months(January, Day(11, 1)).Where(m => m != Day(10, 1) || code == Qm))
        {
            Assert.True(starts.Contains(month) == await FilesAsync(kernel, code, month), $"{code} {month:yyyy-MM-dd}");
        }
    }

    [Fact]
    public async Task VH92_a_later_document_belongs_to_the_period_its_day_is_in()
    {
        // [SCENARIO] VH92: August is in the July quarter, though the version in force in August is monthly.
        var kernel = await KernelAsync(Changing, Sold(Day(7, 5), 100m), File(Qm, Day(7, 1)), Sold(Day(8, 20), 50m));

        var rows = (await ReaderAt(kernel, NextYear).PeriodsAsync(Ct)).Where(p => p.ReturnCode == Qm).ToArray();

        Assert.Equal((Day(7, 1), 1), Assert.Single(rows.Where(r => r.LateDocuments > 0).Select(r => (r.Start, r.LateDocuments))));
        Assert.Single((await ReaderAt(kernel, NextYear).PeriodAsync(Qm, Day(7, 1), Ct)).LateDocuments);
        await GivenAsync(kernel, Company, Amend(Qm, Day(7, 1)));
    }

    [Fact]
    public async Task VH93_the_home_figure_and_the_close_warnings_name_the_same_period()
    {
        // [SCENARIO] VH93: QM alone, so the home figure is about it.
        var modules = NeutralBooks.Modules().Where(m => m is not ReconciliationReturnsModule).Append(new LengthsModule([.. Changing.Where(v => v.Code == Qm)]));
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. modules]));
        await GivenAsync(kernel, Company, [.. Setup(), Sold(Day(8, 5), 100m)]);

        var next = await ReaderAt(kernel, Day(10, 10)).PeriodToFileAsync(Day(10, 10), Ct);

        Assert.Equal((Qm, Day(7, 1), Day(9, 30)), (next!.ReturnCode, next.Start, next.End));
        Assert.DoesNotContain(NotFiled(Close(kernel, August)), w => w.Code == Qm);
        Assert.Equal((Qm, "2026-07-01"), Assert.Single(NotFiled(Close(kernel, Day(9, 1))), w => w.Code == Qm));
    }

    [Fact]
    public async Task VH94_the_first_period_is_one_of_the_returns_periods()
    {
        // [SCENARIO] VH94
        var kernel = await KernelAsync(Changing);
        var august = SetFirst(Qm, August);
        var july = SetFirst(Qm, Day(7, 1));

        var refused = await kernel.ExecuteAsync(ContextOf(august, Company), CommandPlan.Of(august), Ct);

        Assert.False(refused.Committed);
        Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "firstPeriod"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));
        await GivenAsync(kernel, Company, july);
    }

    [Theory]
    [InlineData(Mq, "MQ 1", "2026-01-01 2026-07-01")]
    [InlineData(Mq, "MQ 3", "2026-08-01 2026-09-01 2026-10-01 2027-01-01")]
    [InlineData(Qm, "QM 3", "2026-01-01 2026-07-01")]
    [InlineData(Qm, "QM 1", "2026-10-01 2027-01-01")]
    public async Task VH95_a_period_has_the_version_in_force_on_its_first_day_also_when_the_old_length_goes_on(string code, string label, string starts)
    {
        // [SCENARIO] VH95: the label is the return and the months of its version.
        var kernel = await KernelAsync(Changing, SaleEachMonth());

        foreach (var start in starts.Split(' ').Select(s => DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture)))
        {
            Assert.Equal(label, (await ReaderAt(kernel, NextYear).PeriodAsync(code, start, Ct)).ReturnLabels["en"]);
        }
    }

    [Fact]
    public async Task VH96_a_month_after_the_change_is_due_warned_about_amended_and_set_as_the_first()
    {
        // [SCENARIO] VH96: MQ alone, so the home figure is about it.
        var modules = NeutralBooks.Modules().Where(m => m is not ReconciliationReturnsModule).Append(new LengthsModule([.. Changing.Where(v => v.Code == Mq)]));
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. modules]));
        await GivenAsync(kernel, Company, [.. Setup(), Sold(Day(8, 5), 100m)]);

        var next = await ReaderAt(kernel, Day(10, 10)).PeriodToFileAsync(Day(10, 10), Ct);

        Assert.Equal((Mq, August, Day(8, 31)), (next!.ReturnCode, next.Start, next.End));
        Assert.Equal((Mq, "2026-08-01"), Assert.Single(NotFiled(Close(kernel, August)), w => w.Code == Mq));

        await GivenAsync(kernel, Company, File(Mq, August), Sold(Day(9, 10), 50m, Day(8, 20)));
        var late = (await ReaderAt(kernel, NextYear).PeriodsAsync(Ct)).Where(p => p.LateDocuments > 0).Select(p => (p.ReturnCode, p.Start, p.LateDocuments));
        Assert.Equal((Mq, August, 1), Assert.Single(late));
        await GivenAsync(kernel, Company, Amend(Mq, August));

        var inside = SetFirst(Mq, Day(11, 1));
        var refused = await kernel.ExecuteAsync(ContextOf(inside, Company), CommandPlan.Of(inside), Ct);
        Assert.False(refused.Committed);
        Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "firstPeriod"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));

        var fresh = await KernelAsync(Changing);
        await GivenAsync(fresh, Company, SetFirst(Mq, August));
    }

    [Fact]
    public async Task VH98_a_new_company_starts_with_the_period_its_first_fiscal_year_starts_in()
    {
        // [SCENARIO] VH98
        const string Qf = "QF";
        var kernel = await KernelAsync([.. Changing, (Qf, 3, Day(2, 1))]);
        foreach (var (year, mq, qm, qf) in new[]
        {
            (January, January, January, Day(4, 1)),
            (August, August, Day(7, 1), Day(7, 1)),
            (Day(11, 1), Day(10, 1), Day(11, 1), Day(10, 1)),
        })
        {
            var company = new CompanyId(Guid.NewGuid());
            var create = new Finance.CreateCompany(Id(), company.Value, "Another Ltd", null, "EUR", "XX", year);

            var result = await kernel.ExecuteAsync(ContextOf(create, company), CommandPlan.Of(create), Ct);

            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
            var first = FirstPeriodSets(result).ToDictionary(s => s.Event.ReturnCode, s => s.Event.FirstPeriod);
            Assert.Equal((year, mq, qm, qf), (year, first[Mq], first[Qm], first[Qf]));
        }
    }

    [Theory]
    [InlineData(Mq, "2026-01-01 2026-02-01 2026-03-01 2026-04-01 2026-05-01 2026-06-01 2026-07-01 2026-09-01")]
    [InlineData(Qm, "2026-01-01 2026-04-01 2026-07-01")]
    public async Task VH99_a_later_first_period_hides_the_returns_periods_before_it_that_are_not_filed(string code, string hidden)
    {
        // [SCENARIO] VH99
        var kernel = await KernelAsync(Changing, Sold(Day(8, 5), 100m), File(Mq, August));
        var october = SetFirst(code, Day(10, 1));

        var result = await kernel.ExecuteAsync(ContextOf(october, Company), CommandPlan.Of(october), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(DatesIn(hidden), DatesIn(OneWarning(result.Warnings, TaxReturnErrors.FirstPeriodHidesPeriods).Args!["periods"]));
    }

    [Fact]
    public async Task VH100_a_marked_pair_changes_the_annex_of_the_one_period_both_documents_are_in()
    {
        // [SCENARIO] VH100: by the version in force in August and September the pair would be in two periods of QM and in one of MQ.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. NeutralBooks.Modules(), new LengthsModule(Changing, omitsPairs: true)]));
        await GivenAsync(
            kernel, Company, [.. Setup(), Sold(Day(8, 5), 100m), SalesCredit("SI-1", Day(9, 10)), File(Qm, Day(7, 1)), File(Mq, August), File(Mq, Day(9, 1))]);
        async Task<(string, DateOnly, int)[]> LateAsync() =>
            [.. (await ReaderAt(kernel, NextYear).PeriodsAsync(Ct)).Where(p => p.LateDocuments > 0).Select(p => (p.ReturnCode, p.Start, p.LateDocuments))];
        Assert.Empty(await LateAsync());

        await GivenAsync(kernel, Company, AnnexInternalPairs.InternalPairsTestData.Mark("SC-1"));

        Assert.Equal((Qm, Day(7, 1), 1), Assert.Single(await LateAsync()));
        Assert.Equal("SC-1", Assert.Single((await ReaderAt(kernel, NextYear).PeriodAsync(Qm, Day(7, 1), Ct)).LateDocuments).No);
    }

    // --- property ------------------------------------------------------------------------------------------------------------------------

    /// <summary>One to four versions of any length: the first from any month of 2026, the others from any later month until the end of 2027.</summary>
    private static readonly Gen<(string Code, int Months, DateOnly From)[]> Histories = Gen.Select(
        Gen.Select(Gen.Int[0, 11], Gen.OneOf(1, 3, 6, 12)),
        Gen.Select(Gen.Int[1, 23], Gen.OneOf(1, 3, 6, 12)).Array[0, 3],
        (first, later) => ((string, int, DateOnly)[])
        [
            (Rnd, first.Item2, January.AddMonths(first.Item1)),
            .. later.Where(v => v.Item1 > first.Item1).DistinctBy(v => v.Item1).OrderBy(v => v.Item1).Select(v => (Rnd, v.Item2, January.AddMonths(v.Item1))),
        ]);

    /// <summary>
    /// SRE10, counted month by month: a period starts where none is running, of the length in force when that has a start there,
    /// else as long as the period before it; the first one where the length in force has a start.
    /// </summary>
    private static List<(DateOnly Start, DateOnly End)> Oracle((string Code, int Months, DateOnly From)[] versions, DateOnly until)
    {
        var periods = new List<(DateOnly Start, DateOnly End)>();
        for (var month = versions[0].From; month <= until; month = month.AddMonths(1))
        {
            var length = versions.Last(v => v.From <= month).Months;
            if (periods.Count > 0 && periods[^1].End > month)
            {
                continue;
            }

            if ((month.Month - 1) % length != 0)
            {
                if (periods.Count == 0)
                {
                    continue;
                }

                var before = periods[^1];
                length = (before.End.AddDays(1).Year - before.Start.Year) * 12 + before.End.AddDays(1).Month - before.Start.Month;
            }

            periods.Add((month, month.AddMonths(length).AddDays(-1)));
        }

        return periods;
    }

    /// <summary>The list, the reconciliation, the pages and filing have exactly the periods expected, from January 2026 to December 2027.</summary>
    private static async Task EveryReaderHasAsync((string Code, int Months, DateOnly From)[] versions, IReadOnlyList<(DateOnly Start, DateOnly End)> expected)
    {
        var today = Day(12, 31, 2027);
        var kernel = await KernelAsync(versions, Sold(Day(1, 5), 100m));

        var listed = await ListedAsync(kernel, Rnd, today);

        Assert.Equal(expected[0].Start, listed[0].Start);
        Assert.All(listed.Zip(listed.Skip(1)), p => Assert.True(p.First.End.AddDays(1) == p.Second.Start, $"{p.First.End:yyyy-MM-dd} is not followed by {p.Second.Start:yyyy-MM-dd}"));
        Assert.True(listed[^1].End >= today, $"The last period ends on {listed[^1].End:yyyy-MM-dd}.");
        Assert.Equal(expected, listed);
        Assert.Equal(expected.Select(p => p.Start), Starts(await ReadAsync(kernel, Rnd, January, today)));
        foreach (var month in Months(versions[0].From, Day(12, 1, 2027)))
        {
            (DateOnly, DateOnly)? row = expected.Any(p => p.Start == month) ? expected.Single(p => p.Start == month) : null;
            Assert.Equal(row, await PageAsync(kernel, Rnd, month, today));
            if (row is null || row.Value.Item2 <= Day(11, 30))
            {
                Assert.True((row is not null) == await FilesAsync(kernel, Rnd, month), $"filing {month:yyyy-MM-dd}");
            }
        }
    }

    [Theory]
    [InlineData("12@1 1@5", "12 1 1 1 1 1 1 1 1 1 1 1 1")]
    [InlineData("3@1 1@5", "3 3 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1")]
    [InlineData("1@1 3@2 6@5", "1 1 1 3 6 6 6")]
    [InlineData("1@1 12@3 3@8", "1 1 1 1 1 1 1 1 1 3 3 3 3 3")]
    [InlineData("1@1 3@7", "1 1 1 1 1 1 3 3 3 3 3 3")]
    [InlineData("3@1 12@4", "3 3 3 3 12")]
    public async Task VH97_the_old_length_goes_on_until_the_new_one_can_start(string versions, string lengths)
    {
        // [SCENARIO] VH97: each version is "months@month of 2026"; the lengths are those of the periods from January 2026, in order.
        var history = versions.Split(' ').Select(v => v.Split('@')).Select(v => (Rnd, Number(v[0]), Day(Number(v[1]), 1))).ToArray();
        var expected = new List<(DateOnly Start, DateOnly End)>();
        foreach (var length in lengths.Split(' ').Select(Number))
        {
            var start = expected.Count == 0 ? January : expected[^1].End.AddDays(1);
            expected.Add((start, start.AddMonths(length).AddDays(-1)));
        }

        Assert.Equal(Day(12, 31, 2027), expected[^1].End);
        await EveryReaderHasAsync(history, expected);
    }

    [Fact]
    public async Task VH101_a_version_of_no_length_ends_the_return()
    {
        // [SCENARIO] VH101
        (string, int, DateOnly)[] versions = [(Rnd, 3, January), (Rnd, 0, August)];
        var kernel = await KernelAsync(versions, SaleEachMonth());

        var listed = await ListedAsync(kernel, Rnd, NextYear);

        Assert.Equal([(January, Day(3, 31)), (Day(4, 1), Day(6, 30)), (Day(7, 1), Day(9, 30))], listed);
        Assert.Equal(listed.Select(p => p.Start), Starts(await ReadAsync(kernel, Rnd, January, Day(12, 31))));
        foreach (var month in Months(August, Day(12, 1)))
        {
            Assert.Null(await PageAsync(kernel, Rnd, month, NextYear));
            Assert.False(await FilesAsync(kernel, Rnd, month), $"filing {month:yyyy-MM-dd}");
        }
    }

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    [Fact]
    public async Task Whatever_the_versions_every_reader_has_the_same_periods_and_every_day_is_in_exactly_one()
    {
        // [INVARIANT] #908, #991
        var wentOn = 0;
        await Histories.SampleAsync(async versions =>
        {
            var expected = Oracle(versions, Day(12, 31, 2027));

            await EveryReaderHasAsync(versions, expected);

            wentOn += expected.Any(p => p.Start.AddMonths(versions.Last(v => v.From <= p.Start).Months).AddDays(-1) != p.End) ? 1 : 0;
        }, iter: 60, threads: 1);

        Assert.True(wentOn > 0, "The old length went on in no history.");
    }
}

/// <summary>Returns with the versions given, each with one box and one check, on request an annex that leaves marked pairs out, and labelled with its code and months, in a company of <see cref="NeutralBooks"/>.</summary>
internal sealed class LengthsModule((string Code, int Months, DateOnly From)[] versions, bool omitsPairs = false) : IModule
{
    public string Name => "lengths";

    public void Register(IModuleBuilder builder) => builder
        .Provide(TaxReturnSlots.Definitions, new Definitions(versions, omitsPairs))
        .Provide(TaxReturnSlots.Format, new Formats())
        .Provide(TaxReturnSlots.Settlement, new Setups(versions));

    private static Dictionary<string, string> Labels(string text) => new(StringComparer.Ordinal) { ["en"] = text, ["et"] = text };

    private sealed class Definitions((string Code, int Months, DateOnly From)[] versions, bool omitsPairs) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        private static readonly TaxReturnLineRule[] Rules = [new TaxReturnLineRule(Finance.TaxDirection.Sales, TaxReturnMeasure.Base, [Finance.TaxTreatment.Normal], Rate: 24m)];

        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
        [
            .. previous,
            .. versions.Select(v => new TaxReturnDefinition(
                v.Code,
                Labels($"{v.Code} {v.Months}"),
                v.Months,
                v.From,
                TestReturnModule.FormatCode,
                [new TaxReturnBox("BASE", Labels("BASE"), Rules)],
                omitsPairs
                    ? [new TaxReturnAnnexDefinition("SALES", Labels("SALES"), Finance.TaxDirection.Sales, Rules, 0m, null, false, null, InternalPairs: TaxReturnInternalPairs.Omit)]
                    : [])),
        ];
    }

    private sealed class Formats : IChainedProvider<TaxReturnFormatRequest, ITaxReturnFormat?>
    {
        public ITaxReturnFormat? Provide(TaxReturnFormatRequest request, ITaxReturnFormat? previous, IReadContext reads) =>
            request.Code == TestReturnModule.FormatCode ? new TestJsonFormat() : previous;
    }

    private sealed class Setups((string Code, int Months, DateOnly From)[] versions) : IChainedProvider<TaxSettlementRequest, TaxSettlementSetup?>
    {
        private static readonly TaxReturnTerm[] Box = [new TaxReturnTerm("BASE", 0.24m)];

        public TaxSettlementSetup? Provide(TaxSettlementRequest request, TaxSettlementSetup? previous, IReadContext reads) =>
            versions.Any(v => v.Code == request.ReturnCode)
                ? new TaxSettlementSetup(Authority, Rounding, Box, [new TaxReconciliationRule("out", Labels("Output tax"), Box, [OutputTax, SelfAssessedTax], -1m)])
                : previous;
    }
}
