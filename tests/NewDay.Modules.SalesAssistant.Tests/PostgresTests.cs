using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Crm;
using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class SalesAssistantPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The sales assistant on the PostgreSQL kernel (needs Docker): recording and feedback give the same events and records
/// as in memory, and racing commands keep at most one open follow-up per key (SA90) and complete a follow-up once.
/// Without a defined quote series the first quote is SQ-1.
/// </summary>
public sealed class PostgresTests(SalesAssistantPostgres postgres) : IClassFixture<SalesAssistantPostgres>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly FixedClock Clock = new(Utc(Dec(13), 6));

    private static Guid Cmd(int n) => new(FormattableString.Invariant($"5a000000-0000-4000-8000-{n:D12}"));

    private static readonly Guid Sq12Key = KeyId(K, FollowUpKind.QuoteFollowUp, Sq12);
    private static readonly Guid TKey = KeyId(T, FollowUpKind.OrderRhythm);
    private static readonly Guid Sq12First = FollowUpId(Sq12Key, 1);
    private static readonly Guid TFirst = FollowUpId(TKey, 1);
    private static readonly Guid I1 = new("00000000-0000-4000-8000-0000000001f1");

    private static readonly FollowUpSignal Sq12Signal = Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-1", QuoteDate: Dec(1), ValidUntil: Dec(31)));
    private static readonly FollowUpSignal TSignal = Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders));

    /// <summary>The givens with fixed command ids, as (context, plan) pairs.</summary>
    private static (CommandContext Context, Command[] Plan)[] Givens()
    {
        var n = 0;
        Command Fix(Command c) => c with { CommandId = Cmd(++n) };
        var books = SaWorld.Books().Select(c => (TestContexts.Default, new[] { Fix(c) }));
        var orders = TOrderDates().Select(d => (TestContexts.Default, new[] { Fix(new NewDay.Modules.Orders.CreateSalesOrder(Id(), T, d, Main, [new NewDay.Modules.Orders.SalesOrderLineInput(Widget, 1m, 10m)])) }));
        (CommandContext, Command[])[] rest =
        [
            (JuhanCtx, [Fix(new SetSalesAccount(Id(), K, Anna))]),
            (JuhanCtx, [Fix(new SetSalesAccount(Id(), T, Anna))]),
            (EvaCtx, [Fix(new SetFollowUpSettings(Id(), Defaults()))]),
            (TestContexts.Default, [Fix(new CreateSalesQuote(Id(), Sq12, K, Dec(1), Dec(31), [SaWorld.Line(1000m)], ContactId: KaskContact))]),
            (TestContexts.Default, [Fix(new IssueSalesQuote(Id(), Sq12))]),
        ];
        return [.. books, .. orders, .. rest];
    }

    private static (CommandContext Context, Command[] Plan)[] Script() =>
    [
        .. Givens(),
        (JuhanCtx, [new RecordFollowUps(Cmd(900), Dec(13), [Sq12Signal, TSignal], BuiltIn)]),
        (AnnaCtx, [new LogInteraction(Cmd(901), I1, InteractionKind.Call, "Asked about SQ-1", Utc(Dec(13), 10), MariKask), new CompleteFollowUps(Cmd(902), [Sq12First], I1)]),
        (AnnaCtx, [new DismissFollowUp(Cmd(903), TFirst, DismissReason.Seasonal)]),
        (AnnaCtx, [new ReopenFollowUp(Cmd(904), TFirst)]),
        (AnnaCtx, [new SnoozeFollowUps(Cmd(905), [TFirst], Dec(20))]),
    ];

    private static IModule[] Modules(TestMembers members) => SaWorld.Modules(members);

    [Fact]
    public async Task Recording_and_feedback_agree_on_postgres_and_in_memory()
    {
        var memory = new InMemoryKernel(ModuleCatalog.Build(Modules(new TestMembers())), Clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(new TestMembers()), new PostgresKernelOptions { Time = Clock }, Ct);

        var inMemory = new List<string>();
        var onPostgres = new List<string>();
        foreach (var (context, plan) in Script())
        {
            var m = memory.Execute(context, new CommandPlan(plan[0].CommandId, plan));
            var p = await pg.ExecuteAsync(context, new CommandPlan(plan[0].CommandId, plan), Ct);
            Assert.True(m.Committed && p.Committed, $"{ContractNameAttribute.Of(plan[^1].GetType())}: {Json(m.Errors)} {Json(p.Errors)}");
            inMemory.Add(Json(m.Steps.Select(s => new { s.Command, s.Events, s.Records })));
            onPostgres.Add(Json(p.Steps.Select(s => new { s.Command, s.Events, s.Records })));
        }

        Assert.Equal(inMemory, onPostgres);
        foreach (var id in new[] { Sq12First, TFirst })
        {
            Assert.Equal(Json(memory.State<FollowUpState>(FollowUpStream(id))), Json(await pg.StateAsync<FollowUpState>(FollowUpStream(id), Ct)));
        }

        Assert.Equal(FollowUpStatus.Completed, (await pg.StateAsync<FollowUpState>(FollowUpStream(Sq12First), Ct))!.Status);
        Assert.Equal(Json(memory.State<FollowUpKeyState>(KeyStream(TKey))), Json(await pg.StateAsync<FollowUpKeyState>(KeyStream(TKey), Ct)));
    }

    private static async Task<PostgresKernel> RecordedAsync(SalesAssistantPostgres postgres)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(new TestMembers()), new PostgresKernelOptions { Time = Clock }, Ct);
        foreach (var (context, plan) in Script().Take(Givens().Length + 1))
        {
            var given = await pg.ExecuteAsync(context, new CommandPlan(plan[0].CommandId, plan), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(plan[^1].GetType())}: {Json(given.Errors)}");
        }

        return pg;
    }

    private static async Task<ExecutionResult[]> RaceAsync(PostgresKernel pg, CommandContext context, Func<Command[]> plan, int racers = 2)
    {
        using var start = new Barrier(racers);
        return await Task.WhenAll(Enumerable.Range(0, racers).Select(_ => Task.Run(
            () =>
            {
                var commands = plan();
                start.SignalAndWait(Ct);
                return pg.ExecuteAsync(context, new CommandPlan(Guid.NewGuid(), commands), Ct);
            },
            Ct)));
    }

    [Fact]
    public async Task Two_Dones_of_the_same_follow_up_at_the_same_time_complete_it_once()
    {
        await using var pg = await RecordedAsync(postgres);

        var results = await RaceAsync(pg, AnnaCtx, () =>
        {
            var call = Guid.NewGuid();
            return [new LogInteraction(Guid.NewGuid(), call, InteractionKind.Call, "Call", Utc(Dec(13), 10), MariKask), new CompleteFollowUps(Guid.NewGuid(), [Sq12First], call)];
        });

        Assert.Single(results, r => r.Committed);
        Assert.Contains(Assert.Single(results, r => !r.Committed).Errors, e => e.Code == "follow-up.not-open");
        var stream = await pg.ReadStreamAsync(Tenant, FollowUpStream(Sq12First), Ct);
        Assert.Single(stream, e => e.Event is FollowUpCompleted);
    }

    [Fact]
    public async Task Records_racing_each_other_open_each_key_once()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(new TestMembers()), new PostgresKernelOptions { Time = Clock }, Ct);
        foreach (var (context, plan) in Givens())
        {
            Assert.True((await pg.ExecuteAsync(context, new CommandPlan(plan[0].CommandId, plan), Ct)).Committed);
        }

        var results = await RaceAsync(pg, JuhanCtx, () => [new RecordFollowUps(Guid.NewGuid(), Dec(13), [Sq12Signal, TSignal], BuiltIn)], racers: 4);

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        Assert.Equal(2, results.Sum(r => r.Events.Count(e => e.Event is FollowUpOpened)));
        var key = await pg.StateAsync<FollowUpKeyState>(KeyStream(TKey), Ct);
        Assert.Equal(new FollowUpKeyState(TFirst, TFirst, 1, null, null), key);
    }

    [Fact]
    public async Task A_dismiss_and_a_reopen_racing_leave_the_follow_up_and_its_feedback_consistent()
    {
        await using var pg = await RecordedAsync(postgres);
        Assert.True((await pg.ExecuteAsync(AnnaCtx, CommandPlan.Of(new DismissFollowUp(Guid.NewGuid(), TFirst, DismissReason.Seasonal)), Ct)).Committed);

        await RaceAsync(pg, AnnaCtx, () => [new ReopenFollowUp(Guid.NewGuid(), TFirst)], racers: 3);

        var state = await pg.StateAsync<FollowUpState>(FollowUpStream(TFirst), Ct);
        var feedback = await pg.StateAsync<FollowUpFeedbackState>(FeedbackStream(T, FollowUpKind.OrderRhythm), Ct);
        var key = await pg.StateAsync<FollowUpKeyState>(KeyStream(TKey), Ct);
        Assert.Equal(FollowUpStatus.Open, state!.Status);
        Assert.Empty(feedback!.Dismissals);
        Assert.Equal(new FollowUpKeyState(TFirst, TFirst, 1, null, null), key);
        Assert.Single(await pg.ReadStreamAsync(Tenant, FollowUpStream(TFirst), Ct), e => e.Event is FollowUpReopened);
    }
}
