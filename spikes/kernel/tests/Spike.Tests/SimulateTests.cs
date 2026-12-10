using Npgsql;
using PluginSpike.Policy;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.OwnTables;
using Spike.Simulate;

namespace Spike.Tests;

/// <summary>
/// Q8: a simulate runs the commit path (hooks with the Rust Extism plugin, CEL policy, handler,
/// phase 2) and rolls back. It must predict the commit and leave nothing behind.
/// </summary>
[Collection("postgres")]
public class SimulateTests(PostgresFixture pg)
{
    private static readonly Actor Agent = new(ActorKind.Agent, "agent-1", Autonomy.AutoRunWithNotice);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_simulate_predicts_its_commit_and_leaves_no_trace(bool background)
    {
        var db = await pg.Server.CreateDatabaseAsync("q8");
        var r = await SimulateBench.RunAsync(db, new SimulateOptions(Count: 40, Warmup: 5, Background: background));
        Assert.True(r.AllPassed, SimulateBench.ToText(r));
        Assert.Equal(40, r.Simulated);
        Assert.Equal(0, r.Refused);
        Assert.True(r.Simulate.Single(s => s.Step == "plugin (fresh instance)").Ms.Count == 40, "the plugin runs once per measured simulate");
        if (background) Assert.True(r.BackgroundCommitted > 0, "the background load committed nothing");
    }

    [Fact]
    public async Task A_simulate_refused_by_a_hook_leaves_no_trace()
    {
        var db = await pg.Server.CreateDatabaseAsync("q8");
        var seed = SeedData.Create();
        await using var path = new OwnTablesPath();
        await path.InitializeAsync(db, seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        using var stages = new SalesInvoiceStages(Agent);
        var command = new PostSalesInvoice(Guid.NewGuid(), seed.Customers[0].Id, SeedData.SalesSeries, seed.PostingDate, "EUR",
            [new InvoiceLine(Accounts.Revenue, 1, 100m, 0.5m, Dimensions.None)]);

        var outcome = await path.SimulateAsync(command, stages, new CommandTrace(), default);

        Assert.Equal(OutcomeStatus.Failed, outcome.Status);
        Assert.Equal("sales.unknown-vat-rate", outcome.ErrorCode);
        await using var conn = new NpgsqlConnection(db);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT (SELECT count(*) FROM command_log WHERE command_id = $1), (SELECT next_no FROM number_series WHERE code = 'SI')", conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = command.CommandId });
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        Assert.Equal(0, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt64(1));
    }

    [Fact]
    public async Task A_simulate_runs_the_deferred_balance_check_and_refuses_an_unbalanced_entry()
    {
        var db = await pg.Server.CreateDatabaseAsync("q8");
        var seed = SeedData.Create();
        await using var path = new OwnTablesPath(HotStreams.Optimistic, Sabotage.UnbalancedSalesInvoice);
        await path.InitializeAsync(db, seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        using var stages = new SalesInvoiceStages(Agent);
        var command = new PostSalesInvoice(Guid.NewGuid(), seed.Customers[0].Id, SeedData.SalesSeries, seed.PostingDate, "EUR",
            [new InvoiceLine(Accounts.Revenue, 2, 100m, 0.24m, Dimensions.None)]);
        var trace = new CommandTrace();

        var outcome = await path.SimulateAsync(command, stages, trace, default);

        Assert.Equal(OutcomeStatus.Failed, outcome.Status);
        Assert.Equal(OwnTablesPath.Unbalanced, outcome.ErrorCode);
        Assert.Equal(1, trace.Number);   // it got as far as drawing the number and writing the entry
        await using var conn = new NpgsqlConnection(db);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT (SELECT count(*) FROM command_log WHERE command_id = $1) + (SELECT count(*) FROM journal_entry WHERE command_id = $1), (SELECT next_no FROM number_series WHERE code = 'SI')", conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = command.CommandId });
        await using var reader = await cmd.ExecuteReaderAsync();
        await reader.ReadAsync();
        Assert.Equal(0, reader.GetInt64(0));
        Assert.Equal(1, reader.GetInt64(1));
    }

    [Fact]
    public void The_policy_requires_approval_for_an_agent_invoice_over_5000_and_the_plugin_reads_through_the_snapshot()
    {
        using var stages = new SalesInvoiceStages(Agent);
        var customer = Guid.NewGuid();
        PostSalesInvoice Invoice(decimal price) => new(Guid.NewGuid(), customer, SeedData.SalesSeries, new DateOnly(2026, 10, 31), "EUR",
            [new InvoiceLine(Accounts.Revenue, 1, price, 0.24m, Dimensions.None)]);
        var snapshot = new Snapshot([new ReadResult(Read.Party(customer, forWrite: false), [7, "Customer 1"])]);

        Assert.Null(stages.Run(Invoice(5_000m), snapshot));
        Assert.Equal((0, 1), (stages.RequireApproval, stages.Allowed));
        Assert.Null(stages.Run(Invoice(5_000.01m), snapshot));
        Assert.Equal((1, 1), (stages.RequireApproval, stages.Allowed));
        Assert.Equal(0, stages.UnexpectedPluginReads);

        // A customer the snapshot does not have is not found by the plugin either.
        var empty = new Snapshot([new ReadResult(Read.Party(customer, forWrite: false), null)]);
        Assert.Equal("plugin.invalid:PARTY_NOT_FOUND", stages.Run(Invoice(10m), empty));
    }
}
