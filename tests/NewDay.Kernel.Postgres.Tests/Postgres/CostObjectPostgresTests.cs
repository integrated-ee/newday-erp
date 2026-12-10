using Npgsql;
using NewDay.Kernel.Postgres;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

[ContractName("costobject-pg.post")]
public sealed record PostCostObjectPg(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<CostObjectPgLine> Lines) : Command(CommandId);

/// <summary>A test line: account, amount and cost object (kind and id both null for none), repeated <paramref name="Times"/> times.</summary>
public sealed record CostObjectPgLine(string Account, decimal Amount, string? Kind = null, string? Id = null, int Times = 1);

/// <summary>Posts exactly the lines given, with their cost objects.</summary>
public sealed class CostObjectPgModule : IModule
{
    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "costobject-pg";

    public void Register(IModuleBuilder builder) =>
        builder.Handle<PostCostObjectPg>((c, _) => Decision.Post(new JournalEntry(
            c.PostingDate,
            c.Lines.SelectMany(l => Enumerable.Repeat(l, l.Times)).Select(l => new JournalLine(
                l.Account, new Money(l.Amount, Eur), Dimensions.None, CostObject: l.Kind is null ? null : new CostObjectRef(l.Kind, l.Id!))),
            c.DocumentNo)));
}

/// <summary>
/// #515 review, erratum E94: the journal's cost-object filter (<see cref="BalanceTarget.CostObject"/>,
/// <see cref="EntryQuery.CostObject"/>) on PostgreSQL gives the in-memory kernel's totals, counts and pages; a reference
/// of another kind matches nothing; migration 14 (the <c>journal_line_cost_object</c> index) can run again without
/// change; and on a large account the planner uses that index for a cost-object read. Needs Docker.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CostObjectPostgresTests(PostgresServer server)
{
    private const string Wip = "1520";
    private const string Order = "production-order";
    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static PostCostObjectPg Post(string no, params CostObjectPgLine[] lines) => new(Guid.NewGuid(), Nov2, no, lines);

    private async Task<(PostgresKernel Kernel, string Connection)> KernelAsync(params PostCostObjectPg[] commands)
    {
        var connection = await server.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(connection, [new CostObjectPgModule()], new PostgresKernelOptions(), Ct);
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        return (kernel, connection);
    }

    /// <summary>MO-1: 3 entries (10.00, 20.00, −5.00); MO-2: 1 entry (7.00); 1 entry on 1520 with no reference (100.00).</summary>
    private static PostCostObjectPg[] History() =>
    [
        Post("GJ-1", new(Wip, 100.00m), new("2900", -100.00m)),
        Post("CA-1", new(Wip, 10.00m, Order, "MO-1"), new("4430", -10.00m)),
        Post("CA-2", new(Wip, 7.00m, Order, "MO-2"), new("4430", -7.00m)),
        Post("CA-3", new(Wip, 20.00m, Order, "MO-1"), new("4430", -20.00m)),
        Post("CA-4", new(Wip, -5.00m, Order, "MO-1"), new("1530", 5.00m)),
    ];

    [Fact]
    public async Task E94_a_balance_and_an_entry_query_by_cost_object_total_count_and_page_as_in_memory()
    {
        var (kernel, _) = await KernelAsync(History());
        await using var __ = kernel;
        var explain = new ExplainService(kernel.Catalog, kernel);
        var mo1 = new CostObjectRef(Order, "MO-1");

        var balance = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: mo1)), Ct);
        Assert.Equal((25.00m, 3), (balance!.Amount, balance.EntryCount));
        Assert.Equal(new[] { "CA-1", "CA-3", "CA-4" }, balance.Entries.Select(e => e.DocumentNo).ToArray());

        // Paging with After: pages of 2, then 1.
        var first = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: mo1), MaxEntries: 2), Ct);
        Assert.True(first!.Truncated);
        Assert.Equal(new[] { "CA-1", "CA-3" }, first.Entries.Select(e => e.DocumentNo).ToArray());
        var second = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: mo1), MaxEntries: 2, After: first.Entries[^1].Sequence), Ct);
        Assert.False(second!.Truncated);
        Assert.Equal(new[] { "CA-4" }, second.Entries.Select(e => e.DocumentNo).ToArray());

        IKernelHistory history = kernel;
        var totals = await history.SummarizeEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CostObject: mo1), Ct);
        Assert.Equal((3, 25.00m), (totals.EntryCount, totals.Amount));
        var page1 = await history.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CostObject: mo1), 2, null, Ct);
        var page2 = await history.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CostObject: mo1), 2, page1[^1].Sequence, Ct);
        Assert.Equal(new[] { "CA-1", "CA-3", "CA-4" }, page1.Concat(page2).Select(e => e.Entry.DocumentNo).ToArray());

        var mo2 = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: new CostObjectRef(Order, "MO-2"))), Ct);
        Assert.Equal((7.00m, 1), (mo2!.Amount, mo2.EntryCount));
        var all = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip)), Ct);
        Assert.Equal((132.00m, 5), (all!.Amount, all.EntryCount));
    }

    [Fact]
    public async Task E94_a_cost_object_of_another_kind_with_the_same_id_matches_nothing()
    {
        var (kernel, _) = await KernelAsync(History());
        await using var __ = kernel;
        var explain = new ExplainService(kernel.Catalog, kernel);
        var wrong = new CostObjectRef("project", "MO-1");

        var balance = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: wrong)), Ct);
        Assert.Equal((0m, 0), (balance?.Amount ?? 0m, balance?.EntryCount ?? 0));
        IKernelHistory history = kernel;
        var totals = await history.SummarizeEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CostObject: wrong), Ct);
        Assert.Equal((0, 0m), (totals.EntryCount, totals.Amount));
        Assert.Empty(await history.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(CostObject: wrong), 10, null, Ct));
    }

    [Fact]
    public async Task E94_migration_14_runs_again_without_change()
    {
        var (kernel, connection) = await KernelAsync(History());
        await using var __ = kernel;
        await using var source = NpgsqlDataSource.Create(connection);

        async Task<string> SchemaAsync()
        {
            await using var command = source.CreateCommand(
                """
                SELECT string_agg(indexname || ':' || indexdef, E'\n' ORDER BY indexname) FROM pg_indexes WHERE tablename = 'journal_line'
                """);
            var indexes = (string?)await command.ExecuteScalarAsync(Ct);
            await using var version = source.CreateCommand("SELECT max(version) FROM kernel_schema_version");
            return indexes + "\nversion " + await version.ExecuteScalarAsync(Ct);
        }

        var before = await SchemaAsync();
        Assert.Contains("journal_line_cost_object", before, StringComparison.Ordinal);
        // The database is at CurrentVersion (14 or later, e.g. 15 with #71's closing column); running migration 14 again
        // and then migrating to the current version changes no journal_line index and leaves the version where it was.
        Assert.True(KernelSchema.CurrentVersion >= 14, $"CurrentVersion {KernelSchema.CurrentVersion} must include migration 14.");
        Assert.EndsWith("\nversion " + KernelSchema.CurrentVersion, before, StringComparison.Ordinal);
        await KernelSchema.MigrateToAsync(source, 14, Ct);
        await KernelSchema.MigrateAsync(source, Ct);
        Assert.Equal(before, await SchemaAsync());

        // The kernel opens on it again and reads by cost object as before.
        await using var again = await PostgresKernel.CreateAsync(connection, [new CostObjectPgModule()], new PostgresKernelOptions(), Ct);
        var balance = await new ExplainService(again.Catalog, again).ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: new CostObjectRef(Order, "MO-1"))), Ct);
        Assert.Equal(25.00m, balance!.Amount);
    }

    [Fact]
    public async Task E94_on_a_large_WIP_account_a_cost_object_read_uses_the_journal_line_cost_object_index()
    {
        // 40 entries of 500 lines on 1520 (20,000 lines) spread over 400 orders and unreferenced lines; then ANALYZE.
        var commands = Enumerable.Range(0, 40).Select(i => Post(
            $"BULK-{i}",
            new CostObjectPgLine(Wip, 1.00m, Order, $"MO-{i * 10}", 50),
            new CostObjectPgLine(Wip, 1.00m, Order, $"MO-{(i * 10) + 1}", 50),
            new CostObjectPgLine(Wip, 1.00m, Times: 400),
            new CostObjectPgLine("4430", -500.00m))).ToArray();
        var (kernel, connection) = await KernelAsync(commands);
        await using var __ = kernel;
        await using var source = NpgsqlDataSource.Create(connection);
        await using (var analyze = source.CreateCommand("ANALYZE journal_line"))
        {
            await analyze.ExecuteNonQueryAsync(Ct);
        }

        await using var explain = source.CreateCommand(
            "EXPLAIN SELECT * FROM journal_line WHERE cost_object_kind = 'production-order' AND cost_object_id = 'MO-10'");
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                plan.Add(reader.GetString(0));
            }
        }

        Assert.True(plan.Any(p => p.Contains("journal_line_cost_object", StringComparison.Ordinal)), "The plan: " + string.Join("\n", plan));

        // And the kernel's own read gives the order's 50.00.
        var balance = await new ExplainService(kernel.Catalog, kernel).ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: new CostObjectRef(Order, "MO-10")), MaxEntries: 1), Ct);
        Assert.Equal((50.00m, 1), (balance!.Amount, balance.EntryCount));
    }
}
