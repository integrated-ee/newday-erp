using System.Globalization;
using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostCloseRowsKit;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// The rows behind the close blocker <c>cost.pending</c> (<see cref="CostCloseRows"/>, #771,
/// docs/adr/0064-cost-pending-close-rows.md) themselves: what postings and batches write, and what a period close takes
/// out. <c>CostPendingOpenSet*</c> judge them by what the close answers and reads. Cost notices and forwarding pages need
/// production: the manufacturing tests have them.
/// </summary>
public sealed class CostCloseRowsTests(ITestOutputHelper output)
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);

    private static readonly DateOnly[] Months = [Oct1, Nov(1), December(1)];

    private static DateOnly EndOf(DateOnly start) => start.AddMonths(1).AddDays(-1);

    private static string[] Rows(CostingHarness costing) => CostCloseRowsKit.Rows(Company, costing.Kernel.Streams());

    /// <summary>The <c>cost.pending</c> blockers of a month.</summary>
    private static string[] BlockersOf(CostingHarness costing, DateOnly month) =>
        CostPendingOpenSetKit.Sync(BlockersAsync(costing.Kernel, Company, month, EndOf(month)));

    /// <summary>The rows are the scan's, and so are the <c>cost.pending</c> blockers of every month.</summary>
    private static void Check(CostingHarness costing)
    {
        var scan = AssertTheRowsAreTheScan(Company, costing.Kernel.Streams(), costing.Kernel.Log);
        foreach (var month in Months)
        {
            Assert.Equal(Blockers(scan, EndOf(month)), BlockersOf(costing, month));
        }
    }

    // ---- the keys ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("FILTER", "SHOP", 0xBC9E6261FBEA678BUL)]
    [InlineData("FILTER", "MAIN", 0x208F041C06218436UL)]
    [InlineData("WIDGET", "MAIN", 0x9E7CB539AAE3A6A0UL)]
    [InlineData("PAINT", "SHOP", 0x1E420AC7082C68B7UL)]
    [InlineData("SCANNER", "MAIN", 0xD7EC5B066B4CD7A0UL)]
    [InlineData("I-001", "SHOP", 0x0BAB2BE56CB1CD98UL)]
    [InlineData("I-001", "MAIN", 0xA774D66E1411ABC1UL)]
    public void The_rows_of_an_item_and_location_never_change(string item, string location, ulong hash)
    {
        // An existing database has its rows under these keys, so another hash or number of rows needs a refold (ADR 0064).
        // The hashes are FNV-1a 64 of item:location, computed outside this code.
        const int posted = 256, reached = 8;
        Assert.Equal((posted, reached), (CostCloseRows.PostedBuckets, CostCloseRows.ReachedBuckets));

        var pair = CostCloseRows.Pair(item, location);
        StreamId Row(string category, ulong bucket) => StreamId.For(category, string.Create(CultureInfo.InvariantCulture, $"{Company.Value:D}:{bucket:D3}"));
        Assert.Equal(Row("inventory.cost-posted", hash % posted), CostCloseRows.PostedRow(Company, CostCloseRows.Bucket(pair, posted)));
        Assert.Equal(Row("inventory.cost-reached", hash % reached), CostCloseRows.ReachedRow(Company, CostCloseRows.Bucket(pair, reached)));
    }

    [Fact]
    public void A_catalogue_of_5000_items_at_two_locations_spreads_evenly_over_the_rows()
    {
        // The point of the buckets, however the numbers run: two postings of different items write the same row as rarely as the
        // number of rows allows (that is what makes one wait for the other), and no row is much larger than the others.
        foreach (var step in new[] { 1, 2, 10 })
        {
            var pairs = Enumerable.Range(1, 5000)
                .SelectMany(i => new[] { Main, Shop }, (i, location) => CostCloseRows.Pair(string.Create(CultureInfo.InvariantCulture, $"SKU-{i * step:D6}"), location))
                .ToArray();
            foreach (var buckets in new[] { CostCloseRows.PostedBuckets, CostCloseRows.ReachedBuckets })
            {
                var sizes = pairs.CountBy(p => CostCloseRows.Bucket(p, buckets)).Select(b => b.Value).ToArray();
                Assert.Equal(buckets, sizes.Length);
                var together = sizes.Sum(s => s * (s - 1.0)) / (pairs.Length * (pairs.Length - 1.0));
                Assert.InRange(together * buckets, 0.95, 1.05);
                Assert.InRange(sizes.Max(), 0, 1.5 * pairs.Length / buckets);
            }
        }
    }

    [Fact]
    public void A_row_is_stored_with_one_text_an_entry()
    {
        // An existing database has its rows in this form. An entry is read from its end: an item number may hold anything.
        var posted = new CostPostedRow([new CostVersion("FILTER:SHOP", 3, Nov(5)), new CostVersion("NUT 5 2026-01-01:MAIN", 12, December(31))]);
        var stored = KernelJson.Serialize(posted);
        Assert.Equal("""{"pairs":["FILTER:SHOP 3 2026-11-05","NUT 5 2026-01-01:MAIN 12 2026-12-31"]}""", stored);
        Assert.Equal(posted.Pairs, JsonSerializer.Deserialize<CostPostedRow>(stored, KernelJson.Options)!.Pairs);
        Assert.Equal("""{"pairs":[],"paged":["FILTER:SHOP"]}""", KernelJson.Serialize(new CostReachedRow([], ["FILTER:SHOP"])));

        foreach (var broken in new[] { "", "FILTER:SHOP", "FILTER:SHOP 3", "3 2026-11-05", " 3 2026-11-05", "FILTER:SHOP 3 05.11.2026", "FILTER:SHOP -3 2026-11-05", "FILTER:SHOP x 2026-11-05" })
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CostVersion>(JsonSerializer.Serialize(broken), KernelJson.Options));
        }
    }

    // ---- postings and batches ----------------------------------------------------------------------------------------------

    [Fact]
    public void Every_document_says_which_movement_is_the_last_and_every_batch_how_far_it_got()
    {
        // [SCENARIO] Receipts, an issue, a transfer and its reversal: each gives the items and locations it moved its own
        // version; a refused one (backdated) changes nothing. A batch says the version it reached, also when it stops short.
        var costing = NewCosting();
        costing.Stop();
        void Step(Command command, params string[] rows)
        {
            costing.Run(command);
            Assert.Equal(rows, Rows(costing));
            Check(costing);
        }

        Step(Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)), "FILTER:SHOP 0/1");
        Step(Receipt(Nov(5), Main, RLine(F, 10m, 2.00m, A01)), "FILTER:MAIN 0/1", "FILTER:SHOP 0/1");
        Step(IssueF(Nov(4), 1m), "FILTER:MAIN 0/1", "FILTER:SHOP 0/2");
        var refused = costing.Execute(Receipt(Nov(3), Shop, RLine(F, 5m, 3.00m)));
        Assert.Equal(InventoryErrors.Backdated, Assert.Single(refused.Errors).Code);
        Assert.Equal(["FILTER:MAIN 0/1", "FILTER:SHOP 0/2"], Rows(costing));
        Step(Receipt(Nov(4), Shop, RLine(F, 5m, 3.00m)), "FILTER:MAIN 0/1", "FILTER:SHOP 0/3");
        Step(Adjust(F, Shop, toVersion: 1), "FILTER:MAIN 0/1", "FILTER:SHOP 1/3");
        Step(Adjust(F, Main), "FILTER:MAIN 1/1", "FILTER:SHOP 1/3");
        Step(Adjust(F, Shop), "FILTER:MAIN 1/1", "FILTER:SHOP 3/3");

        var transfer = costing.Run(TransferF(Nov(6), 4m));
        Assert.Equal(["FILTER:MAIN 1/2", "FILTER:SHOP 3/4"], Rows(costing));
        Step(Adjust(F, Main), "FILTER:MAIN 2/2", "FILTER:SHOP 3/4");
        Step(Adjust(F, Shop), "FILTER:MAIN 2/2", "FILTER:SHOP 4/4");
        Step(Reverse(Emitted<StockMovementPosted>(transfer)[0].DocumentNo, Nov(7)), "FILTER:MAIN 2/3", "FILTER:SHOP 4/5");
        Step(Adjust(F, Shop), "FILTER:MAIN 2/3", "FILTER:SHOP 5/5");
        Step(Adjust(F, Main), "FILTER:MAIN 3/3", "FILTER:SHOP 5/5");
        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
    }

    [Fact]
    public void Whichever_of_a_posting_and_a_batch_commits_first_the_rows_are_the_same()
    {
        // [INVARIANT] A batch that names its last version, as the worker's do, and an issue or a transfer of the same items and
        // locations: the very same rows in either order, their versions included. CostCloseRowsPostgresTests has them commit
        // between each other's phases.
        static string After(params Command[] commands)
        {
            var costing = NewCosting();
            costing.Stop();
            costing.Run(Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)));
            costing.Run(Receipt(Nov(2), Main, RLine(F, 10m, 2.00m, A01)));
            foreach (var command in commands)
            {
                costing.Run(command);
            }

            Check(costing);
            return CostCloseRowsKit.Text(costing.Kernel.Streams());
        }

        Command shop = Adjust(F, Shop, toVersion: 1);
        Command main = Adjust(F, Main, toVersion: 1);
        Command issue = IssueF(Nov(2), 1m);
        Assert.Equal(After(issue, shop), After(shop, issue));
        Command transfer = TransferF(Nov(2), 4m);
        Assert.Equal(After(transfer, shop, main), After(shop, main, transfer));
        Assert.Equal(After(transfer, shop, main), After(shop, transfer, main));
    }

    // ---- the period close ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_period_close_takes_out_what_moved_last_before_the_period_and_nothing_else()
    {
        // [SCENARIO] At SHOP, I-001 moved last in October, I-002 in November, I-003 in October and in December (that one not
        // costed), I-004 first in November. The close of November takes out I-001 alone, and only when it commits.
        string[] nos = ["I-001", "I-002", "I-003", "I-004"];
        var costing = NewCosting([new ReopenPeriod(Id(), Oct1), .. nos.Select(no => Item(no, "Part " + no, "PCS"))]);
        costing.Run(Receipt(new DateOnly(2026, 10, 5), Shop, RLine(nos[0], 10m, 1.00m), RLine(nos[1], 10m, 1.00m), RLine(nos[2], 10m, 1.00m)));
        costing.Run(Receipt(Nov(5), Shop, RLine(nos[1], 10m, 1.00m), RLine(nos[3], 10m, 1.00m)));
        costing.Stop();
        costing.Run(Receipt(December(5), Shop, RLine(nos[2], 10m, 1.00m)));
        void After(Command command, params string[] rows)
        {
            costing.Run(command);
            Assert.Equal(rows, Rows(costing));
            Check(costing);
        }

        void Unchanged(Func<ExecutionResult> run, params string[] errors)
        {
            var before = CostCloseRowsKit.Text(costing.Kernel.Streams());
            Assert.Equal(errors, run().Errors.Select(e => e.Code));
            Assert.Equal(before, CostCloseRowsKit.Text(costing.Kernel.Streams()));
        }

        string[] blocked = [PeriodErrorCodes.CloseBlocked, InventoryErrors.CostPending];
        After(new ClosePeriod(Id(), Oct1), "I-001:SHOP 1/1", "I-002:SHOP 2/2", "I-003:SHOP 1/2", "I-004:SHOP 1/1");

        // Refused, only simulated, or refused with the posting that blocks it in the same plan: nothing changes.
        Unchanged(() => costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1)))));
        Unchanged(() => costing.Kernel.Execute(TestContexts.Default, new CommandPlan(Id(), [Issue(Nov(6), Shop, ILine(nos[1], 1m)), new ClosePeriod(Id(), Nov(1))])), blocked);
        After(Issue(Nov(6), Shop, ILine(nos[1], 1m)), "I-001:SHOP 1/1", "I-002:SHOP 2/3", "I-003:SHOP 1/2", "I-004:SHOP 1/1");
        Unchanged(() => costing.Execute(new ClosePeriod(Id(), Nov(1))), blocked);

        // The last batch and the close in one plan: the close counts what the batch before it costed. I-003 stays for its
        // December movement; the October one, the last it was costed through, is forgotten with the rest of October.
        var closed = costing.Kernel.Execute(TestContexts.Default, new CommandPlan(Id(), [Adjust(nos[1], Shop), new ClosePeriod(Id(), Nov(1))]));
        Assert.True(closed.Committed, Json(closed.Errors));
        Assert.Equal(["I-002:SHOP 3/3", "I-003:SHOP 0/2", "I-004:SHOP 1/1"], Rows(costing));
        Check(costing);

        // Reopened: nothing comes back by itself, for all of it is costed. A movement brings its item and location back, and
        // it blocks the close from its own version.
        After(new ReopenPeriod(Id(), Nov(1)), "I-002:SHOP 3/3", "I-003:SHOP 0/2", "I-004:SHOP 1/1");
        After(Issue(Nov(30), Shop, ILine(nos[0], 1m)), "I-001:SHOP 0/2", "I-002:SHOP 3/3", "I-003:SHOP 0/2", "I-004:SHOP 1/1");
        Unchanged(() => costing.Execute(new ClosePeriod(Id(), Nov(1))), blocked);
        Assert.Equal(["I-001:SHOP 2026-11-30 version 2"], BlockersOf(costing, Nov(1)));
        After(Adjust(nos[0], Shop), "I-001:SHOP 2/2", "I-002:SHOP 3/3", "I-003:SHOP 0/2", "I-004:SHOP 1/1");
        After(new ClosePeriod(Id(), Nov(1)), "I-001:SHOP 2/2", "I-002:SHOP 3/3", "I-003:SHOP 0/2", "I-004:SHOP 1/1");

        // December: I-003 blocks it; costed, it alone moved in December.
        Unchanged(() => costing.Execute(new ClosePeriod(Id(), December(1))), blocked);
        After(Adjust(nos[2], Shop), "I-001:SHOP 2/2", "I-002:SHOP 3/3", "I-003:SHOP 2/2", "I-004:SHOP 1/1");
        After(new ClosePeriod(Id(), December(1)), "I-003:SHOP 2/2");
        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
    }

    [Fact]
    public void Of_an_item_and_location_that_moved_only_after_the_period_the_close_reads_one_movement()
    {
        // [SCENARIO] Three items with two movements in December that are not costed: I-001 was costed in November, I-002 is new,
        // and I-003 was costed in October, which the close of November made the rows forget. The close of November reads of the
        // first two the movement after the last one costed and nothing else: it is dated after the period, so the later one is
        // too. For I-003 it takes the first movement, which is old, so it asks the cost stream which one is next. December
        // reads the cost stream of all three, for they block it. No cost inbox is read: no notice waits.
        string[] nos = ["I-001", "I-002", "I-003"];
        var costing = NewCosting([new ReopenPeriod(Id(), Oct1), .. nos.Select(no => Item(no, "Part " + no, "PCS"))]);
        costing.Run(Receipt(new DateOnly(2026, 10, 5), Shop, RLine(nos[2], 10m, 1.00m)));
        costing.Run(Receipt(Nov(5), Shop, RLine(nos[0], 10m, 1.00m)));
        costing.Run(new ClosePeriod(Id(), Nov(1)));
        costing.Run(new ReopenPeriod(Id(), Nov(1)));
        costing.Stop();
        costing.Run(Receipt(December(1), Shop, [.. nos.Select(no => RLine(no, 10m, 1.00m))]));
        costing.Run(Issue(December(2), Shop, [.. nos.Select(no => ILine(no, 1m))]));
        Assert.Equal(["I-001:SHOP 1/3", "I-002:SHOP 0/2", "I-003:SHOP 0/3"], Rows(costing));

        string[] Read(DateOnly month) =>
        [
            .. costing.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), month))).Steps
                .SelectMany(step => step.Reads).Select(read => read.Stream.ToString()).Where(name => nos.Any(no => name.Contains(no, StringComparison.Ordinal))).Order(StringComparer.Ordinal),
        ];
        static string[] Names(params StreamId[] names) => [.. names.Select(name => name.ToString()).Order(StringComparer.Ordinal)];
        StreamId Movement(int item, long version) => InventoryStreams.Movement(Company, nos[item], Shop, version);
        StreamId Cost(int item) => InventoryStreams.Cost(Company, nos[item], Shop);
        Assert.Equal(Names(Movement(0, 2), Movement(1, 1), Movement(2, 1), Cost(2), Movement(2, 2)), Read(Nov(1)));
        Assert.Empty(BlockersOf(costing, Nov(1)));
        Assert.Equal(Names(Movement(0, 2), Cost(0), Movement(1, 1), Cost(1), Movement(2, 1), Cost(2), Movement(2, 2)), Read(December(1)));
        Assert.Equal(["I-001:SHOP 2026-12-01 version 2", "I-002:SHOP 2026-12-01 version 1", "I-003:SHOP 2026-12-01 version 2"], BlockersOf(costing, December(1)));
        Check(costing);
    }

    [Fact]
    public void A_later_period_closed_first_does_not_lose_what_is_posted_before_it_afterwards()
    {
        // [SCENARIO] December closes while November is open: FILTER:SHOP, last moved in November, is taken out. An issue in
        // November brings it back, and it blocks November and December from there, also when December is closed again.
        var costing = NewCosting(G10());
        costing.Run(new ClosePeriod(Id(), December(1)));
        Assert.Empty(Rows(costing));
        costing.Stop();
        costing.Run(IssueF(Nov(20), 1m));
        costing.Run(new ReopenPeriod(Id(), December(1)));
        Assert.Equal(["FILTER:SHOP 0/3"], Rows(costing));
        Check(costing);

        foreach (var month in new[] { Nov(1), December(1) })
        {
            var refused = costing.Execute(new ClosePeriod(Id(), month));
            Assert.Equal((F, "2026-11-20", "3"), (refused.Errors[1].Args!["item"], refused.Errors[1].Args!["date"], refused.Errors[1].Args!["version"]));
        }

        costing.Run(Adjust(F, Shop));
        costing.Run(new ClosePeriod(Id(), December(1)));
        Assert.Empty(Rows(costing));
        Check(costing);
        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
    }

    [Fact]
    public void A_period_event_makes_the_worker_cost_what_is_pending_in_the_order_it_first_moved()
    {
        // [SCENARIO] The worker missed three receipts. A period that reopens makes it look for what is pending, and it costs the
        // items in the order they first moved in, as before #771: that order decides which of them gets the lower CA number, so
        // it must not depend on how the rows are split or sorted.
        string[] nos = ["I-003", "I-001", "I-002"];
        var costing = NewCosting([.. nos.Select(no => Item(no, "Part " + no, "PCS"))]);
        costing.Stop();
        foreach (var no in nos)
        {
            costing.Run(Receipt(Nov(2), Shop, RLine(no, 10m, 1.00m)));
        }

        costing.SkipBacklog();
        costing.Attempts.Clear();
        costing.Start();
        Assert.Empty(costing.Attempts);
        costing.Run(new ReopenPeriod(Id(), Oct1));

        Assert.Equal(nos, costing.Attempts.Select(a => a.ItemNo));
        Assert.All(costing.Attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));
        Assert.Equal(["I-001:SHOP 1/1", "I-002:SHOP 1/1", "I-003:SHOP 1/1"], Rows(costing));
    }

    // ---- random histories -----------------------------------------------------------------------------------------------------

    /// <summary>s[0..8] as the A2 generator reads them; s[9] picks the step and whether a document is backdated.</summary>
    internal static readonly Gen<int[][]> Steps = Gen.Int[0, 9999].Array[10].Array[15, 50];

    /// <summary>
    /// October to December 2026, a day or so a step: the A2 generator's documents, one in eight dated up to 20 days back (kept
    /// or refused); a person's batches, some short; the worker stopped and started; months closed, in any order, on their own
    /// or behind a batch or a document in one plan; months reopened. What is refused is part of the history.
    /// </summary>
    /// <param name="steps">The steps.</param>
    /// <param name="check">Runs after every step.</param>
    /// <param name="closed">Gets the result of every <c>period.close</c>, and the rows before it.</param>
    internal static CostingHarness Run(int[][] steps, Action<CostingHarness>? check = null, Action<CostingHarness, ExecutionResult, string[]>? closed = null)
    {
        var costing = NewCosting(new ReopenPeriod(Id(), Oct1));
        for (var i = 0; i < steps.Length; i++)
        {
            var s = steps[i];
            var today = Oct1.AddDays(1 + (i * 89 / steps.Length));
            var month = Months[s[0] % 5 == 0 ? s[1] % 3 : Math.Max(0, today.Month - 11)];
            var document = CostPendingOpenSetKit.Dated(InventoryA2PropertyTests.ToCommand(s, i), today.AddDays(s[9] / 100 % 8 == 0 ? -(s[4] % 20) : 0));
            Command batch = Adjust(new[] { W, F, P, S }[s[2] % 4], s[3] % 2 == 0 ? Main : Shop, toVersion: null);
            void Close(params Command[] first)
            {
                var before = Rows(costing);
                var result = costing.Kernel.Execute(InventoryA2TestData.AnnaPosts, new CommandPlan(Id(), [.. first, new ClosePeriod(Id(), month)]));
                closed?.Invoke(costing, result, before);
                if (!costing.Stopped)
                {
                    costing.Quiesce();
                }
            }

            switch (s[9] % 100)
            {
                case < 58:
                    costing.Execute(document, InventoryA2TestData.AnnaPosts);
                    break;
                case < 70:
                    costing.Execute(batch);
                    break;
                case < 75:
                    costing.Stop();
                    break;
                case < 82:
                    costing.Start();
                    break;
                case < 90:
                    Close();
                    break;
                case < 93:
                    Close(batch);
                    break;
                case < 95:
                    Close(document);
                    break;
                default:
                    costing.Execute(new ReopenPeriod(Id(), month));
                    break;
            }

            check?.Invoke(costing);
        }

        return costing;
    }

    [Fact]
    public void After_every_step_of_a_random_history_with_closed_months_the_rows_and_the_blockers_are_the_scans()
    {
        // [PROPERTY] #771 / ADR 0064. After every step the rows say of each item and location what is so, together they give
        // exactly the pending ones, they have lost exactly what the closes have passed, and the cost.pending blockers of every
        // month are the full scan's. At the end a replay rebuilds identical state.
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal)
        {
            ["a close"] = 0,
            ["a close refused for a pending cost"] = 0,
            ["a close that takes something out"] = 0,
            ["a close with something pending after the period"] = 0,
            ["an item and location that comes back"] = 0,
        };
        static IEnumerable<string> Pairs(string[] rows) => rows.Select(r => r.Split(' ')[0]);

        Steps.Sample(
            steps =>
            {
                var taken = new HashSet<string>(StringComparer.Ordinal);
                var end = Run(
                    steps,
                    costing =>
                    {
                        Check(costing);
                        seen["an item and location that comes back"] += Pairs(Rows(costing)).Count(taken.Remove);
                    },
                    (costing, result, before) =>
                    {
                        if (!result.Committed)
                        {
                            seen["a close refused for a pending cost"] += result.Errors.Any(e => e.Code == InventoryErrors.CostPending) ? 1 : 0;
                            return;
                        }

                        var gone = Pairs(before).Except(Pairs(Rows(costing)), StringComparer.Ordinal).ToArray();
                        taken.UnionWith(gone);
                        seen["a close"]++;
                        seen["a close that takes something out"] += gone.Length > 0 ? 1 : 0;
                        seen["a close with something pending after the period"] += Left(Company, costing.Kernel.Streams()).Length > 0 ? 1 : 0;
                    });
                ReplayAssert.RebuildsIdenticalState(end.Kernel);
            },
            iter: 100,
            threads: 1);

        foreach (var (what, times) in seen)
        {
            output.WriteLine($"{what}: {times}");
        }

        Assert.All(seen, s => Assert.True(s.Value > 0, $"No history reached: {s.Key}."));
    }
}
