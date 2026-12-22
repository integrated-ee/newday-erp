using System.Text.RegularExpressions;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #786: a commit loads the period calendar only for a plan that posts. The posting rule (K8, no postings into closed
/// periods) must hold for every plan with an entry, wherever in the plan the entry comes from and whenever it first
/// appears. Shared part, on both kernels.
/// </summary>
public abstract class CalendarNeedScenarios(IKernelFactory factory)
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static Guid Id() => Guid.NewGuid();

    private async Task<IKernelUnderTest> NovemberClosedAsync()
    {
        var kernel = await factory.StartAsync(new ToyModule(), new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Nov1, new DateOnly(2026, 11, 30)), new ClosePeriod(Id(), Nov1));
        return kernel;
    }

    [Fact]
    public async Task A_plan_without_entries_commits_whatever_the_calendar_says()
    {
        // [SCENARIO] #786: November is closed; opening accounts and setting a fee post nothing, so they simulate and commit.
        await using var kernel = await NovemberClosedAsync();
        Command[] commands = [new OpenAccount(Id(), "A", "Alice"), new SetFee(Id(), 1m), new OpenAccount(Id(), "B", "Bob")];

        var simulated = await kernel.SimulateAsync(commands);
        var result = await kernel.ExecuteAsync(commands);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Steps(result), Canon.Steps(simulated));
        Assert.Empty(await kernel.JournalAsync());
        Assert.DoesNotContain(result.Steps.SelectMany(s => s.Reads), r => r.Stream == Periods.Calendar(Ctx.Company));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task A_plan_whose_last_step_alone_posts_into_a_closed_period_is_refused_as_a_whole(int stepsBefore)
    {
        // [SCENARIO] #786 with K8 and plan atomicity: the steps before it post nothing. The refusal is the last step's, and
        // nothing of the plan is written; the simulation says the same.
        await using var kernel = await NovemberClosedAsync();
        Command[] commands =
        [
            .. Enumerable.Range(0, stepsBefore).Select(i => new OpenAccount(Id(), FormattableString.Invariant($"A{i}"), "Account")),
            new PostDocument(Id(), "D1", new DateOnly(2026, 11, 5), 10m),
        ];
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(commands);
        var result = await kernel.ExecuteAsync(commands);

        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(result.Errors).Code);
        Assert.Equal("D1", Assert.IsType<PostDocument>(result.Steps[^1].Command).DocumentId);
        Assert.Equal(Canon.Json(simulated.Errors), Canon.Json(result.Errors));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }
}

/// <summary>In memory.</summary>
public sealed class InMemoryCalendarNeedScenarios() : CalendarNeedScenarios(new InMemoryKernelFactory());

/// <summary>On PostgreSQL.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresCalendarNeedScenarios(PostgresServer server) : CalendarNeedScenarios(new PostgresKernelFactory(server));

/// <summary>Where a plan's only entry, dated 5 Nov, comes from.</summary>
public enum EntryFrom
{
    /// <summary>The second step's handler; the first step posts nothing.</summary>
    LaterStep,

    /// <summary>A contributor to a handler that posts nothing.</summary>
    Contributor,

    /// <summary>The command a synchronous reactor follows up with.</summary>
    FollowUp,

    /// <summary>The second decision only: the first one posts nothing, as the fee it read was 0.</summary>
    SecondDecision,
}

