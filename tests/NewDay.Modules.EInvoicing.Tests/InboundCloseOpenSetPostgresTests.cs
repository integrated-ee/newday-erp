using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.InboundOpenSetKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// #773, the e-invoicing half, on PostgreSQL (Testcontainers; needs Docker): an inbound e-invoice that enters or leaves
/// the open set between the close's phases makes the close rerun with it; the open-set rows (<see cref="InboundOpenSet"/>,
/// ADR 0045) are written in the commit, rebuilt identically by <c>RebuildProjectionsAsync</c> and replay, and built before
/// the first command in a database written without them; both kernels give the same warnings, rows and inbound reads;
/// and a month with hundreds of discarded e-invoices closes under a small footprint limit.
/// </summary>
public sealed class InboundCloseOpenSetPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly CommandContext SignedIn = Person with { SignedInAt = At };
    private static readonly Guid D0Id = new("00000000-0000-4000-8000-0000000ed000");
    private static readonly Guid D2Id = new("00000000-0000-4000-8000-0000000ed002");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PostgresKernelOptions Options(int? maxPlanFootprint = null, KernelTestHooks? hooks = null) => new()
    {
        Time = new FixedClock(At),
        MaxPlanFootprint = maxPlanFootprint ?? CommandPlan.DefaultMaxPlanFootprint,
        Hooks = hooks,
    };

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, params Command[] commands)
    {
        ExecutionResult? last = null;
        foreach (var command in commands)
        {
            last = await kernel.ExecuteAsync(SignedIn, CommandPlan.Of(command), Ct);
            Assert.True(last.Committed && last.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(last.Errors)}");
        }

        return last!;
    }

    /// <summary>The basics, e-invoicing set up, D1 received (open) and D0 (A-1000) received and discarded.</summary>
    private static Command[] D1OpenD0Discarded() =>
        Basics(SetUp(), Receive(D1(), D1Id, VendorV), Receive(D1("A-1000"), D0Id, VendorV, messageId: "m-0"), new DiscardInboundEInvoice(Id(), D0Id, "Entered by hand"));

    // ---- concurrency: the open set is in the close's read set -------------------------------------------------------

    public enum Between
    {
        Nothing,
        ReceiveD2,
        DiscardD1,
        ConvertD1,
        ReopenD0,
    }

    [Theory]
    [InlineData(Between.Nothing)]
    [InlineData(Between.ReceiveD2)]
    [InlineData(Between.DiscardD1)]
    [InlineData(Between.ConvertD1)]
    [InlineData(Between.ReopenD0)]
    public async Task An_inbound_e_invoice_that_enters_or_leaves_the_open_set_between_the_phases_makes_the_close_rerun_with_it(Between change)
    {
        // [SCENARIO] PC53/PC54 under concurrency (period-close PC9): D1 open, D0 discarded; between the close's phases
        // another app server receives D2, discards or converts D1, or reopens D0. The close reruns and records the
        // warnings as they stand after the change; without a change it does not rerun.
        var database = await postgres.CreateDatabaseAsync();
        await using var other = await PostgresKernel.CreateAsync(database, AllModules(), Options(), Ct);
        await OkAsync(other, D1OpenD0Discarded());
        var close = new ClosePeriod(Id(), Nov1);
        var attempts = new List<int>();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != close.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0 && change != Between.Nothing)
                {
                    Command command = change switch
                    {
                        Between.ReceiveD2 => Receive(D1("A-1002"), D2Id, VendorV, messageId: "m-2"),
                        Between.DiscardD1 => new DiscardInboundEInvoice(Id(), D1Id, "Entered by hand"),
                        Between.ConvertD1 => BookD1(D1Id),
                        _ => new ReopenInboundEInvoice(Id(), D0Id, "Not entered after all"),
                    };
                    var result = await other.ExecuteAsync(SignedIn, CommandPlan.Of(command), ct);
                    Assert.True(result.Committed, Json(result.Errors));
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), Options(hooks: hooks), Ct);
        var reruns = kernel.Reruns;

        var closed = await kernel.ExecuteAsync(SignedIn, CommandPlan.Of(close), Ct);

        Assert.True(closed.Committed && closed.Succeeded, Json(closed.Errors));
        Assert.Equal(0, attempts[0]);
        TypedError[] expected = change switch
        {
            Between.Nothing => [Warning(D1Id, "A-1001", Nov3)],
            Between.ReceiveD2 => [Warning(D1Id, "A-1001", Nov3), Warning(D2Id, "A-1002", Nov3)],
            Between.ReopenD0 => [Warning(D0Id, "A-1000", Nov3), Warning(D1Id, "A-1001", Nov3)],
            _ => [],
        };
        Assert.Equal(Json(expected.Length == 0 ? null : expected), Json(ClosedWarnings(closed)));
        if (change == Between.Nothing)
        {
            Assert.Equal(reruns, kernel.Reruns);
        }
        else
        {
            Assert.True(kernel.Reruns > reruns, "The open set changed between the phases, so the close must be decided again.");
        }
    }

    // ---- the open-set rows: commit, rebuild, replay, deployment -------------------------------------------------------

    /// <summary><see cref="D1OpenD0Discarded"/>, then D0 reopened, D2 received and converted, D3 issued in December, an unreadable file: D0, D1 and D3 open.</summary>
    private static Command[] History() =>
    [
        .. D1OpenD0Discarded(),
        new ReopenInboundEInvoice(Id(), D0Id, "Not entered after all"),
        Receive(D1("A-1002"), D2Id, VendorV, messageId: "m-2"),
        BookD1(D2Id, number: "A-1002"),
        Receive(Invoice("A-1003", new DateOnly(2026, 12, 1)), Id(), VendorV, messageId: "m-3"),
        Receive(null, Id(), messageId: "m-4"),
    ];

    private static readonly TypedError[] HistoryWarnings = [Warning(D0Id, "A-1000", Nov3), Warning(D1Id, "A-1001", Nov3)];

    [Fact]
    public async Task The_open_set_rows_the_commits_wrote_are_what_a_rebuild_and_a_replay_give()
    {
        // [INVARIANT] ADR 0045 / period-close PC83 for the e-invoicing open set.
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), Options(), Ct);
        await OkAsync(kernel, History());
        var written = Rows(await kernel.StreamsAsync(Ct));
        Assert.Contains("\"" + InboundOpenSet.Category + "/", written, StringComparison.Ordinal);

        _ = await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal(written, Rows(await kernel.StreamsAsync(Ct)));
        Assert.Equal(written, Rows(await kernel.ReplayAsync(Ct)));
        var close = await kernel.SimulateAsync(SignedIn, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(close)));
    }

    public enum Written
    {
        /// <summary>The rows are missing and <c>sync_projection</c> does not list the category.</summary>
        NotListed,

        /// <summary>The rows are missing and the category is marked for a refold.</summary>
        MarkedForRefold,
    }

    [Theory]
    [InlineData(Written.NotListed)]
    [InlineData(Written.MarkedForRefold)]
    public async Task A_database_written_without_the_open_set_gets_it_before_its_first_command_and_the_close_sees_every_open_e_invoice(Written lacking)
    {
        // [SCENARIO] Deployment (period-close decision 21, PC83): the kernel builds the missing rows before its first
        // command, identical to what the commits wrote, and the close of November warns about D0 and D1.
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await PostgresKernel.CreateAsync(database, AllModules(), Options(), Ct))
        {
            await OkAsync(before, History());
            written = Rows(await before.StreamsAsync(Ct));
        }

        Assert.Contains("\"" + InboundOpenSet.Category + "/", written, StringComparison.Ordinal);
        string[] categories = [InboundOpenSet.Category];
        await using (var db = NpgsqlDataSource.Create(database))
        {
            await using var remove = db.CreateCommand("DELETE FROM stream WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = categories });
            _ = await remove.ExecuteNonQueryAsync(Ct);
            await using var mark = db.CreateCommand(lacking == Written.NotListed
                ? "DELETE FROM sync_projection WHERE category = ANY($1)"
                : "INSERT INTO sync_projection (category, built_at) SELECT unnest($1::text[]), '-infinity' ON CONFLICT (category) DO UPDATE SET built_at = '-infinity'");
            mark.Parameters.Add(new NpgsqlParameter { Value = categories });
            _ = await mark.ExecuteNonQueryAsync(Ct);
        }

        await using var after = await PostgresKernel.CreateAsync(database, AllModules(), Options(), Ct);
        var preview = await after.SimulateAsync(SignedIn, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.Equal(written, Rows(await after.StreamsAsync(Ct)));
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(preview)));
        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(await OkAsync(after, new ClosePeriod(Id(), Nov1)))));
    }

    [Fact]
    public async Task Postgres_and_in_memory_give_the_same_warnings_open_set_and_inbound_reads()
    {
        // [INVARIANT] Both kernels: the same history gives the same warnings, the same open-set rows and the same inbound
        // e-invoices read by the close.
        // One history for both kernels: History() draws fresh ids for some inbound e-invoices.
        var history = History();
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), new FixedClock(At));
        await OkAsync(memory, history);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), Options(), Ct);
        await OkAsync(pg, history);

        var inMemory = memory.Simulate(SignedIn, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        var onPostgres = await pg.SimulateAsync(SignedIn, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.Equal(Json(HistoryWarnings), Json(ClosedWarnings(inMemory)));
        Assert.Equal(Json(ClosedWarnings(inMemory)), Json(ClosedWarnings(onPostgres)));
        static string[] InboundReads(ExecutionResult r) => [.. Reads(r).Where(s => s.Category.StartsWith("e-invoicing.", StringComparison.Ordinal)).Select(s => s.ToString()).Order(StringComparer.Ordinal)];
        Assert.Equal(InboundReads(inMemory), InboundReads(onPostgres));
        var rows = Rows(memory.Streams());
        Assert.Contains("\"" + InboundOpenSet.Category + "/", rows, StringComparison.Ordinal);
        Assert.Equal(rows, Rows(await pg.StreamsAsync(Ct)));
    }

    // ---- the footprint ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_month_with_hundreds_of_discarded_e_invoices_closes_under_a_small_footprint_limit()
    {
        // [SCENARIO] #773: D1 open and 200 inbound e-invoices of November received and discarded. A kernel limited to 150
        // names previews and commits the close of November with D1's warning; today it reads all 201 and is refused
        // kernel.plan-too-large.
        var database = await postgres.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(database, AllModules(), Options(), Ct))
        {
            await OkAsync(kernel, Basics(SetUp(), Receive(D1(), D1Id, VendorV)));
            for (var i = 0; i < 200; i++)
            {
                var number = "X-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var id = Id();
                await OkAsync(kernel, Receive(D1(number), id, VendorV, messageId: "x-" + number), new DiscardInboundEInvoice(Id(), id, "Entered by hand"));
            }
        }

        await using var limited = await PostgresKernel.CreateAsync(database, AllModules(), Options(maxPlanFootprint: 150), Ct);
        var preview = await limited.SimulateAsync(SignedIn, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.True(preview.Succeeded, $"The preview must not be refused: {Json(preview.Errors)}");
        Assert.Equal(Json(new[] { Warning(D1Id, "A-1001", Nov3) }), Json(ClosedWarnings(preview)));
        Assert.True(Names(preview, Company).Count <= 150);

        var closed = await OkAsync(limited, new ClosePeriod(Id(), Nov1));

        Assert.Equal(Json(new[] { Warning(D1Id, "A-1001", Nov3) }), Json(ClosedWarnings(closed)));
    }
}
