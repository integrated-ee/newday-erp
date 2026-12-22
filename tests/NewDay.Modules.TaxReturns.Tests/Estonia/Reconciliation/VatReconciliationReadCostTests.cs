using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns.Tests.History;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using static NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation.VatData;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation;

/// <summary>
/// SR133 of docs/specs/standard-reports.md: what the VAT reconciliation of 12 periods loads, in memory. The journal and the
/// tax period states are scanned once for the whole range, not once a period; every other state is one that the period pages
/// read, and none is loaded twice. How many customers without a registration number the annex lists changes none of it.
/// </summary>
public sealed class VatReconciliationReadCostTests
{
    private const int Periods = 12;

    private static readonly DateOnly LastDay = new(2027, 10, 31);

    private static readonly DateOnly AfterRange = new(2027, 11, 15);

    /// <summary>VAT-data, and in each month of January to October 2027 a sale, a purchase and a credit memo of that sale's predecessor.</summary>
    private static async Task<InMemoryKernel> TwelveMonthsAsync()
    {
        var kernel = await BooksAsync();
        for (var month = 1; month <= 10; month++)
        {
            await GivenAsync(
                kernel,
                Company,
                Sale(Beta, new DateOnly(2027, month, 5), Services(1m, 100.00m * month)),
                Purchase(Tarnija, FormattableString.Invariant($"T-2027-{month}"), new DateOnly(2027, month, 6), new DateOnly(2027, month, 6), Bought(1m, 50.00m)),
                new PostSalesCreditMemo(Id(), FormattableString.Invariant($"SI-{month + 11}"), new DateOnly(2027, month, 20)));
        }

        return kernel;
    }

    private sealed record Loaded(RecordingStateStore States, RecordingExplain Ledger, CountingKernelHistory History);

    private static (TaxReturnReader Reader, Loaded Loaded) Measured(InMemoryKernel kernel)
    {
        var states = new RecordingStateStore(kernel);
        var history = new CountingKernelHistory(kernel);
        var ledger = new RecordingExplain(new ExplainService(kernel.Catalog, history));
        return (new TaxReturnReader(kernel.Catalog, Scope(kernel, AfterRange, state: states, explain: ledger)), new Loaded(states, ledger, history));
    }

    [Fact]
    public async Task SR133_twelve_periods_take_one_scan_of_the_journal_and_of_the_period_states_and_two_balance_reads()
    {
        // [SCENARIO] SR133.
        var kernel = await TwelveMonthsAsync();
        var (pages, page) = Measured(kernel);
        for (var start = November; start <= LastDay; start = start.AddMonths(1))
        {
            _ = await pages.PeriodAsync(Kmd, start, Ct);
        }

        var (reader, range) = Measured(kernel);
        var report = await reader.ReconciliationAsync(Kmd, November, LastDay, Ct);

        Assert.Equal(Periods, report.Periods.Count);
        Assert.Empty(report.Warnings);

        // One scan of the journal, for the accounts of every check, from a year before the first period on.
        var scan = Assert.Single(range.Ledger.Scans);
        Assert.Equal(["1310", "2410", "2411"], scan.Accounts?.Order(StringComparer.Ordinal));
        Assert.Equal((new DateOnly(2025, 11, 1), (DateOnly?)null), (scan.From, scan.To));

        // At most one balance read each for the opening and the closing balances, so no entry is touched more than three times.
        Assert.True(range.Ledger.Balances.Count <= 2, "At most one balance read each for opening and closing; got: " + string.Join(" | ", range.Ledger.Balances));
        Assert.All(range.History.EntriesRead.GroupBy(e => e.Sequence), e => Assert.True(e.Count() <= 3, $"Entry {e.Key} was read {e.Count()} times: the journal is scanned once, not once a period."));

        // One scan of the tax period states gives the statuses and the settlements: no period is loaded on its own.
        Assert.Equal([TaxReturnStreams.PeriodCategory], range.States.Lists.Select(l => l.Category));
        Assert.DoesNotContain(range.States.Streams, s => s.Category == TaxReturnStreams.PeriodCategory);

        // Besides, only states the period pages load (the company's streams, each month's tax lines and credit memos), once each.
        var twice = range.States.Streams.GroupBy(s => s).Where(g => g.Count() > 1).Select(g => $"{g.Key} ×{g.Count()}").ToArray();
        Assert.True(twice.Length == 0, "No state is loaded twice; got: " + string.Join(", ", twice));
        Assert.Empty(range.States.Streams.Except(page.States.Streams));
    }

