using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// The period states a VAT reconciliation reads besides its own periods' (docs/specs/standard-reports.md decision 9: a
/// settlement entry is recognised by the settlements of every tax period). A state always comes with the files of its
/// filings, which can be long: an annex lists every document. So the read may not hold them all, and must still count every
/// one of them.
/// </summary>
public sealed class RangeReconciliationStatesTests
{
    /// <summary>A range has at most 24 periods, so that many states at once is all that any read needs.</summary>
    private const int AtOnce = 24;

    private static readonly DateOnly March = Day(3, 1);

    private static readonly DateOnly November = Day(11, 1);

    /// <summary>100.00 sold in each month from January to November, and every period of the four returns that ended by then filed: 34 states.</summary>
    private static async Task<InMemoryKernel> FiledYearAsync()
    {
        var kernel = await KernelAsync([.. Enumerable.Range(1, 11).Select(month => Sold(Day(month, 5), 100m))]);
        await GivenAsync(kernel, Company, [.. Enumerable.Range(1, 11).Select(month => File(Versioned, Day(month, 1)))]);
        await GivenAsync(kernel, Company, [.. Enumerable.Range(1, 11).Select(month => File(Unchecked, Day(month, 1)))]);
        await GivenAsync(kernel, Company, [.. Enumerable.Range(3, 9).Select(month => File(Monthly, Day(month, 1)))]);
        await GivenAsync(kernel, Company, File(Quarterly, Day(1, 1)), File(Quarterly, Day(4, 1)), File(Quarterly, Day(7, 1)));
        return kernel;
    }

    /// <summary>
    /// A state store that hands out filed returns as the database does: each read has its own copy of a file's text. It notes
    /// the most texts of periods outside the range that one read brought, and the most that were still held when a later
    /// read started.
    /// </summary>
    private sealed class CopyingStore(IStateStore inner, Func<TaxPeriodState, bool> outside) : IStateStore
    {
        private readonly List<WeakReference> _texts = [];

        public int MostInOneRead { get; private set; }

        public int MostHeld { get; private set; }

        private void CountHeld()
        {
            if (_texts.Count > 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                MostHeld = Math.Max(MostHeld, _texts.Count(t => t.IsAlive));
            }
        }

        private StateRow[] Copies(IReadOnlyList<StateRow> rows)
        {
            var before = _texts.Count;
            StateRow[] copies = [.. rows.Select(Copy)];
            MostInOneRead = Math.Max(MostInOneRead, _texts.Count - before);
            return copies;
        }

        private StateRow Copy(StateRow row) => row.State is TaxPeriodState period
            ? row with { State = period with { Filings = [.. period.Filings.Select(f => f with { File = f.File with { Content = Copy(f.File.Content, outside(period)) } })] } }
            : row;

        private string Copy(string content, bool counts)
        {
            var copy = new string(content.AsSpan());
            if (counts)
            {
                _texts.Add(new WeakReference(copy));
            }

            return copy;
        }

        public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            CountHeld();
            return await inner.GetStateAsync(tenant, stream, cancellationToken) is { } row ? Copies([row])[0] : null;
        }

        public async Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default)
        {
            CountHeld();
            return Copies(await inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken));
        }

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            inner.ListIndexAsync(tenant, read, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            inner.LastNumberAsync(tenant, company, series, cancellationToken);
    }

    [Fact]
    public async Task The_files_of_the_periods_outside_the_range_are_never_all_in_memory_at_once()
    {
        var kernel = await FiledYearAsync();
        var filed = await kernel.ListStatesAsync(TestContexts.Default.Tenant, TaxReturnStreams.PeriodCategory, "", null, 1000, Ct);
        Assert.Equal(34, filed.Count);
        Assert.All(filed, s => Assert.False(string.IsNullOrEmpty(Assert.Single(Assert.IsType<TaxPeriodState>(s.State).Filings).File.Content), "Each has a file."));
        var store = new CopyingStore(kernel, period => (period.ReturnCode, period.Start) != (Monthly, November));

        _ = await new TaxReturnReader(kernel.Catalog, Scope(kernel, Today, state: store)).ReconciliationAsync(Monthly, November, Day(11, 30), Ct);

        Assert.True(store.MostInOneRead <= AtOnce, $"One read brought the files of {store.MostInOneRead} periods outside the range; {AtOnce} is a whole range.");
        Assert.True(store.MostHeld <= AtOnce, $"The files of {store.MostHeld} periods outside the range were still held when the next read started; {AtOnce} is a whole range.");
    }

    [Fact]
    public async Task Every_filed_period_counts_however_many_the_company_has()
    {
        // Nine periods of the range are filed, and 25 others. Each month's 24.00 is settled by TMON and by TVER, each quarter's
        // 72.00 by TQTR on its last day (TNON settles nothing): 18 × 24.00 + 3 × 72.00 from March to November. A settlement that
        // was missed would be movement and a ledger difference.
        var kernel = await FiledYearAsync();

        var report = await ReadAsync(kernel, Monthly, March, Day(11, 30));

        Assert.All(report.Periods, p => Assert.Equal(
            [
                Rendered.Period(p.Start, p.Start.AddMonths(1).AddDays(-1), TaxPeriodStatus.Filed, TaxReturnNextStep.None),
                Rendered.Check(Out, 24m, 24m, 24m, 24m, 0m, 0m, 0.01m, true),
                Rendered.Check(In, 0m, 0m, 0m, 0m, 0m, 0m, 0m, true),
            ],
            Rendered.Of(p)));
        Assert.Equal(9, report.Periods.Count);
        Assert.Equal(Rendered.Accounts(Out, OutAccounts, -1m, 0m, 216m, -648m, -432m, 216m, 0m), Rendered.Of(AccountsOf(report, Out)));
        Assert.True(report.Reconciles);
        Assert.Empty(report.Warnings);
    }
}
