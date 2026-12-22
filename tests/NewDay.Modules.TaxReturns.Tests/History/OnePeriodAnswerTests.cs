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
/// Erratum #908 of docs/specs/vat-returns-history.md, VH90–VH94: when a return's period length changes, the period list, the
/// period page, filing, the reconciliation, the home figure and the close warnings have the same periods, by SRE10 of
/// docs/specs/standard-reports.md.
/// </summary>
public sealed class OnePeriodAnswerTests
{
    private const string Mq = "MQ";

    private const string Qm = "QM";

    private static readonly DateOnly January = Day(1, 1);

    private static readonly DateOnly August = Day(8, 1);

    private static readonly DateOnly NextYear = Day(1, 15, 2027);

    private static readonly (string Code, int Months, DateOnly From)[] Changing = [(Mq, 1, January), (Mq, 3, August), (Qm, 3, January), (Qm, 1, August)];

    /// <summary>The periods of VH90, oldest first, each with its last day.</summary>
    private static (DateOnly Start, DateOnly End)[] Expected(string code)
    {
        (int Month, int Year, int Length)[] periods = code == Mq
            ? [.. Enumerable.Range(1, 7).Select(m => (m, 2026, 1)), (10, 2026, 3), (1, 2027, 3)]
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

    // --- property ------------------------------------------------------------------------------------------------------------------------

    /// <summary>One to four versions: the first from January 2026, the others from any month of 2026 or 2027, of any length.</summary>
    private static readonly Gen<(string Code, int Months, DateOnly From)[]> Histories = Gen.Select(
        Gen.OneOf(1, 3, 6, 12),
        Gen.Select(Gen.Int[1, 23], Gen.OneOf(1, 3, 6, 12)).Array[0, 3],
        (first, later) => ((string, int, DateOnly)[])
        [
            ("RND", first, January),
            .. later.DistinctBy(v => v.Item1).OrderBy(v => v.Item1).Select(v => ("RND", v.Item2, January.AddMonths(v.Item1))),
        ]);

    /// <summary>SRE10, counted month by month: a period starts where none is running and the length in force has a start.</summary>
    private static List<(DateOnly Start, DateOnly End)> Oracle((string Code, int Months, DateOnly From)[] versions, DateOnly until)
    {
        var periods = new List<(DateOnly Start, DateOnly End)>();
        for (var month = January; month <= until; month = month.AddMonths(1))
        {
            var length = versions.Last(v => v.From <= month).Months;
            if ((periods.Count == 0 || periods[^1].End < month) && (month.Month - 1) % length == 0)
            {
                periods.Add((month, month.AddMonths(length).AddDays(-1)));
            }
        }

        return periods;
    }

    [Fact]
    public async Task Whatever_the_versions_every_reader_has_the_same_periods_and_no_day_is_in_two()
    {
        // [INVARIANT] #908
        var today = Day(12, 31, 2027);
        var changed = 0;
        await Histories.SampleAsync(async versions =>
        {
            var kernel = await KernelAsync(versions, Sold(Day(1, 5), 100m));
            var expected = Oracle(versions, today);

            var listed = await ListedAsync(kernel, "RND", today);

            Assert.All(listed.Zip(listed.Skip(1)), p => Assert.True(p.First.End < p.Second.Start, $"{p.First.Start:yyyy-MM-dd} runs into {p.Second.Start:yyyy-MM-dd}"));
            Assert.Equal(expected, listed);
            Assert.Equal(expected.Select(p => p.Start), Starts(await ReadAsync(kernel, "RND", January, today)));
            foreach (var month in Months(January, Day(12, 1, 2027)))
            {
                (DateOnly, DateOnly)? row = expected.Any(p => p.Start == month) ? expected.Single(p => p.Start == month) : null;
                Assert.Equal(row, await PageAsync(kernel, "RND", month, today));
                if (row is null || row.Value.Item2 <= Day(11, 30))
                {
                    Assert.True((row is not null) == await FilesAsync(kernel, "RND", month), $"filing {month:yyyy-MM-dd}");
                }
            }

            changed += versions.Select(v => v.Months).Distinct().Count() > 1 ? 1 : 0;
        }, iter: 60, threads: 1);

        Assert.True(changed > 10, $"Only {changed} histories changed the length.");
    }
}

/// <summary>Returns with the versions given, each with one box and one check, in a company of <see cref="NeutralBooks"/>.</summary>
internal sealed class LengthsModule((string Code, int Months, DateOnly From)[] versions) : IModule
{
    public string Name => "lengths";

    public void Register(IModuleBuilder builder) => builder
        .Provide(TaxReturnSlots.Definitions, new Definitions(versions))
        .Provide(TaxReturnSlots.Settlement, new Setups(versions));

    private static Dictionary<string, string> Labels(string text) => new(StringComparer.Ordinal) { ["en"] = text, ["et"] = text };

    private sealed class Definitions((string Code, int Months, DateOnly From)[] versions) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
        [
            .. previous,
            .. versions.Select(v => new TaxReturnDefinition(
                v.Code,
                Labels(v.Code),
                v.Months,
                v.From,
                TestReturnModule.FormatCode,
                [new TaxReturnBox("BASE", Labels("BASE"), [new TaxReturnLineRule(Finance.TaxDirection.Sales, TaxReturnMeasure.Base, [Finance.TaxTreatment.Normal], Rate: 24m)])],
                [])),
        ];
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
