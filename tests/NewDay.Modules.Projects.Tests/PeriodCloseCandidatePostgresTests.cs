using CsCheck;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.PeriodCloseCandidates;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md §7 (#318) on PostgreSQL: a change that makes a project a candidate between the
/// close's phases makes the close rerun and refuse (PC82), and the candidate rows rebuild identically on PC78's and PC81's
/// givens, also in a database written without them (PC83; erratum items 2 and 6: only §7's <c>projects.*</c> rows, and
/// no schema migration: the kernel folds a registered synchronous category <c>sync_projection</c> does not list before
/// its first command). Needs Docker.
/// </summary>
public sealed class PeriodCloseCandidatePostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static async Task RunAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    private static async Task<ExecutionResult> RunAsync(PostgresKernel kernel, Command[] commands)
    {
        ExecutionResult? last = null;
        foreach (var command in commands)
        {
            last = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(last.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {Json(last.Errors)}");
        }

        return last!;
    }

    // ---- PC82 ----------------------------------------------------------------------------------------------------------

    public enum Pc82Change
    {
        None,
        ApproveP2Time,
        CreateP3,
    }

    [Theory]
    [InlineData(Pc82Change.None)]
    [InlineData(Pc82Change.ApproveP2Time)]
    [InlineData(Pc82Change.CreateP3)]
    public async Task PC82_a_project_that_becomes_a_candidate_between_the_phases_makes_the_close_rerun_and_refuse(Pc82Change change)
    {
        // [SCENARIO] PC82: P-1 with WIP posted as of 30 Nov; P-2 idle (not a candidate) with time recorded on 12 Nov, not
        // approved. Between the close's phases another app server (a) approves P-2's time, or (b) creates P-3 fixed price
        // with F1 5000.00 dated 30 Nov. The close reruns and is refused project.wip-not-posted for P-2 in (a) and P-3 in
        // (b); without the change it commits.
        var connectionString = await postgres.CreateDatabaseAsync();
        var close = new ClosePeriod(Id(), Nov1);
        var p2Entry = Id();
        var attempts = new List<int>();
        await using var other = await PostgresKernel.CreateAsync(connectionString, AllModules(), cancellationToken: Ct);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != close.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0 && change != Pc82Change.None)
                {
                    await RunAsync(other, change == Pc82Change.ApproveP2Time
                        ? Approve(p2Entry)
                        : Fixed("P-3", new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov30)));
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        _ = await RunAsync(other,
        [
            .. Resources(), .. WipSetup(),
            Tm("P-1"), .. ApprovedTime("P-1", Nov3), Wip(Nov30, project: "P-1"),
            Tm("P-2"), Time(p2Entry, R1, Dev, Nov12, 2m, "Work", project: "P-2"),
        ]);
        var reruns = kernel.Reruns;

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.Equal(0, attempts[0]);
        if (change == Pc82Change.None)
        {
            Assert.True(result.Committed && result.Succeeded, $"Without the change the close commits: {Json(result.Errors)}");
            Assert.Equal(reruns, kernel.Reruns);
            return;
        }

        // The change touched only rows the close read (a candidate row), never a stream of P-2 or P-3 it had read before.
        Assert.True(kernel.Reruns > reruns, "The change between the phases must make the close rerun.");
        Assert.False(result.Committed, "The close was decided before the change and must not commit without seeing it.");
        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        var blocker = Assert.Single(result.Errors.Skip(1));
        Assert.Equal((ProjectErrors.WipNotPosted, change == Pc82Change.ApproveP2Time ? "P-2" : "P-3"), (blocker.Code, blocker.Args!["project"]));
    }

    // ---- PC83 ----------------------------------------------------------------------------------------------------------

    /// <summary>The rows of decision 19's categories, keyed by stream, with version and state.</summary>
    private static string Rows(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .Where(s => Categories.Contains(s.Key.Category))
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version, s.Value.State }));

    /// <summary>PC78's givens with PC79's invoice of F1 (1 Dec) and its credit memo (2 Dec).</summary>
    private static async Task GivenPc78AndPc79Async(PostgresKernel kernel)
    {
        _ = await RunAsync(kernel, [.. Resources(), .. PeriodCloseCandidateTests.Pc78Givens()]);
        var invoice = Invoice(await RunAsync(kernel, [InvoicePlan("P-5", Dec1, "F1")]));
        await RunAsync(kernel, CreditMemo(invoice.No, Dec2));
    }

    private static readonly string[] Pc78Blockers = ["P-1", "P-2", "P-3", "P-4", "P-5"];

    [Fact]
    public async Task PC83_rebuilding_the_projections_gives_the_rows_the_commits_wrote()
    {
        // [SCENARIO] PC83 (PostgreSQL, projects rows): RebuildProjectionsAsync gives every row of the five categories
        // identical (key, content, version) to what the commits wrote, and replay gives the same.
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenPc78AndPc79Async(kernel);
        var written = Rows(await kernel.StreamsAsync(Ct));
        foreach (var category in Categories)
        {
            Assert.Contains("\"" + category + "/", written, StringComparison.Ordinal);
        }

        _ = await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal(written, Rows(await kernel.StreamsAsync(Ct)));
        Assert.Equal(written, Rows(await kernel.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task PC83_rebuilding_the_projections_after_random_PC81_histories_gives_the_rows_the_commits_wrote()
    {
        // [PROPERTY] PC83 (PostgreSQL, PC81's givens, erratum item 2): a few random histories of PC81 (three projects of
        // random methods, then billing plan changes, time and expenses recorded, approved, rejected and reversed,
        // milestones completed, invoices and credit memos, WIP postings and moved setups), each in a database of its own;
        // RebuildProjectionsAsync and replay give every row of the five categories identical (key, content, version) to
        // what the commits wrote. A refused plan is part of the history (it writes nothing).
        var (histories, withRows) = (0, 0);
        await PeriodCloseCandidatePropertyTests.Histories.SampleAsync(
            async history =>
            {
                await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
                _ = await RunAsync(kernel, [.. Resources(), .. PeriodCloseCandidatePropertyTests.CompanyGivens()]);
                foreach (var plan in history)
                {
                    _ = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of([.. plan.DistinctBy(c => c.CommandId)]), Ct);
                }

                var written = Rows(await kernel.StreamsAsync(Ct));

                _ = await kernel.RebuildProjectionsAsync(Ct);

                Assert.Equal(written, Rows(await kernel.StreamsAsync(Ct)));
                Assert.Equal(written, Rows(await kernel.ReplayAsync(Ct)));
                histories++;
                withRows += written == "[]" ? 0 : 1;
            },
            iter: 4,
            threads: 1);
        Assert.True(histories >= 4, "Every sampled history ran.");
        Assert.True(withRows > 0, "At least one sampled history wrote candidate rows, so the comparison is not vacuous.");
    }

    /// <summary>How a database written by the previous version lacks the rows (erratum item 6).</summary>
    public enum Pc83Written
    {
        /// <summary>The rows are missing and <c>sync_projection</c> does not list the categories (the previous version never folded them).</summary>
        NotListed,

        /// <summary>The rows are missing and the categories are listed but marked for a refold.</summary>
        MarkedForRefold,
    }

    [Theory]
    [InlineData(Pc83Written.NotListed)]
    [InlineData(Pc83Written.MarkedForRefold)]
    public async Task PC83_a_database_written_without_the_rows_gets_them_before_its_first_command_and_the_close_sees_every_blocker(Pc83Written lacking)
    {
        // [SCENARIO] PC83 (restart, erratum item 6): a database written by the previous version (the five categories' rows
        // missing, and the categories either not listed in sync_projection or marked for a refold; no schema migration)
        // started with the new modules builds the rows before its first command, identical to what the commits wrote;
        // period.close November then gives the full scan's result (PC78: P-1 to P-5).
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct))
        {
            await GivenPc78AndPc79Async(before);
            written = Rows(await before.StreamsAsync(Ct));
        }

        await using (var db = NpgsqlDataSource.Create(database))
        {
            await using var remove = db.CreateCommand("DELETE FROM stream WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = Categories });
            _ = await remove.ExecuteNonQueryAsync(Ct);
            await using var mark = db.CreateCommand(lacking == Pc83Written.NotListed
                ? "DELETE FROM sync_projection WHERE category = ANY($1)"
                : "INSERT INTO sync_projection (category, built_at) SELECT unnest($1::text[]), '-infinity' ON CONFLICT (category) DO UPDATE SET built_at = '-infinity'");
            mark.Parameters.Add(new NpgsqlParameter { Value = Categories });
            _ = await mark.ExecuteNonQueryAsync(Ct);
        }

        await using var after = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        var close = await after.SimulateAsync(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.Equal(written, Rows(await after.StreamsAsync(Ct)));
        AssertBlocked(close, Nov30, Pc78Blockers);
        AssertBlocked(await after.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct), Nov30, Pc78Blockers);
        foreach (var category in Categories)
        {
            Assert.Contains("\"" + category + "/", written, StringComparison.Ordinal); // the comparison above is not vacuous
        }
    }
}