    /// <summary>
    /// Counts how often the return definitions are asked for, which every computation of a return starts with: a read that
    /// starts over asks again, whichever states it keeps.
    /// </summary>
    private sealed class AskedDefinitions : IModule, IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public int Count { get; private set; }

        public string Name => "reconciliation-asked-definitions";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, this);

        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads)
        {
            Count++;
            return previous;
        }
    }

    /// <summary>
    /// What one read of the twelve months cost: the customers it loaded, its other states in order of their names, and how often
    /// it asked for the definitions.
    /// </summary>
    private sealed record Cost(string[] Customers, string[] Others, int Asked);

    /// <summary>
    /// VAT-data with <paramref name="buyers"/> more customers without a registration number, each of whom buys for 1500.00 in
    /// every month: above the annex threshold, so the period page looks each of them up and warns.
    /// </summary>
    private static async Task<Cost> CostOfBuyersAsync(int buyers)
    {
        var asked = new AskedDefinitions();
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. VatData.Modules(), asked]));
        await GivenNaidisAsync(kernel);
        foreach (var buyer in Enumerable.Range(1, buyers))
        {
            var id = new Guid(FormattableString.Invariant($"00000000-0000-4000-8000-0000000d{buyer:x4}"));
            await GivenAsync(kernel, Company, new CreateCustomer(Id(), id, FormattableString.Invariant($"Buyer {buyer}"), EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic));
            await GivenAsync(kernel, Company, [.. Enumerable.Range(0, Periods).Select(month => Sale(id, new DateOnly(2026, 11, 20).AddMonths(month), Services(1m, 1500.00m)))]);
        }

        // The givens: the period page does warn about each of them, and does look each of them up.
        var (pages, page) = Measured(kernel);
        var november = await pages.PeriodAsync(Kmd, November, Ct);
        Assert.Equal(buyers, november.Preview.Warnings.Count(w => w.Code == TaxReturnErrors.AnnexIdentifierMissing));
        Assert.Equal(buyers, page.States.Streams.Count(s => s.Category == SalesStreams.CustomerCategory));

        var (reader, range) = Measured(kernel);
        var before = asked.Count;
        var report = await reader.ReconciliationAsync(Kmd, November, LastDay, Ct);

        Assert.Equal(Periods, report.Periods.Count);
        var streams = range.States.Streams.ToLookup(s => s.Category == SalesStreams.CustomerCategory, s => s.ToString());
        return new Cost([.. streams[true]], [.. streams[false].Order(StringComparer.Ordinal)], asked.Count - before);
    }

    [Fact]
    public async Task SR133_the_cost_does_not_grow_with_a_restart_for_each_customer_without_a_registration_number()
    {
        // Each of them is in all twelve periods. Loading each once is the most a read may do; computing the periods again
        // after each of them is what makes a book with many such customers slow.
        var one = await CostOfBuyersAsync(1);
        var six = await CostOfBuyersAsync(6);

        Assert.True(one.Customers.Length <= 1 && six.Customers.Length <= 6, $"At most one load each; got {one.Customers.Length} for one customer and {six.Customers.Length} for six.");
        Assert.Equal(one.Others, six.Others);
        Assert.True(one.Asked == six.Asked, $"The return is computed again for each customer: the definitions were asked for {one.Asked} times with one of them and {six.Asked} times with six.");
    }
}