/// <summary>
/// #786 on PostgreSQL: the calendar of a posting plan is read and locked under the locks of phase 2, also when the entry
/// comes only from a later step, a contributor, a reactor's follow-up, or a second decision.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CalendarRaceTests(PostgresServer server) : IAsyncDisposable
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    private static Guid Id() => Guid.NewGuid();

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private static IModule[] Modules(EntryFrom from) => from switch
    {
        EntryFrom.Contributor => [new ToyModule(), new LedgerModule(), new FeePostingModule()],
        EntryFrom.FollowUp => [new ToyModule(), new LedgerModule(), new WelcomeBonusModule()],
        _ => [new ToyModule(), new LedgerModule()],
    };

    private static CommandPlan PlanOf(EntryFrom from, int round) => from switch
    {
        EntryFrom.LaterStep => CommandPlan.Of(new OpenAccount(Id(), "N" + round, "New"), new PostDocument(Id(), "D" + round, new DateOnly(2026, 11, 5), 10m)),
        EntryFrom.Contributor => CommandPlan.Of(new SetFee(Id(), 3m + round)),
        EntryFrom.FollowUp => CommandPlan.Of(new OpenAccount(Id(), "N" + round, "New")),
        _ => CommandPlan.Of(new Transfer(Id(), "A", "B", 1m)),
    };

    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync(EntryFrom from, HotStreamMode mode, KernelTestHooks? hooks = null)
    {
        var database = await server.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(database, Modules(from), null, Ct);
        _kernels.Add(other);
        var kernel = await PostgresKernel.CreateAsync(
            database,
            Modules(from),
            new PostgresKernelOptions { Hooks = hooks ?? _interference.Hooks, HotStreams = mode, HotStreamWindow = TimeSpan.FromMinutes(5) },
            Ct);
        _kernels.Add(kernel);
        if (from == EntryFrom.SecondDecision)
        {
            await other.GivenAsync(new OpenAccount(Id(), "A", "A"), new OpenAccount(Id(), "B", "B"), new Deposit(Id(), "A", 100m));
        }

        return (kernel, other);
    }

    private static async Task<string> BusinessStateAsync(PostgresKernel kernel) =>
        Canon.Json(await kernel.ReadJournalAsync(Ct)) + Canon.Streams(await kernel.StreamsAsync(Ct));

    public static TheoryData<EntryFrom, bool, HotStreamMode> ClosedBetweenThePhases
    {
        get
        {
            var data = new TheoryData<EntryFrom, bool, HotStreamMode>();
            foreach (var from in Enum.GetValues<EntryFrom>())
            {
                foreach (var hadCalendar in new[] { true, false })
                {
                    data.Add(from, hadCalendar, HotStreamMode.Optimistic);
                    data.Add(from, hadCalendar, HotStreamMode.LockFirst);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ClosedBetweenThePhases))]
    public async Task A_period_closed_between_the_phases_refuses_the_plan_wherever_its_entry_comes_from(EntryFrom from, bool hadCalendar, HotStreamMode mode)
    {
        // [SCENARIO] #786 with K8 under concurrency: the plan is decided while 5 Nov may be posted on (November open, or a
        // company without a calendar, which is not restricted). Before its locks another server closes November (creating it
        // first where there was no calendar). The plan is refused period.closed and writes nothing. Once November is open
        // again the same happens a second time; under LockFirst the streams are hot by then.
        var (kernel, other) = await StartAsync(from, mode);
        if (hadCalendar)
        {
            await other.GivenAsync(new OpenPeriod(Id(), Nov1, Nov30));
        }

        for (var round = 0; round < 2; round++)
        {
            var thisRound = round;
            var plan = PlanOf(from, round);
            var before = "";
            _interference.Target = plan.PlanId;
            _interference.Action = async _ =>
            {
                if (!hadCalendar && thisRound == 0)
                {
                    await other.GivenAsync(new OpenPeriod(Id(), Nov1, Nov30));
                }

                if (from == EntryFrom.SecondDecision)
                {
                    await other.GivenAsync(new SetFee(Id(), 2m + thisRound)); // Now the transfer posts a fee.
                }

                await other.GivenAsync(new ClosePeriod(Id(), Nov1));
                before = await BusinessStateAsync(other);
            };

            var result = await kernel.ExecuteAsync(Ctx, plan, Ct);

            Assert.True(before.Length > 0, "The other server must have closed November between the phases.");
            Assert.False(result.Committed, $"Round {round}: an entry of 5 Nov was committed into closed November.");
            Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(result.Errors).Code);
            Assert.Equal(before, await BusinessStateAsync(kernel));

            // Control: the same kind of plan commits, and posts, while November is open.
            await other.GivenAsync(new ReopenPeriod(Id(), Nov1));
            var entries = (await kernel.ReadJournalAsync(Ct)).Count;
            var open = await kernel.ExecuteAsync(Ctx, PlanOf(from, 10 + round), Ct);
            Assert.True(open.Committed, Canon.Json(open.Errors));
            Assert.True((await kernel.ReadJournalAsync(Ct)).Count > entries, "The control plan posts an entry.");
            if (from == EntryFrom.SecondDecision)
            {
                await other.GivenAsync(new SetFee(Id(), 0m));
            }
        }
    }

    [Theory]
    [InlineData(EntryFrom.LaterStep)]
    [InlineData(EntryFrom.Contributor)]
    [InlineData(EntryFrom.FollowUp)]
    [InlineData(EntryFrom.SecondDecision)]
    public async Task A_close_waits_for_a_plan_that_is_about_to_commit_its_entry(EntryFrom from)
    {
        // [SCENARIO] architecture.md "shared on the period calendar when posting": once the plan holds its locks and is about
        // to commit, a close of November on another server must not commit first; it commits after the entry.
        var target = Guid.Empty;
        Task<ExecutionResult>? close = null;
        var closedFirst = false;
        PostgresKernel? closing = null;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (from == EntryFrom.SecondDecision && plan.PlanId == target && attempt == 0)
                {
                    await closing!.GivenAsync(new SetFee(Id(), 2m));
                }
            },
            BeforeCommit = async (plan, _, _) =>
            {
                if (plan.PlanId == target && close is null)
                {
                    close = Task.Run(() => closing!.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct), Ct);
                    closedFirst = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(1.5), Ct)) == close;
                }
            },
        };
        var (kernel, other) = await StartAsync(from, HotStreamMode.Optimistic, hooks);
        closing = other;
        await other.GivenAsync(new OpenPeriod(Id(), Nov1, Nov30));
        var plan = PlanOf(from, 0);
        target = plan.PlanId;

        var result = await kernel.ExecuteAsync(Ctx, plan, Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.NotEmpty(result.JournalEntries);
        Assert.NotNull(close);
        Assert.False(closedFirst, "November was closed while a plan that posts into it was committing.");
        var closed = await close;
        Assert.True(closed.Committed, Canon.Json(closed.Errors));
        var log = await kernel.ReadLogAsync(Ct);
        var ofPlan = result.Steps.Select(s => s.Command.CommandId).ToHashSet();
        Assert.True(log.Single(e => e.Event is PeriodClosed).Position > log.Where(e => ofPlan.Contains(e.CommandId)).Max(e => e.Position));
    }

    [Fact]
    public async Task A_calendar_change_between_the_phases_does_not_rerun_a_plan_without_entries()
    {
        // [SCENARIO] #786: a command that posts nothing does not depend on the calendar.
        var (kernel, other) = await StartAsync(EntryFrom.LaterStep, HotStreamMode.LockFirst);
        await other.GivenAsync(new OpenPeriod(Id(), Nov1, Nov30));
        var reruns = kernel.Reruns;
        var plan = CommandPlan.Of(new OpenAccount(Id(), "A", "Alice"));
        _interference.Target = plan.PlanId;
        _interference.Action = _ => other.GivenAsync(new ClosePeriod(Id(), Nov1));

        var result = await kernel.ExecuteAsync(Ctx, plan, Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal([0], _interference.Attempts);
    }
}

