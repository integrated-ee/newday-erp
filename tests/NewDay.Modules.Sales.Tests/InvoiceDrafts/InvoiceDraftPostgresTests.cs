using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// docs/specs/sales-invoice-drafts.md on PostgreSQL (#350): two people at one draft at the same moment (DR41, DR42, retries
/// of DR40), and the same results, states, list and records as the in-memory kernel (DR105). Needs Docker
/// (Testcontainers, own database).
/// </summary>
public sealed class InvoiceDraftPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    /// <summary>
    /// Holds the first attempt of each of these plans, already decided, until all of them have decided: every one of them saw
    /// the draft open, so only the commit's check of what was read can stop the second.
    /// </summary>
    private sealed class Race
    {
        private readonly HashSet<Guid> _plans = [];
        private TaskCompletionSource _decided = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (attempt != 0 || !_plans.Contains(plan.PlanId))
                {
                    return;
                }

                if (Interlocked.Increment(ref _arrived) == _plans.Count)
                {
                    _decided.TrySetResult();
                }

                await _decided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            },
        };

        public async Task<ExecutionResult[]> RunAsync(PostgresKernel pg, params Command[] commands)
        {
            _plans.Clear();
            _arrived = 0;
            _decided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var plans = commands.Select(c => CommandPlan.Of(c)).ToArray();
            _plans.UnionWith(plans.Select(p => p.PlanId));
            return await Task.WhenAll(plans.Select(p => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, p, Ct), Ct)));
        }
    }

    private async Task<PostgresKernel> KernelAsync(Race? race = null, params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = Clock(), Hooks = race?.Hooks }, Ct);
        foreach (var command in (Command[])[.. Givens(), .. more])
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        return pg;
    }

    private static async Task<SalesInvoiceDraftState> StateAsync(PostgresKernel pg, Guid draft) => (await pg.StateAsync<SalesInvoiceDraftState>(Stream(draft), Ct))!;

    private static async Task<string[]> InvoiceNumbersAsync(PostgresKernel pg) => [.. (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<SalesInvoicePosted>().Select(i => i.No)];

    [Fact]
    public async Task DR41_two_people_post_one_draft_at_once_and_it_becomes_one_invoice()
    {
        // [SCENARIO] DR41, ten times: exactly one commits; the other is decided again and refused naming the invoice.
        const int rounds = 10;
        var race = new Race();
        await using var pg = await KernelAsync(race);
        for (var round = 1; round <= rounds; round++)
        {
            var draft = Id();
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(SaveX(draft)), Ct)).Committed);

            var results = await race.RunAsync(pg, PostX(draft), PostX(draft));

            var no = "SI-" + round.ToString(CultureInfo.InvariantCulture);
            var winner = Assert.Single(results, r => r.Committed);
            Assert.Equal([no], winner.Numbers.Select(n => n.Value));
            var loser = Assert.Single(results, r => !r.Committed);
            Closed(loser.Errors, "posted", no);
            Assert.Empty(loser.Numbers);
            Assert.Equal((SalesInvoiceDraftStatus.Posted, no), ((await StateAsync(pg, draft)).Status, (await StateAsync(pg, draft)).InvoiceNo));
        }

        Assert.Equal(Enumerable.Range(1, rounds).Select(i => $"SI-{i}"), await InvoiceNumbersAsync(pg));
        Assert.Equal(rounds, (await pg.ReadLogAsync(Ct)).Count(e => e.Event is SalesInvoiceDraftPosted));
        Assert.Equal(rounds, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        Assert.Equal(rounds, (await pg.ReadJournalAsync(Ct)).Count);
    }

    [Fact]
    public async Task DR41_many_people_with_retries_post_one_draft_and_it_becomes_one_invoice()
    {
        // [SCENARIO] DR41 with DR40: eight postings, each sent twice under its own id, all sixteen at once.
        await using var pg = await KernelAsync(null, SaveD());
        var posts = Enumerable.Range(0, 8).Select(_ => PostX(D)).ToArray();

        var results = await Task.WhenAll(posts.Concat(posts).Select(c => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), Ct)));

        var committed = posts.Select((c, i) => (Command: c, First: results[i], Retry: results[i + posts.Length])).Where(r => r.First.Committed || r.Retry.Committed).ToArray();
        var winner = Assert.Single(committed);
        Assert.True(winner.First.Committed && winner.Retry.Committed, "Both sends of the winner answer with its result.");
        Assert.Single(new[] { winner.First, winner.Retry }, r => r.Duplicate);
        Assert.All(results.Where(r => !r.Committed), r => Closed(r.Errors, "posted", "SI-1"));
        Assert.Equal(["SI-1"], await InvoiceNumbersAsync(pg));
        Assert.Equal(1, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
    }

    [Fact]
    public async Task DR42_a_posting_and_a_save_at_once_commit_exactly_one()
    {
        // [SCENARIO] DR42, ten rounds: which one wins is open; what the other gets is not.
        var race = new Race();
        await using var pg = await KernelAsync(race);
        var posted = 0;
        for (var round = 0; round < 10; round++)
        {
            var draft = Id();
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(SaveX(draft)), Ct)).Committed);

            var results = await race.RunAsync(pg, PostX(draft), Resave(draft, 1, first: 4m));

            Assert.Single(results, r => r.Committed);
            var state = await StateAsync(pg, draft);
            if (results[0].Committed)
            {
                posted++;
                Closed(results[1].Errors, "posted", results[0].Numbers[0].Value);
                Assert.Equal((SalesInvoiceDraftStatus.Posted, 350.00m), (state.Status, state.Content.Net));
            }
            else
            {
                Conflict(results[0].Errors, 2);
                Assert.Equal((SalesInvoiceDraftStatus.Draft, 450.00m), (state.Status, state.Content.Net));
            }
        }

        Assert.Equal(Enumerable.Range(1, posted).Select(i => $"SI-{i}"), await InvoiceNumbersAsync(pg));
    }

    [Fact]
    public async Task DR42_a_posting_and_a_discard_at_once_commit_exactly_one()
    {
        // [SCENARIO] DR42.
        var race = new Race();
        await using var pg = await KernelAsync(race);
        var posted = 0;
        for (var round = 0; round < 10; round++)
        {
            var draft = Id();
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(SaveX(draft)), Ct)).Committed);

            var results = await race.RunAsync(pg, PostX(draft), Discard(draft));

            Assert.Single(results, r => r.Committed);
            if (results[0].Committed)
            {
                posted++;
                Closed(results[1].Errors, "posted", results[0].Numbers[0].Value);
            }
            else
            {
                Closed(results[0].Errors, "discarded");
            }

            Assert.Equal(results[0].Committed ? SalesInvoiceDraftStatus.Posted : SalesInvoiceDraftStatus.Discarded, (await StateAsync(pg, draft)).Status);
        }

        Assert.Equal(Enumerable.Range(1, posted).Select(i => $"SI-{i}"), await InvoiceNumbersAsync(pg));
    }

    [Fact]
    public async Task Two_saves_at_once_lose_no_change_silently()
    {
        // [SCENARIO] decision 6 under concurrency (DR76): the second is refused, not written over the first.
        var race = new Race();
        await using var pg = await KernelAsync(race, SaveD());

        var results = await race.RunAsync(pg, Resave(D, 1, first: 4m), Resave(D, 1, first: 5m));

        var winner = Assert.Single(results, r => r.Committed);
        Conflict(Assert.Single(results, r => !r.Committed).Errors, 2);
        Assert.Equal(Saved(winner, D).Net, (await StateAsync(pg, D)).Content.Net);
    }

    [Fact]
    public async Task DR16_one_new_draft_sent_many_times_at_once_is_one_draft()
    {
        // [SCENARIO] DR16 under concurrency.
        await using var pg = await KernelAsync();
        var save = SaveD();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(save), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        Assert.Single(results, r => !r.Duplicate);
        Assert.Equal(1, (await pg.LoadAsync(Stream(D), Ct)).Version);
    }

    [Fact]
    public async Task DR105_postgresql_gives_the_same_results_states_list_and_records_as_the_in_memory_kernel()
    {
        // [SCENARIO] DR105 and the test strategy: identical commands on both kernels, refusals included.
        var changed = Resave(D, 1, first: 4m) with { Reference = "PO 7" };
        var third = Id();
        Command[] commands =
        [
            .. Givens(), CreateUsd(), UsdRate(new DateOnly(2026, 12, 1), 0.92m), SaveD(), SaveX(E, C2), changed, Resave(D, 1), new SaveSalesInvoiceDraft(third, C1, [new("Half"), new(Quantity: 2m)], Currency: Usd),
            PostX(D, 1), PostX(D, 2, first: 5m), Discard(E), Discard(E, 2), Resave(D, 3), new SaveSalesInvoiceDraft(Id(), Id()),
        ];
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = Clock() }, Ct);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), Clock());

        foreach (var command in commands)
        {
            var simulated = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var p = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var m = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.Equal(Outcome(m), Outcome(p));
            Assert.Equal(m.Committed, p.Committed);
            Assert.Equal(Outcome(p), Outcome(simulated));
        }

        Assert.Equal((SalesInvoiceDraftStatus.Posted, 450.00m), ((await StateAsync(pg, D)).Status, (await StateAsync(pg, D)).Content.Net));
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        var rows = await ListAsync(scope, pg.Catalog);
        Assert.Equal([third.ToString("D")], rows.Select(r => Text(r["id"])));
        Assert.Equal((await ListAsync(memory)).Select(r => r.ToJsonString()), rows.Select(r => r.ToJsonString()));
        foreach (var draft in new[] { D, E, third })
        {
            var expected = await RecordAsync(memory, draft);
            var actual = await FindRecordAsync(scope, pg.Catalog, draft);
            Assert.Equal((expected.Values.ToJsonString(), expected.Version), (actual?.Values.ToJsonString(), actual?.Version ?? 0));
        }

        static string Drafts(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams.Where(s => s.Key.Category == SalesStreams.InvoiceDraftCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());
        Assert.Equal(Drafts(memory.Streams()), Drafts(await pg.StreamsAsync(Ct)));
        Assert.Equal(Drafts(memory.Streams()), Drafts(await pg.ReplayAsync(Ct)));
    }

    private static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new { s.Events, s.JournalEntries, s.Numbers, s.Errors }).ToArray());
}
