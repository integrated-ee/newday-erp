using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Server;

namespace NewDay.DemoData.Tests;

/// <summary>
/// docs/specs/kernel-ids-audit.md section 3a (#627), KN9e: the kernel schema step that marks every synchronous projection
/// category for a refold, on the shipped module catalog and a realistic history. The database is a dev database the
/// server seeded (Demo OÜ), then the small manufacturing run on <c>local</c> (trading, manufacturing, bank, payroll and
/// month-end over three months). Its own database; needs Docker.
/// </summary>
public sealed class UpgradeRefoldTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every stream's version and state as canonical JSON, by stream id (the kernel tests' <c>Canon.Streams</c>, per row).</summary>
    private static SortedDictionary<string, string> Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => new(
        streams.ToDictionary(s => s.Key.ToString(), s => KernelJson.Canonical(new { s.Value.Version, s.Value.State })),
        StringComparer.Ordinal);

    /// <summary>Fails with the differing rows (at most 20) unless <paramref name="actual"/> equals <paramref name="expected"/>.</summary>
    private static void AssertSameRows(SortedDictionary<string, string> expected, SortedDictionary<string, string> actual, string what)
    {
        var differences = expected.Keys.Union(actual.Keys)
            .Order(StringComparer.Ordinal)
            .Where(k => expected.GetValueOrDefault(k) != actual.GetValueOrDefault(k))
            .ToArray();
        Assert.True(
            differences.Length == 0,
            $"{what}: {differences.Length} of {expected.Count} rows differ:\n" + string.Join("\n", differences.Take(20).Select(k =>
                $"{k}\n  expected {expected.GetValueOrDefault(k) ?? "(absent)"}\n  actual   {actual.GetValueOrDefault(k) ?? "(absent)"}")));
    }

    /// <summary>The shipped server's kernel on <paramref name="db"/>, as the embedded host builds it (not started: no worker writes).</summary>
    private static (Microsoft.AspNetCore.Builder.WebApplication App, PostgresKernel Kernel) ShippedKernel(DevDatabase db)
    {
        var app = ServerApp.Build(
        [
            "--environment=Development",
            $"--ConnectionStrings:{NewDay.Host.NewDayHost.DatabaseName}={db.ConnectionString}",
            "--ExchangeRates:UseFixed=true",
            .. db.HostArguments,
        ]);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        return (app, kernel);
    }

    [Fact]
    public async Task KN9e_the_upgrade_refold_of_every_sync_projection_of_the_shipped_modules_gives_exactly_the_committed_rows()
    {
        // [SCENARIO] KN9e: a database the shipped modules wrote (seed and the small manufacturing run); every
        // sync_projection category marked for a refold, as the schema-16 step does; the kernel started again with the
        // shipped catalog. The first-use build refolds every category from the log: the stored rows are exactly the
        // committed ones (version and canonical JSON), and equal a replay.
        var db = await DevDatabase.CreateAsync(postgres);
        var target = db.Target();
        try
        {
            (await TargetRun.RunAsync(LocalManufacturingRunFixture.LocalOptions(db, parallel: 8), target, Demo.Settings(), cancellationToken: Ct)).AssertComplete();
        }
        finally
        {
            await target.DisposeAsync();
        }

        SortedDictionary<string, string> committed;
        var first = ShippedKernel(db);
        await using (first.App)
        {
            var log = await first.Kernel.ReadLogAsync(Ct);
            var categories = log.Select(e => e.Stream.Category).Distinct().ToArray();
            foreach (var prefix in new[] { "sales", "purchas", "inventory", "manufacturing", "bank" })
            {
                Assert.True(
                    categories.Any(c => c.StartsWith(prefix, StringComparison.Ordinal)),
                    $"The history must hold events of {prefix}*; it has {string.Join(", ", categories.Order(StringComparer.Ordinal))}");
            }

            Assert.NotEmpty(await first.Kernel.ReadJournalAsync(Ct));
            committed = Streams(await first.Kernel.StreamsAsync(Ct));
        }

        var folded = await db.ScalarAsync<long>("SELECT count(*) FROM sync_projection");
        var foldedCategories = (await db.RowsAsync("SELECT category FROM sync_projection ORDER BY category")).Select(r => (string)r[0]!).ToArray();
        Assert.True(folded > 0, "The shipped modules register synchronous projections; sync_projection must list them.");
        var withRows = await db.ScalarAsync<long>("SELECT count(DISTINCT s.category) FROM stream s JOIN sync_projection p ON p.category = s.category");
        Assert.True(withRows > 0, "The history must give some synchronous projection rows, or the refold proves nothing.");
        Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM sync_projection WHERE built_at = '-infinity'"));

        // What the schema-16 step does to a database written before it.
        await using (var connection = new Npgsql.NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var mark = new Npgsql.NpgsqlCommand("UPDATE sync_projection SET built_at = '-infinity'", connection);
            Assert.Equal(folded, await mark.ExecuteNonQueryAsync(Ct));
        }

        var second = ShippedKernel(db);
        await using (second.App)
        {
            // The kernel's first use: the schema check and the first-use build of every marked category.
            var last = (await second.Kernel.ReadLogAsync(Ct))[^1].Stream;
            await second.Kernel.LoadAsync(last, Ct);

            // The refold ran: no category is still marked, and none was dropped.
            Assert.Equal(0L, await db.ScalarAsync<long>("SELECT count(*) FROM sync_projection WHERE built_at = '-infinity'"));
            Assert.Equal(foldedCategories, (await db.RowsAsync("SELECT category FROM sync_projection ORDER BY category")).Select(r => (string)r[0]!).ToArray());

            var stored = Streams(await second.Kernel.StreamsAsync(Ct));
            AssertSameRows(committed, stored, "The refold at the upgrade against the committed rows");
            AssertSameRows(stored, Streams(await second.Kernel.ReplayAsync(Ct)), "The stored rows after the upgrade against a replay");
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"KN9e: {folded} sync projection categories refolded, {withRows} with rows.");
    }
}
