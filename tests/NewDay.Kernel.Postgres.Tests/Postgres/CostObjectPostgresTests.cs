using Npgsql;
using NewDay.Kernel.Postgres;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

[ContractName("costobject-pg.post")]
public sealed record PostCostObjectPg(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<CostObjectPgLine> Lines) : Command(CommandId);

/// <summary>One entry in <see cref="PostCostObjectPgMany"/>.</summary>
public sealed record CostObjectPgEntry(string DocumentNo, IReadOnlyList<CostObjectPgLine> Lines);

[ContractName("costobject-pg.post-many")]
public sealed record PostCostObjectPgMany(Guid CommandId, DateOnly PostingDate, IReadOnlyList<CostObjectPgEntry> Entries) : Command(CommandId);

/// <summary>A test line: account, amount and cost object (kind and id both null for none), repeated <paramref name="Times"/> times.</summary>
public sealed record CostObjectPgLine(string Account, decimal Amount, string? Kind = null, string? Id = null, int Times = 1);

/// <summary>An internal bookkeeping row for testing <see cref="IKernelHistory.ReadLatestRecordVersionAsync"/>.</summary>
public sealed record CostObjectPgInternal(int Count);

[ContractName("costobject-pg.bump")]
public sealed record BumpCostObjectPgInternal(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Posts exactly the lines given, with their cost objects.</summary>
public sealed class CostObjectPgModule : IModule
{
    public const string InternalCategory = "costobject-pg.internal";
    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "costobject-pg";

    public void Register(IModuleBuilder builder) =>
        builder
            .InternalRecord<CostObjectPgInternal>(InternalCategory)
            .Handle<PostCostObjectPg>((c, _) => Decision.Post(Entry(c.PostingDate, c.DocumentNo, c.Lines)))
            .Handle<PostCostObjectPgMany>((c, _) => c.Entries.Aggregate(Decision.None, (d, e) => d.AndPost(Entry(c.PostingDate, e.DocumentNo, e.Lines))))
            .Handle<BumpCostObjectPgInternal>((c, reads) =>
            {
                var stream = StreamId.For(InternalCategory, c.Key);
                var current = reads.Get<CostObjectPgInternal>(stream);
                return Decision.Save(stream, new CostObjectPgInternal((current?.Count ?? 0) + 1));
            });

    private static JournalEntry Entry(DateOnly postingDate, string documentNo, IReadOnlyList<CostObjectPgLine> lines) =>
        new(
            postingDate,
            lines.SelectMany(l => Enumerable.Repeat(l, l.Times)).Select(l => new JournalLine(
                l.Account, new Money(l.Amount, Eur), Dimensions.None, CostObject: l.Kind is null ? null : new CostObjectRef(l.Kind, l.Id!))),
            documentNo);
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

    private async Task<(PostgresKernel Kernel, string Connection)> KernelAsync(params Command[] commands)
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

    [Fact]
    public async Task Issue539_explain_with_command_id_returns_only_that_commands_entries_totals_and_pages()
    {
        var batch = new PostCostObjectPgMany(
            Guid.NewGuid(),
            Nov2,
            [
                new CostObjectPgEntry("CMD-1", [new(Wip, 12.00m, Order, "MO-1"), new("4430", -12.00m)]),
                new CostObjectPgEntry("CMD-2", [new(Wip, 18.00m, Order, "MO-1"), new("4430", -18.00m)]),
                new CostObjectPgEntry("CMD-3", [new(Wip, -4.00m, Order, "MO-1"), new("1530", 4.00m)]),
            ]);
        var (kernel, _) = await KernelAsync([.. History(), batch]);
        await using var __ = kernel;
        var explain = new ExplainService(kernel.Catalog, kernel);

        var full = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CommandId: batch.CommandId)), Ct);
        Assert.Equal((26.00m, 3), (full!.Amount, full.EntryCount));
        Assert.Equal(new[] { "CMD-1", "CMD-2", "CMD-3" }, full.Entries.Select(e => e.DocumentNo).ToArray());

        // Paging with After: 2, then 1.
        var page1 = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CommandId: batch.CommandId), MaxEntries: 2), Ct);
        Assert.True(page1!.Truncated);
        Assert.Equal(new[] { "CMD-1", "CMD-2" }, page1.Entries.Select(e => e.DocumentNo).ToArray());
        var page2 = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CommandId: batch.CommandId), MaxEntries: 2, After: page1.Entries[^1].Sequence), Ct);
        Assert.False(page2!.Truncated);
        Assert.Equal(new[] { "CMD-3" }, page2.Entries.Select(e => e.DocumentNo).ToArray());

        IKernelHistory history = kernel;
        var totals = await history.SummarizeEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CommandId: batch.CommandId), Ct);
        Assert.Equal((3, 26.00m), (totals.EntryCount, totals.Amount));
        var p1 = await history.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CommandId: batch.CommandId), 2, null, Ct);
        var p2 = await history.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(Account: Wip, CommandId: batch.CommandId), 2, p1[^1].Sequence, Ct);
        Assert.Equal(new[] { "CMD-1", "CMD-2", "CMD-3" }, p1.Concat(p2).Select(e => e.Entry.DocumentNo).ToArray());

        // An unknown command id matches nothing.
        var none = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CommandId: Guid.NewGuid())), Ct);
        Assert.Equal((0m, 0), (none?.Amount ?? 0m, none?.EntryCount ?? 0));
    }

    [Fact]
    public async Task Issue539_read_latest_record_version_on_postgres_returns_zero_when_absent_and_latest_after_saves()
    {
        var (kernel, _) = await KernelAsync();
        await using var __ = kernel;
        var stream = StreamId.For(CostObjectPgModule.InternalCategory, "k-1");
        var explain = new ExplainService(kernel.Catalog, kernel);

        Assert.Equal(0L, await kernel.ReadLatestRecordVersionAsync(Ctx.Tenant, stream, Ct));
        Assert.Equal(0L, (await explain.GetHistoryAsync(Ctx, new HistoryRequest(stream), Ct)).Version);

        Assert.True((await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new BumpCostObjectPgInternal(Guid.NewGuid(), "k-1")), Ct)).Committed);
        Assert.True((await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new BumpCostObjectPgInternal(Guid.NewGuid(), "k-1")), Ct)).Committed);

        Assert.Equal(2L, await kernel.ReadLatestRecordVersionAsync(Ctx.Tenant, stream, Ct));
        var history = await explain.GetHistoryAsync(Ctx, new HistoryRequest(stream), Ct);
        Assert.Equal(2L, history.Version);
        Assert.Empty(history.Changes);
    }

    [Fact]
    public async Task Issue538_without_cost_object_explain_and_O1_cost_object_balances_on_postgres()
    {
        var (kernel, _) = await KernelAsync(History());
        await using var __ = kernel;
        var explain = new ExplainService(kernel.Catalog, kernel);

        // History(): GJ-1 posts 100.00 to 1520 without cost object; MO-1 posts 10+20-5=25.00; MO-2 posts 7.00 (total 132.00).
        var unref = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, WithoutCostObject: true)), Ct);
        Assert.Equal((100.00m, 1), (unref!.Amount, unref.EntryCount));
        Assert.Equal(new[] { "GJ-1" }, unref.Entries.Select(e => e.DocumentNo).ToArray());

        // Combining CostObject and WithoutCostObject is refused.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Wip, CostObject: new CostObjectRef(Order, "MO-1"), WithoutCostObject: true)), Ct));

        // O(1) cost-object balances table matches referenced = 32.00, unreferenced = 100.00, total = 132.00.
        var balances = await explain.AccountCostObjectBalancesAsync(Ctx, [Wip, "4430", "9999"], Ct);
        Assert.Equal(new AccountCostObjectBalance(Wip, 32.00m, 100.00m), balances[Wip]);
        Assert.Equal(132.00m, balances[Wip].Total);
        Assert.Equal(new AccountCostObjectBalance("4430", 0m, -37.00m), balances["4430"]);
        Assert.Equal(new AccountCostObjectBalance("9999", 0m, 0m), balances["9999"]);

        // RebuildAccountBalancesAsync preserves account_cost_object_balance identically.
        await kernel.RebuildAccountBalancesAsync(Ct);
        var rebuilt = await explain.AccountCostObjectBalancesAsync(Ctx, [Wip], Ct);
        Assert.Equal(new AccountCostObjectBalance(Wip, 32.00m, 100.00m), rebuilt[Wip]);
    }
}
