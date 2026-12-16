using System.Globalization;
using Npgsql;
using NewDay.Kernel.Testing;
using Testcontainers.PostgreSql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #318, docs/specs/slice-4/period-close.md §6, PostgreSQL only: PC75 (a plan refused for its footprint is answered from
/// phase 1 on every server and takes no advisory lock, also on a hot stream; a plan re-decided after a conflict that now
/// exceeds the limit is refused) and PC76 (decision 18: a full shared lock table refuses the plan
/// <c>kernel.locks-exhausted</c> instead of throwing SQLSTATE 53200).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PlanFootprintPostgresTests(PostgresServer server)
{
    private const int Limit = 20;

    private static Guid Id() => Guid.NewGuid();

    /// <summary>Which plans the hooks saw, by plan id.</summary>
    private sealed class HookLog
    {
        public HashSet<Guid> BetweenPhases { get; } = [];

        public HashSet<Guid> BeforeCommit { get; } = [];

        public Func<CommandPlan, int, CancellationToken, Task>? Between { get; set; }

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                lock (BetweenPhases)
                {
                    BetweenPhases.Add(plan.PlanId);
                }

                if (Between is { } between)
                {
                    await between(plan, attempt, ct);
                }
            },
            BeforeCommit = (plan, _, _) =>
            {
                lock (BeforeCommit)
                {
                    BeforeCommit.Add(plan.PlanId);
                }

                return Task.CompletedTask;
            },
        };
    }

    /// <summary>The advisory locks held in this database by sessions other than <paramref name="connection"/>'s.</summary>
    private static async Task<long> AdvisoryLocksAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
            WHERE locktype = 'advisory' AND granted AND pid <> pg_backend_pid()
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """,
            connection);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Samples the advisory locks of the database until cancelled and returns the largest count seen.</summary>
    private static Task<long> SamplePeakLocksAsync(string database, CancellationToken stop) => Task.Run(async () =>
    {
        var peak = 0L;
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                peak = Math.Max(peak, await AdvisoryLocksAsync(connection, CancellationToken.None));
            }
            catch (PostgresException)
            {
                // A full lock table may refuse the sampler too; keep sampling.
            }
        }

        return peak;
    });

    /// <summary>Creates a database on a container started by the test and returns its connection string.</summary>
    private static async Task<string> CreateDatabaseAsync(PostgreSqlContainer container, int? maxPoolSize = null)
    {
        var name = "t_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(container.GetConnectionString()))
        {
            await connection.OpenAsync(Ct);
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await create.ExecuteNonQueryAsync(Ct);
        }

        var builder = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name, ConnectionIdleLifetime = 2, ConnectionPruningInterval = 1 };
        if (maxPoolSize is { } size)
        {
            builder.MaxPoolSize = size;
        }

        return builder.ConnectionString;
    }

    /// <summary>
    /// PC75 on one database: <c>toy.read-many</c> n = 20 (footprint 20 + its output + the kernel's own read) is refused
    /// from phase 1: neither hook runs for it, no advisory lock is seen while it runs, and the next command commits.
    /// Returns the refusal's errors as JSON, to compare between servers.
    /// </summary>
    private static async Task<string> AssertRefusedWithoutLocksAsync(string database, bool hot)
    {
        var log = new HookLog();
        await using var other = await PostgresKernel.CreateAsync(database, [new FootprintToyModule()], new PostgresKernelOptions { MaxPlanFootprint = Limit }, Ct);
        await using var kernel = await PostgresKernel.CreateAsync(
            database,
            [new FootprintToyModule()],
            new PostgresKernelOptions { MaxPlanFootprint = Limit, Hooks = log.Hooks, HotStreams = HotStreamMode.LockFirst, HotStreamWindow = TimeSpan.FromMinutes(5) },
            Ct);
        await other.GivenAsync(new Touch(Id(), 1));

        if (hot)
        {
            // A read-set conflict on toy.s/1 makes it hot: another server touches it between our phases.
            var reader = new ReadMany(Id(), 1);
            log.Between = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == reader.CommandId && attempt == 0)
                {
                    await other.GivenAsync(new Touch(Id(), 1));
                }
            };
            var reruns = kernel.Reruns;
            var conflicted = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(reader), Ct);
            Assert.True(conflicted.Committed, Canon.Json(conflicted.Errors));
            Assert.True(kernel.Reruns > reruns, "The competing touch must have made the read rerun, or toy.s/1 never became hot.");
            log.Between = null;
        }

        var lockFirst = kernel.LockFirstPlans;
        var big = new ReadMany(Id(), 20);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sampler = SamplePeakLocksAsync(database, stop.Token);
        var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(big with { CommandId = Id() }), Ct);
        var refused = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(big), Ct);
        await stop.CancelAsync();
        var peak = await sampler;

        PlanFootprintScenarios.AssertTooLarge(refused, Limit, "toy.read-many");
        PlanFootprintScenarios.AssertTooLarge(simulated, Limit, "toy.read-many");
        Assert.DoesNotContain(big.CommandId, log.BetweenPhases);
        Assert.DoesNotContain(big.CommandId, log.BeforeCommit);
        Assert.Equal(0, peak);
        Assert.Equal(lockFirst, kernel.LockFirstPlans); // Lock-first never ran for it.
        Assert.Equal(0, (await kernel.LoadAsync(FootprintToyModule.Out(big.CommandId), Ct)).Version);

        var next = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ReadMany(Id(), 3)), Ct);
        Assert.True(next.Committed, $"The next command commits normally: {Canon.Json(next.Errors)}");
        return Canon.Json(refused.Errors);
    }

    [Fact]
    public async Task PC75_a_plan_over_the_footprint_is_answered_from_phase_one_without_a_lock_whatever_the_server_settings()
    {
        // [SCENARIO] PC75: limit 20; toy.read-many n = 20 on a server with max_locks_per_transaction 64 (the shared test
        // server: the image's default) and on one with 1,000, and with toy.s/1 hot (lock-first): the same refusal on every
        // server; BetweenPhases and BeforeCommit never run for it; the pg_locks sampler sees no advisory lock while the
        // call runs; the next command commits normally. Two settings are enough: the claim is that the outcome does not
        // depend on them, and 64 against 1,000 is the spread between a default and a raised production server.
        var onDefault = await AssertRefusedWithoutLocksAsync(await server.CreateDatabaseAsync(), hot: false);
        var onDefaultHot = await AssertRefusedWithoutLocksAsync(await server.CreateDatabaseAsync(), hot: true);

        var raised = await PostgresFixture.StartServerAsync(b => b.WithCommand("-c", "max_locks_per_transaction=1000"));
        await using (raised)
        {
            var onRaised = await AssertRefusedWithoutLocksAsync(await CreateDatabaseAsync(raised), hot: false);
            Assert.Equal(onDefault, onRaised);
        }

        Assert.Equal(onDefault, onDefaultHot);
    }

    [Fact]
    public async Task PC75_a_plan_re_decided_after_a_conflict_that_now_exceeds_the_limit_is_refused_and_writes_nothing()
    {
        // [SCENARIO] Decision 17 "Deterministic": a plan decided under the limit in phase 1 whose re-decision after a
        // conflict reads more (another server added 15 names to the list it reads between the phases) is refused
        // kernel.plan-too-large and rolled back; the next command commits.
        var database = await server.CreateDatabaseAsync();
        var log = new HookLog();
        await using var other = await PostgresKernel.CreateAsync(database, [new FootprintToyModule()], null, Ct);
        await using var kernel = await PostgresKernel.CreateAsync(database, [new FootprintToyModule()], new PostgresKernelOptions { MaxPlanFootprint = Limit, Hooks = log.Hooks }, Ct);
        await other.GivenAsync(new ListAdd(Id(), "L", [.. Enumerable.Range(1, 10)]));
        var read = new ReadListed(Id(), "L");
        log.Between = async (plan, attempt, ct) =>
        {
            if (plan.PlanId == read.CommandId && attempt == 0)
            {
                await other.GivenAsync(new ListAdd(Id(), "L", [.. Enumerable.Range(11, 15)]));
            }
        };

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(read), Ct);

        Assert.Contains(read.CommandId, log.BetweenPhases); // Phase 1 accepted it: 10 names were under the limit.
        PlanFootprintScenarios.AssertTooLarge(result, Limit, "toy.read-listed");
        Assert.DoesNotContain(read.CommandId, log.BeforeCommit);
        Assert.Equal(0, (await kernel.LoadAsync(FootprintToyModule.Out(read.CommandId), Ct)).Version);
        var next = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ReadMany(Id(), 3)), Ct);
        Assert.True(next.Committed, Canon.Json(next.Errors));
    }

    [Fact]
    public async Task PC76_a_full_shared_lock_table_refuses_the_plan_locks_exhausted_instead_of_throwing_53200()
    {
        // [SCENARIO] PC76 (decision 18): a server of its own whose shared lock table is smaller than the plan needs
        // (max_locks_per_transaction 10, max_connections 20: a table of a few hundred locks; the kernel's pool sized to
        // fit), the default footprint limit. Control: a plain transaction taking 3,000 advisory locks fails with 53200.
        // toy.read-many n = 3,000 (under the limit) is refused kernel.locks-exhausted (field null, rule lock-table-full,
        // args command toy.read-many and locks, the plan's lock count); nothing written; nothing thrown; executing it
        // again with the same ids runs again and gets the same refusal; a small command then commits. 3,000 is the
        // spec's figure: far over the table, far under the default limit of 5,000.
        var small = await PostgresFixture.StartServerAsync(b => b.WithCommand("-c", "max_locks_per_transaction=10", "-c", "max_connections=20"));
        await using var _ = small;
        var database = await CreateDatabaseAsync(small, maxPoolSize: 8);

        await using (var control = new NpgsqlConnection(database))
        {
            await control.OpenAsync(Ct);
            await using var transaction = await control.BeginTransactionAsync(Ct);
            await using var lockMany = new NpgsqlCommand("SELECT count(pg_advisory_xact_lock_shared(i)) FROM generate_series(1, 3000) AS i", control, transaction);
            var error = await Assert.ThrowsAsync<PostgresException>(() => lockMany.ExecuteScalarAsync(Ct));
            Assert.Equal("53200", error.SqlState);
        }

        await using var kernel = await PostgresKernel.CreateAsync(database, [new FootprintToyModule()], null, Ct);
        var plan = CommandPlan.Of(new ReadMany(Id(), 3_000));
        var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(new ReadMany(Id(), 3_000)), Ct);
        Assert.True(simulated.Succeeded, $"The simulation takes no lock and is under the default limit: {Canon.Json(simulated.Errors)}");
        var needed = PlanFootprintScenarios.Names(simulated).Count;

        foreach (var attempt in new[] { "first", "retry with the same ids" })
        {
            var result = await kernel.ExecuteAsync(Ctx, plan, Ct); // Throws (and fails the test) on a raw 53200.

            Assert.False(result.Committed, $"{attempt}: the plan's locks do not fit the server's lock table.");
            Assert.False(result.Duplicate, $"{attempt}: the refusal is not stored as the plan's result.");
            var error = Assert.Single(result.Errors);
            Assert.Equal(KernelErrorCodes.LocksExhausted, error.Code);
            Assert.Null(error.Field);
            Assert.Equal("lock-table-full", error.Rule);
            Assert.Null(error.Suggestion);
            Assert.Equal(
                Canon.Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["command"] = "toy.read-many", ["locks"] = needed.ToString(CultureInfo.InvariantCulture) }),
                Canon.Json(error.Args));
            Assert.Equal(0, (await kernel.LoadAsync(FootprintToyModule.Out(plan.PlanId), Ct)).Version);
        }

        Assert.Empty(await kernel.ReadLogAsync(Ct));
        var next = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ReadMany(Id(), 3)), Ct);
        Assert.True(next.Committed, $"A small command commits after the refusal: {Canon.Json(next.Errors)}");
    }
}
