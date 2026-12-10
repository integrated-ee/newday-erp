using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class TaxReturnsPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec slice-3/tax-returns K30 and K60 on the PostgreSQL kernel (needs Docker): a filing racing with postings into its
/// period never loses a tax line, and filing, late postings and amendments give the same events as in memory.
/// </summary>
public sealed class TaxReturnPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static async Task<ExecutionResult> ExecAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static async Task<TaxPeriodState?> PeriodAsync(PostgresKernel pg, DateOnly start) =>
        (await pg.GetStateAsync(Tenant, TaxReturnStreams.Period(Company, Test, start), Ct))?.State as TaxPeriodState;

    [Fact]
    public async Task K30_a_filing_racing_with_postings_never_loses_a_tax_line()
    {
        // [SCENARIO] K30: 6 writers post November sales and purchase invoices while a person files November. Each posted
        // document ends up either in the filing's sources or among the period's late documents (its posting carried
        // vat.amendment-due) - never neither, never both; the amendment then gives exactly the current return.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), CoreModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()))
        {
            await ExecAsync(pg, command);
        }

        var postings = new ConcurrentBag<ExecutionResult>();
        var started = new TaskCompletionSource();
        var writers = Enumerable.Range(0, 6).Select(w => Task.Run(async () =>
        {
            for (var k = 0; k < 5; k++)
            {
                Command command = k % 2 == 0
                    ? SaleDated(CustomerC, Nov(25), Nov(1 + w + k), Services(1m, 100.00m + w + k))
                    : Purchase(VendorV, FormattableString.Invariant($"W{w}-{k}"), Nov(1 + w + k), Nov(25), Bought(1m, 50.00m + w + k));
                postings.Add(await ExecAsync(pg, command));
                if (postings.Count >= 6)
                {
                    started.TrySetResult();
                }
            }
        }, Ct)).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
        var filing = await ExecAsync(pg, File(Test, November));
        await Task.WhenAll(writers);

        var filed = Filed(filing).Return;
        var inFiling = filed.Boxes.SelectMany(b => b.Sources).Select(s => new TaxDocumentRef(s.DocumentKind, s.DocumentNo)).ToHashSet();
        var period = (await PeriodAsync(pg, November))!;
        var late = period.LateDocuments.ToHashSet();
        var all = postings.Select(Posted).ToHashSet();

        Assert.Equal(30, all.Count);
        Assert.Empty(inFiling.Intersect(late));
        Assert.Equal(all.OrderBy(d => d.Kind + d.No, StringComparer.Ordinal), inFiling.Union(late).OrderBy(d => d.Kind + d.No, StringComparer.Ordinal));
        foreach (var posting in postings)
        {
            Assert.Equal(late.Contains(Posted(posting)), posting.Events.Any(e => e.Event is TaxReturnAmendmentDue));
        }

        // The amendment (or nothing, if no posting came late) leaves the period's filing equal to the current return.
        var sales = postings.SelectMany(p => p.Events.Select(e => e.Event).OfType<Sales.SalesInvoicePosted>()).Sum(i => i.Net);
        var amend = await ExecAsync(pg, Amend(Test, November));
        var current = amend.Events.Select(e => e.Event).OfType<TaxReturnAmended>().SingleOrDefault()?.Return ?? filed;
        Assert.Equal(sales, Box(current, "S-STD"));
        Assert.Empty((await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(Amend(Test, November)), Ct)).Events);
        Assert.Empty((await PeriodAsync(pg, November))!.LateDocuments);
    }

    [Fact]
    public async Task K60_filing_late_postings_and_amendments_agree_on_postgres_and_in_memory()
    {
        // [SCENARIO] K60: the same commands give the same events (filed return with sources and file, amendment due,
        // amended return with its difference, filing result) and the same period state on both kernels.
        Command[] script =
        [
            NewCompany(), ApplyPack(), .. Parties(), .. NovemberDocuments(),
            File(Test, November),
            SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)),
            Amend(Test, November),
            File(Test, December, TestReturnModule.FakeChannel),
            new RecordTaxFilingResult(Id(), Test, December, 1, TaxFilingOutcome.Accepted, "R-9"),
        ];
        var memory = new InMemoryKernel(ModuleCatalog.Build(CoreModules()));
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), CoreModules(), new PostgresKernelOptions(), Ct);

        async Task<string> PlayAsync(IKernel kernel)
        {
            var events = new List<object>();
            foreach (var command in script)
            {
                var context = command is RecordTaxFilingResult ? As(ActorKind.System) : TestContexts.Default;
                var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
                events.AddRange(result.Events.Where(e => e.Stream.Category == TaxReturnStreams.PeriodCategory).Select(e => new { stream = e.Stream.ToString(), e.Event }));
            }

            return Json(events);
        }

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        Assert.Contains("vat.return-amended", Json(memory.Log.Select(e => e.ContractName)), StringComparison.Ordinal);
        Assert.Equal(Json(memory.State<TaxPeriodState>(TaxReturnStreams.Period(Company, Test, November))), Json(await PeriodAsync(pg, November)));
        Assert.Equal(Json(memory.State<TaxPeriodState>(TaxReturnStreams.Period(Company, Test, December))), Json(await PeriodAsync(pg, December)));
    }
}