/// <summary>
/// #786: "the commit no longer loads the period calendar of a plan that posts nothing", seen in the parameters of the
/// statements the kernel sent, as the server logged them. A server of its own, because it reads the server log.
/// </summary>
public sealed partial class CalendarLoadTests(OwnPostgresServer server) : IClassFixture<OwnPostgresServer>
{
    /// <summary>A statement parameter (a text or an array of texts) that names the category <c>period</c>.</summary>
    [GeneratedRegex(@"\$\d+ = '(\{[^']*)?\bperiod\b[^']*'")]
    private static partial Regex CalendarParameter();

    private static async Task ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>What the server logged while <paramref name="run"/> ran, between two marks written to the log.</summary>
    private async Task<string> LoggedAsync(string database, Func<Task> run)
    {
        var (from, to) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        await ExecuteSqlAsync(database, $"SELECT '{from}'");
        await run();
        await ExecuteSqlAsync(database, $"SELECT '{to}'");
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var log = await server.ServerLogAsync();
            var (start, end) = (log.IndexOf(from, StringComparison.Ordinal), log.LastIndexOf(to, StringComparison.Ordinal));
            if (start >= 0 && end > start)
            {
                return log[start..end];
            }

            await Task.Delay(100, Ct);
        }

        throw new InvalidOperationException("The server log never showed the marks.");
    }

    [Fact]
    public async Task A_plan_that_posts_nothing_commits_without_loading_the_period_calendar()
    {
        // [SCENARIO] #786: a company with a calendar. Committing an account opening asks for no stream of category period;
        // the control, a posting, does.
        var database = new NpgsqlConnectionStringBuilder(await server.CreateDatabaseAsync()) { Options = "-c log_statement=all" }.ConnectionString;
        await using var kernel = await PostgresKernel.CreateAsync(database, [new ToyModule(), new LedgerModule()], null, Ct);
        await kernel.GivenAsync(
            new OpenPeriod(Guid.NewGuid(), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)),
            new OpenAccount(Guid.NewGuid(), "A", "Alice"));

        var plain = await LoggedAsync(database, () => kernel.GivenAsync(new OpenAccount(Guid.NewGuid(), "B", "Bob")));
        var posting = await LoggedAsync(database, () => kernel.GivenAsync(new Deposit(Guid.NewGuid(), "A", 1m)));

        Assert.Contains("toy.account", plain, StringComparison.Ordinal); // The log does show the parameters.
        Assert.True(CalendarParameter().IsMatch(posting), "Control: a posting asks for the calendar; the log was:\n" + posting);
        Assert.False(CalendarParameter().IsMatch(plain), "The commit of a plan without entries asked for the calendar; the log was:\n" + plain);
    }
}
