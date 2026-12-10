using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) PW122 "on both kernels": one history of creations, releases, postings, a reversal,
/// reservations, lot receipts, a close, a reopen and a cancellation, run on PostgreSQL 17 (Testcontainers, its own
/// database) and on the in-memory kernel, pages every new list index the workers do not write (orders, postings,
/// reservations, the lots' item and location partitions) with the same limit: identical rows and cursors. Needs Docker.
/// </summary>
public sealed class ProductionWebPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly (string Query, (string, string)[] Filters)[] Lists =
    [
        ("production.order-list", []),
        ("production.order-list", [("status", "released")]),
        ("production.order-list", [("itemNo", T)]),
        ("production.posting-list", []),
        ("production.posting-list", [("kind", "output")]),
        ("production.posting-list", [("orderNo", "MO-1")]),
        ("production.posting-list", [("itemNo", Sw)]),
        ("stock.reservations", [("orderNo", "MO-2")]),
        ("stock.reservations", [("itemNo", Sw)]),
        ("stock.lots", [("locationCode", Plant)]),
        ("stock.lots", [("itemNo", R)]),
    ];

    private static Command[] History()
    {
        Command[] list =
        [
            CreateOrder(T, 4m, Nov(2)), Release("MO-1", Nov(2)),
            CreateOrder(K, 3m, Nov(2)), Release("MO-2", Nov(2)),
            CreateOrder(T, 2m, Nov(2)),
            StockIn(Nov(2), Plant, RLine(R, 2m, 8.00m, lot: "PG-1"), RLine(R, 1m, 8.00m, lot: "PG-2")),
            Consume("MO-1", Nov(3), Comp(1, 4m), Comp(2, 16m)),
            Consume("MO-2", Nov(3), Comp(1, 5m)),
            Time("MO-1", Nov(4), Op(10, 1m)),
            Output("MO-1", Nov(5), 2m, lot: "PG-T1"),
            Output("MO-2", Nov(5), 1m),
            ReversePosting("MP-5", Nov(6)), // MO-2's output; MP-4 made lot PG-T1, which the lists must still show (erratum PW-E18)
            new ReleaseProductionReservation(Id(), "MO-2", 1),
            new ReserveProductionMaterial(Id(), "MO-2", 1, 5m),
            CloseOrder("MO-2", Nov(7)),
            ReopenOrder("MO-2", Nov(8)),
            new CancelProductionOrder(Id(), "MO-3"),
        ];
        return list;
    }

    private static async Task<string> PagesTextAsync(ModuleCatalog catalog, Func<DateOnly, ReadScope> scope, int limit)
    {
        var parts = new List<string>();
        foreach (var (query, filters) in Lists)
        {
            var definition = QueryOf(catalog, query);
            var request = Request(Filters(filters), limit: limit);
            var rows = new List<string>();
            var cursors = new List<string>();
            for (var guard = 0; guard < 1000; guard++)
            {
                var page = await definition.Read(scope(Dec(1)), request, Ct);
                rows.AddRange(page.Rows.Select(r => WireJson(r).ToJsonString()));
                if (page.Next is null)
                {
                    break;
                }

                cursors.Add(page.Next);
                request = request with { After = page.Next };
            }

            parts.Add($"{query}?{string.Join('&', filters.Select(f => $"{f.Item1}={f.Item2}"))}: {string.Join(", ", rows)} | {string.Join(", ", cursors)}");
        }

        return string.Join('\n', parts);
    }

    [Fact]
    public async Task PW122_on_postgres_the_new_list_indexes_page_as_on_the_in_memory_kernel()
    {
        // [SCENARIO] PW122 (both kernels).
        Command[] commands = [.. Givens(), .. GStockM2(), .. History()];

        var memory = ClockedKernel([]);
        foreach (var command in commands)
        {
            Run(memory, command);
        }

        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }

        ReadScope PgScope(DateOnly today) =>
            new(TestContexts.Default.Tenant, TestContexts.Default.Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Committed = pg, Today = today };

        foreach (var limit in new[] { 1, 3 })
        {
            var expected = await PagesTextAsync(memory.Catalog, today => ScopeOf(memory, today), limit);
            Assert.Equal(expected, await PagesTextAsync(pg.Catalog, PgScope, limit));
            Assert.Contains("PG-T1", expected, StringComparison.Ordinal);
        }
    }
}
