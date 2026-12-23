using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md §8 with its erratum of 22 Dec 2026 (#786): the worker may skip a read after a batch that left
/// nothing, which it remembers in the process only. Whatever is committed, lost, repeated or refused around such a batch,
/// every movement ends costed and the costs are those of workers that remember nothing (a fresh worker for every event).
/// </summary>
public sealed class CostingMemoryTests
{
    private static RecordedEvent Last<T>(CostingRun run)
        where T : Event => run.Kernel.Log.Last(e => e.Event is T);

    /// <summary>G10 costed, then the issue of 15 waiting for the worker.</summary>
    private static async Task<(CostingRun Run, Command[] Documents)> IssueWaitingAsync(params IModule[] extra)
    {
        var run = CostingRun.Start(extra: extra);
        Command[] documents = [G10St1(), G10St2(), IssueF(Nov(4), 15m)];
        run.Commit(documents[0]);
        run.Commit(documents[1]);
        await run.DrainAsync();
        run.Commit(documents[2]);
        return (run, documents);
    }

    // --- a crash and a restart -------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_worker_that_stops_after_its_batch_committed_resumes_with_the_same_costs(bool newProcess)
    {
        // [SCENARIO] Erratum point 3 "after a restart ... everything is read as before", COST73 "a crash between steps": the
        // worker dies after its batch committed and before it knew. The same event is delivered again, to a new worker or
        // (a transient failure) to the same one; two more movements were posted meanwhile.
        var (run, documents) = await IssueWaitingAsync();
        run.Gap.AfterNext(_ => throw new InvalidOperationException("the process stops here"));

        await Assert.ThrowsAnyAsync<Exception>(run.NextMovementAsync);
        Assert.Equal(0, run.Gap.Waiting);
        Command[] more = [Receipt(Nov(5), Shop, RLine(F, 10m, 4.00m)), IssueF(Nov(6), 8m)];
        foreach (var command in more)
        {
            run.Commit(command);
        }

        if (newProcess)
        {
            run.Restart();
        }

        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync([.. documents, .. more]), run.Costs());
        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, Batches(run.Kernel, F, Shop).Take(3)); // the lost batch was not costed twice
    }

    [Fact]
    public async Task A_new_worker_between_a_batch_and_its_event_changes_nothing()
    {
        // [SCENARIO] Erratum point 3: the batch commits, the process restarts, and the new worker is handed the batch's own
        // cost.applied, which it cannot know. It finds nothing to do; a later movement is costed as usual.
        var (run, documents) = await IssueWaitingAsync();
        Assert.Contains(await run.NextMovementAsync(), a => a.Outcome == CostBatchOutcome.Committed);
        Assert.True(run.Behind, "The batch's own event must still wait.");
        var before = run.Costs();

        run.Restart();
        await run.DrainAsync();
        Assert.Equal(before, run.Costs());

        var more = IssueF(Nov(5), 1m);
        run.Commit(more);
        await run.DrainAsync();
        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync([.. documents, more]), run.Costs());
    }

    // --- something committed next to a batch ----------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_movement_committed_next_to_a_batch_is_costed(bool afterTheCommit, bool two)
    {
        // [SCENARIO] Erratum point 3 "whatever gives new work commits an event of its own, after the read that found nothing":
        // movements posted between the worker's read and its batch, or right after the batch committed. The batch reached the
        // newest row the read found, so the worker may think it left nothing; the movement's own event must still cost it.
        var (run, documents) = await IssueWaitingAsync();
        Command[] late = two ? [Receipt(Nov(5), Shop, RLine(F, 10m, 4.00m)), IssueF(Nov(6), 8m)] : [IssueF(Nov(5), 2m)];
        Task PostAsync(CommandPlan _)
        {
            foreach (var command in late)
            {
                run.Commit(command);
            }

            return Task.CompletedTask;
        }

        if (afterTheCommit)
        {
            run.Gap.AfterNext(PostAsync);
        }
        else
        {
            run.Gap.BeforeNext(PostAsync);
        }

        await run.DrainAsync();

        Assert.Equal(0, run.Gap.Waiting);
        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync([.. documents, .. late]), run.Costs());
    }

    [Fact]
    public async Task A_persons_batch_and_movement_between_two_batches_are_picked_up()
    {
        // [SCENARIO] "another command's commit between batches": with everything costed and remembered, a person posts an issue
        // and costs it by hand, then posts another. The worker is handed the events after that.
        var (run, documents) = await IssueWaitingAsync();
        await run.DrainAsync();
        Command[] more = [IssueF(Nov(5), 1m), IssueF(Nov(6), 2m)];
        run.Commit(more[0]);
        run.Commit(Adjust(F, Shop));
        run.Commit(more[1]);

        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(new[] { 1L, 2L, 3L, 4L, 5L }, Batches(run.Kernel, F, Shop).Select(b => b.To));
        Assert.Equal(await CostingRun.ReferenceAsync([.. documents, .. more]), run.Costs());
    }

    // --- backlogs -----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(499)]
    [InlineData(500)]
    [InlineData(501)]
    [InlineData(1000)]
    [InlineData(1001)]
    public async Task A_backlog_around_the_batch_limit_is_costed_to_its_end_from_its_first_event_alone(int movements)
    {
        // [SCENARIO] Erratum point 2 "its newest row before the 500-movement limit": the read finds at most 500 rows, so a
        // batch that reached the 500th cannot know that nothing is left. Only the first movement's event is handed on, then
        // what the worker's own batches commit: the rest of the backlog must not wait for its own events.
        var run = CostingRun.Start();
        Command[] documents = [Receipt(Nov(10), Shop, RLine(F, 3000m, 2.00m)), .. Enumerable.Range(1, movements - 1).Select(_ => IssueF(Nov(10), 1m))];
        foreach (var document in documents)
        {
            run.Commit(document);
        }

        var first = run.Kernel.Log.First(e => e.Event is StockMovementPosted);
        run.SkipBacklog();
        await run.HandAsync(first);
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal((long)movements, run.Kernel.State<CostState>(InventoryStreams.Cost(Company, F, Shop))!.Position);
        var batches = Batches(run.Kernel, F, Shop);
        Assert.Equal((movements + 499) / 500, batches.Length);
        Assert.All(batches, b => Assert.True(b.To - b.From < 500));
    }

    [Fact]
    public async Task A_batch_that_ends_early_at_a_change_of_date_is_followed_by_the_next_date()
    {
        // [SCENARIO] Erratum point 2 "the batch reached that row": a batch holds one posting date, so the first batch of a
        // backlog of three dates leaves the rest. Again only the first movement's event is handed on.
        var run = CostingRun.Start();
        Command[] documents =
        [
            Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)), Receipt(Nov(2), Shop, RLine(F, 10m, 3.00m)),
            IssueF(Nov(3), 15m), IssueF(Nov(3), 1m), IssueF(Nov(5), 2m),
        ];
        foreach (var document in documents)
        {
            run.Commit(document);
        }

        var first = run.Kernel.Log.First(e => e.Event is StockMovementPosted);
        run.SkipBacklog();
        await run.HandAsync(first);
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(new[] { (1L, 2L), (3L, 4L), (5L, 5L) }, Batches(run.Kernel, F, Shop));
        Assert.Equal(await CostingRun.ReferenceAsync(documents), run.Costs());
    }

    // --- repeated deliveries and other workers ------------------------------------------------------------------------------

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Every_event_delivered_several_times_in_a_row_changes_nothing(int times)
    {
        // [SCENARIO] COST73 with the erratum: the same cost.applied (and every other event) comes twice or three times, as
        // after a lost acknowledgement; the movements in between are still costed once each.
        var run = CostingRun.Start();
        Command[] documents = [.. G40Main(), TransferF(Nov(4)), Receipt(Nov(4), Shop, RLine(F, 10m, 4.00m)), IssueF(Nov(5), 8m), Reverse("ST-3", Nov(6))];
        foreach (var document in documents)
        {
            run.Execute(document);
            await run.DrainAsync(times);
        }

        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync(documents), run.Costs());
        var batches = Batches(run.Kernel, F, Shop).Concat(Batches(run.Kernel, F, Main)).ToArray();
        Assert.Equal(run.Attempts.Count(a => a.Outcome == CostBatchOutcome.Committed), batches.Length);
    }

    [Fact]
    public async Task Running_the_whole_log_again_changes_nothing()
    {
        // [SCENARIO] CLAUDE.md "Running cost adjustment twice changes nothing", on the worker that remembers and on a new one.
        var (run, _) = await IssueWaitingAsync();
        await run.DrainAsync();
        var (costs, log) = (run.Costs(), run.Kernel.Log.Count);

        foreach (var restart in new[] { false, true })
        {
            if (restart)
            {
                run.Restart();
            }

            foreach (var recorded in run.Kernel.Log.ToArray())
            {
                await run.HandAsync(recorded);
            }
        }

        Assert.Equal((costs, log), (run.Costs(), run.Kernel.Log.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_duplicate_batch_of_another_worker_is_not_remembered_as_ones_own(bool movementToo)
    {
        // [SCENARIO] Erratum point 2 "not a duplicate": another worker commits the very same batch between this worker's read
        // and its send (and, second case, a person posts the next movement there too). This worker's result is a duplicate;
        // the batch's cost.applied is read for when it arrives, and nothing is left pending.
        var (run, documents) = await IssueWaitingAsync();
        var late = IssueF(Nov(5), 1m);
        run.Gap.BeforeNext(plan =>
        {
            Assert.True(run.Kernel.Execute(WorkerContext, plan).Committed);
            if (movementToo)
            {
                run.Commit(late);
            }

            return Task.CompletedTask;
        });

        var attempts = await run.NextMovementAsync();
        Assert.Contains(attempts, a => a.Outcome == CostBatchOutcome.Duplicate);

        var reads = run.Reads.Calls;
        await run.HandAsync(run.Kernel.Log.First(e => e.Event is CostApplied { FromVersion: 3 }));
        Assert.True(run.Reads.Calls > reads, "The cost.applied of a batch this worker did not commit must be read for.");
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Single(Applied(run.Kernel, F, Shop), a => a.FromVersion == 3);
        Assert.Equal(await CostingRun.ReferenceAsync(movementToo ? [.. documents, late] : documents), run.Costs());
    }

    [Fact]
    public async Task A_stale_batch_is_not_remembered_and_the_rest_is_costed()
    {
        // [SCENARIO] Erratum point 2 "not ... a stale ... batch": two issues of one date wait (batch 3-4); a person costs
        // version 3 between the read and the send, so the worker's batch is refused cost.stale-batch. Version 4 is costed,
        // and the person's cost.applied is read for.
        var (run, documents) = await IssueWaitingAsync();
        var second = IssueF(Nov(4), 1m);
        run.Commit(second);
        run.Gap.BeforeNext(_ =>
        {
            run.Commit(Adjust(F, Shop, toVersion: 3));
            return Task.CompletedTask;
        });

        var attempts = await run.NextMovementAsync();
        Assert.Contains(attempts, a => a.Outcome == CostBatchOutcome.Stale && a.FromVersion == 3);

        var reads = run.Reads.Calls;
        await run.HandAsync(run.Kernel.Log.First(e => e.Event is CostApplied { FromVersion: 3 }));
        Assert.True(run.Reads.Calls > reads, "The cost.applied of a person's batch must be read for.");
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(new[] { (3L, 3L), (4L, 4L) }, Batches(run.Kernel, F, Shop).Skip(2));
        Assert.Equal(await CostingRun.ReferenceAsync([.. documents, second]), run.Costs());
    }

    [Fact]
    public async Task A_refused_batch_is_not_remembered_and_the_same_event_tries_again()
    {
        // [SCENARIO] Erratum point 2 "not ... a refused batch", COST74: the batch is refused; once the cause is gone, the very
        // same event sends it again.
        var refusal = new SwitchedRefusal();
        var (run, documents) = await IssueWaitingAsync(refusal);
        refusal.On = true;
        var movement = Last<StockMovementPosted>(run);

        await run.DrainAsync();
        Assert.Contains(run.Attempts, a => a.Outcome == CostBatchOutcome.Refused && a.Error?.Code == SwitchedRefusal.Code);
        Assert.Equal(2L, run.Kernel.State<CostState>(InventoryStreams.Cost(Company, F, Shop))!.Position);

        refusal.On = false;
        var attempts = await run.HandAsync(movement);
        Assert.Contains(attempts, a => a.Outcome == CostBatchOutcome.Committed && a.FromVersion == 3);
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync(documents), run.Costs());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Two_workers_handed_every_event_leave_nothing_pending(bool secondFirst)
    {
        // [SCENARIO] COST37 with the erratum: two workers that remember, both handed every event of a history with a transfer,
        // in both orders. What one committed, the other never takes for its own.
        var run = CostingRun.Start();
        var other = run.NewWorker();
        Command[] documents = [.. G40Main(), TransferF(Nov(4)), Receipt(Nov(4), Shop, RLine(F, 10m, 4.00m)), IssueF(Nov(5), 8m), IssueF(Nov(6), 1m), Reverse("ST-3", Nov(7))];
        var delivered = run.Kernel.Log.Count;
        for (var i = 0; i < documents.Length; i++)
        {
            run.Execute(documents[i]);
            for (; delivered < run.Kernel.Log.Count; delivered++)
            {
                var recorded = run.Kernel.Log[delivered];
                if (secondFirst == (delivered % 2 == 0))
                {
                    await other.HandleAsync(recorded, Ct);
                    await run.HandAsync(recorded);
                }
                else
                {
                    await run.HandAsync(recorded);
                    await other.HandleAsync(recorded, Ct);
                }
            }
        }

        run.SkipBacklog();
        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync(documents), run.Costs());
    }

    // --- woken by another stream --------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_stream_left_caught_up_is_read_again_when_its_transfers_source_is_costed()
    {
        // [SCENARIO] Erratum point 1 "Its dependants are still handled as before": SHOP is costed and remembered; a transfer
        // from MAIN arrives there while MAIN's own costing is behind. SHOP's movement is handed on first and waits for its
        // source; the source's cost.applied must wake SHOP.
        var run = CostingRun.Start();
        Command[] documents = [Receipt(Nov(2), Shop, RLine(F, 5m, 1.00m)), .. G40Main(), TransferF(Nov(4))];
        run.Commit(documents[0]);
        run.Commit(documents[1]);
        await run.DrainAsync();
        run.Commit(documents[2]);
        run.Commit(documents[3]);
        var shopMovement = run.Kernel.Log.Last(e => e.Stream == InventoryStreams.Stock(Company, F, Shop));

        var early = await run.HandAsync(shopMovement);
        Assert.Contains(early, a => a.Outcome == CostBatchOutcome.SourcePending);
        var mainMovement = run.Kernel.Log.Last(e => e.Stream == InventoryStreams.Stock(Company, F, Main));
        run.SkipBacklog();
        await run.HandAsync(mainMovement); // SHOP's movement event does not come again.
        await run.DrainAsync();

        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync(documents), run.Costs());
    }

    // --- the property ---------------------------------------------------------------------------------------------------

    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[12];

    private static readonly Gen<int[][]> Steps = Step.Array[1, 40];

    private static Command DocumentOf(int[] s, int i)
    {
        static string Swap(string item) => item == W ? F : item;
        var command = InventoryA2PropertyTests.ToCommand(s, i);
        return s[3] % 2 != 0 ? command : command switch
        {
            PostStockReceipt r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockIssue r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockTransfer r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockCount r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            _ => command,
        };
    }

    [Fact]
    public void Property_final_costs_equal_those_of_a_fresh_worker_for_every_event()
    {
        // [SCENARIO] Erratum point 4 "Results are identical" as an invariant: random documents (receipts, issues, transfers,
        // counts, reversals of W, F, P and S), and between them at random: the worker is handed some events or all, restarts,
        // is told of a person's batch (ForgetCaughtUp), is handed an old event again, crashes after a commit, meets a second worker, a person's cost.adjust, or a
        // document posted next to its batch. Once it has seen everything, nothing is pending and every cost, layer, take and
        // balance is what a fresh worker per event gives; running the log again changes nothing.
        Steps.Sample(
            steps =>
            {
                RunPropertyAsync(steps).GetAwaiter().GetResult();
            },
            iter: 80,
            threads: 1,
            print: steps => Json(steps.Select((s, i) => new { action = s[9] % 12, pick = s[10], document = DocumentOf(s, i) })));
    }

    private static async Task RunPropertyAsync(int[][] steps)
    {
        var run = CostingRun.Start();
        var second = run.NewWorker();
        var posted = new List<Command>();
        void Post(Command document)
        {
            posted.Add(document);
            run.Execute(document);
        }

        for (var i = 0; i < steps.Length; i++)
        {
            var (s, pick) = (steps[i], steps[i][10]);
            var document = DocumentOf(s, i);
            var posts = true;
            switch (s[9] % 12)
            {
                case 0:
                    posts = false;
                    run.Gap.BeforeNext(_ =>
                    {
                        Post(document);
                        return Task.CompletedTask;
                    });
                    break;
                case 1:
                    posts = false;
                    run.Gap.AfterNext(_ =>
                    {
                        Post(document);
                        return Task.CompletedTask;
                    });
                    break;
                case 2:
                    run.Restart();
                    break;
                case 3:
                    if (run.Execute(Adjust(new[] { W, F, P, S }[pick % 4], pick % 8 < 4 ? Main : Shop)) is { Committed: true } committed)
                    {
                        run.Forget(committed);
                    }

                    break;
                case 4:
                    await SurviveAsync(() => run.HandAsync(run.Kernel.Log[pick % run.Kernel.Log.Count]));
                    break;
                case 5:
                    run.Gap.AfterNext(_ => throw new InvalidOperationException(Crash));
                    break;
                case 6:
                    await SurviveAsync(() => second.HandleAsync(run.Kernel.Log[run.Kernel.Log.Count - 1 - (pick % Math.Min(4, run.Kernel.Log.Count))], Ct));
                    break;
                case 7:
                    run.Execute(Adjust(new[] { W, F, P, S }[pick % 4], pick % 8 < 4 ? Main : Shop));
                    break;
                default:
                    break;
            }

            if (posts)
            {
                Post(document);
            }

            for (var n = s[11] % 5 == 0 ? int.MaxValue : s[11] % 4; n > 0 && run.Behind; n--)
            {
                await NextOrRestartAsync(run);
            }
        }

        while (run.Behind)
        {
            await NextOrRestartAsync(run);
        }

        run.AssertNothingPending();
        Assert.Equal(await CostingRun.ReferenceAsync([.. posted]), run.Costs());
        CostOracle.AssertStoredCostsEqualRecosting(run.Kernel, Company);

        var (costs, count) = (run.Costs(), run.Kernel.Log.Count);
        while (run.Gap.Waiting == 0 && count > 0)
        {
            await run.HandAsync(run.Kernel.Log[--count]);
        }

        Assert.Equal(costs, run.Costs());
        LedgerAssert.Balanced(run.Kernel);
    }

    /// <summary>Delivers the next event; when the worker crashes, half the time the process restarts, then it comes again.</summary>
    private static async Task NextOrRestartAsync(CostingRun run)
    {
        if (!await SurviveAsync(run.NextAsync) && run.Kernel.Log.Count % 2 == 0)
        {
            run.Restart();
        }
    }

    private const string Crash = "the process stops here";

    /// <summary>False when the worker hit the simulated crash, for one item or for each that failed; any other failure fails the test.</summary>
    private static async Task<bool> SurviveAsync(Func<Task> deliver)
    {
        try
        {
            await deliver();
            return true;
        }
        catch (Exception failure) when (failure is AggregateException several ? several.InnerExceptions.All(IsCrash) : IsCrash(failure))
        {
            return false;
        }

        static bool IsCrash(Exception failure) => failure.GetBaseException().Message == Crash;
    }

    /// <summary>Refuses every <c>cost.adjust</c> while on.</summary>
    private sealed class SwitchedRefusal : IModule, ICommandValidator<AdjustCost>
    {
        public const string Code = "test.switched-refusal";

        public bool On { get; set; }

        public string Name => "test-switched-refusal";

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustCost>(this);

        public IEnumerable<TypedError> Validate(AdjustCost command, IReadContext reads) =>
            On ? [new TypedError(Code, "Switched on.", "itemNo", "test")] : [];
    }
}
