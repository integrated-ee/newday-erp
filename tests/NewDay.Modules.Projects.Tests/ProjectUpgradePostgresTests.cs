using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services open question 16, upgrade path (#286, orchestrator decisions after review; needs Docker): a database
/// that still holds rows of the retired <c>projects.entries</c> projection loses them on the kernel's first use, so its
/// stored state equals the state replayed from its log; and the project ledger (with its credit memos) rebuilt from the
/// log equals the ledger folded commit by commit and gives the same WIP.
/// </summary>
public sealed class ProjectUpgradePostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private const string RetiredCategory = "projects.entries";

    /// <summary>The retired full index as a database from before #286 stored it: every recorded entry of a project.</summary>
    public sealed record LegacyEntryIndex(string ProjectCode, IReadOnlyList<Guid> EntryIds);

    /// <summary>Registers the retired category, as the projects module did before #286.</summary>
    private sealed class LegacyEntryIndexModule : IModule
    {
        public string Name => "legacy-entry-index";

        public void Register(IModuleBuilder builder) =>
            builder.SyncProjection<ProjectTimeRecorded, LegacyEntryIndex>(
                RetiredCategory,
                (stream, e) => stream.Key[..stream.Key.IndexOf(':', StringComparison.Ordinal)] + ":" + e.ProjectCode,
                (row, e) => new LegacyEntryIndex(e.ProjectCode, [.. row?.EntryIds ?? [], e.EntryId]));
    }

    private static async Task ExecuteAllAsync(PostgresKernel pg, IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static async Task<long> RetiredRowsAsync(string connectionString)
    {
        await using var db = NpgsqlDataSource.Create(connectionString);
        await using var count = db.CreateCommand("SELECT count(*) FROM stream WHERE category = $1");
        count.Parameters.Add(new NpgsqlParameter { Value = RetiredCategory });
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }));

    [Fact]
    public async Task Rows_of_a_projection_no_longer_registered_are_removed_on_first_use_and_stored_state_equals_replayed()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(database, [.. AllModules(), new LegacyEntryIndexModule()], cancellationToken: Ct))
        {
            await ExecuteAllAsync(before, [.. Resources(), NewWeb1(), .. RecordMonth()]);
        }

        // The database from before holds the retired rows (the comparison below must not be vacuous).
        Assert.Equal(1L, await RetiredRowsAsync(database));

        await using var after = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        await ExecuteAllAsync(after, [ApproveMonth()]);

        Assert.Equal(0L, await RetiredRowsAsync(database));
        Assert.Equal(Canon(await after.ReplayAsync(Ct)), Canon(await after.StreamsAsync(Ct)));
        // The upgraded database still works from its history: the month bills as J32.
        var bill = await after.ExecuteAsync(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)), Ct);
        Assert.Equal(1529.65m, Assert.Single(Events<ProjectInvoiced>(bill)).Net);
    }

    [Fact]
    public async Task A_ledger_rebuilt_from_the_log_equals_the_one_folded_commit_by_commit_and_gives_the_same_WIP()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await ExecuteAllAsync(pg, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. WipSetup(), Wip(Nov3)]);

        // Before any credit memo the ledger's credits are an empty list built from the log, not a null fallback.
        var uncredited = (ProjectLedgerState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Ledger(Company, Web1), Ct))?.State;
        Assert.NotNull(uncredited);
        Assert.NotNull(uncredited.Credits);
        Assert.Empty(uncredited.Credits);

        // SI-1 (20 Nov) bills the month, SC-1 (2 Dec) credits it.
        await ExecuteAllAsync(pg, [InvoiceTm(Nov30, Nov20), CreditMemo("SI-1", Dec2)]);
        var ledger = ProjectStreams.Ledger(Company, Web1);
        var folded = await pg.GetStateAsync(TestContexts.Default.Tenant, ledger, Ct);
        var foldedState = Assert.IsType<ProjectLedgerState>(folded?.State);
        Assert.Equal(new ProjectInvoiceCredit("SI-1", "SC-1", Dec2), Assert.Single(foldedState.Credits ?? []));
        var wipBefore = await WipAsync(pg);

        await pg.RebuildProjectionsAsync(Ct);

        var rebuilt = await pg.GetStateAsync(TestContexts.Default.Tenant, ledger, Ct);
        Assert.Equal(Json(new { folded!.Version, folded.State }), Json(new { rebuilt?.Version, rebuilt?.State }));
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));
        var wipAfter = await WipAsync(pg);
        Assert.Equal(wipBefore, wipAfter);
        // As of 30 Nov the month was invoiced (SC-1 is after it); as of 31 Dec it is WIP again.
        Assert.Equal((0m, 1529.65m), wipAfter);
    }

    /// <summary>The WIP of WEB-1 as of 30 Nov and 31 Dec, simulated (a simulation writes nothing).</summary>
    private static async Task<(decimal Nov30, decimal Dec31)> WipAsync(PostgresKernel pg)
    {
        async Task<decimal> AsOf(DateOnly asOf)
        {
            var simulated = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(Wip(asOf)), Ct);
            Assert.True(simulated.Succeeded, Json(simulated.Errors));
            return Assert.Single(Events<ProjectWipPosted>(simulated)).Wip;
        }

        return (await AsOf(Nov30), await AsOf(Dec31));
    }
}
