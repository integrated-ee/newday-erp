using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Perf515
{
    /// <summary>
    /// #515 item 4, erratum E89: <c>production.wip-reconciliation</c>'s ledger side is read by the page. A page of n orders
    /// reads at most <see cref="PagedReadProbe.Bound"/>(n) journal entries (plus balance-projection and read-model rows
    /// within the same bound), however long the WIP account's history is, and the same whether or not thousands of WIP
    /// lines of other orders (and lines without a production reference) were posted. The rows stay exactly what they are:
    /// ledger WIP = Σ of the order's WIP lines with its production reference, difference = ledger WIP − (charged −
    /// attributed). The long history uses a test-only module that posts entries straight to 1520 (with or without a
    /// production reference), as PW55's fault injection does.
    /// </summary>
    public sealed class WipReconciliationReadTests
    {
        private const int Page = 10;

        private sealed record Counts(int States, int Entries, int ProjectionRows, int ReadModelRows, int CommittedReads, int ExplainCalls)
        {
            public int Ledger => Entries + ProjectionRows + ReadModelRows;
        }

        private static readonly DateOnly AsOf = new(2027, 1, 31);

        /// <summary>One page of the reconciliation through counting stores, the explain service over a counting history.</summary>
        private static async Task<(List<WipReconciliationRow> Rows, string? Next, Counts Counts)> PageAsync(InMemoryKernel kernel, int limit, string? after = null, IReadOnlyDictionary<string, string>? filters = null)
        {
            var definition = Assert.Single(kernel.Catalog.Queries, q => q.Name == ProductionReadNames.WipReconciliation);
            var store = new CountingStateStore(kernel);
            var history = new CountingKernelHistory(kernel);
            var explain = new CountingExplain(new ExplainService(kernel.Catalog, history));
            var models = new CountingReadModelStore(kernel);
            var committed = new CountingCommittedReads(kernel);
            var scope = new ReadScope(TestContexts.Default.Tenant, Company, store, models, explain) { Committed = committed, Today = AsOf };
            var page = await definition.Read(scope, new QueryRequest(filters ?? new Dictionary<string, string>(), after, limit), Ct);
            Assert.True(page.Rows.Count <= limit);
            return ([.. page.Rows.Cast<WipReconciliationRow>()], page.Next, new Counts(store.StatesRead, history.EntriesRead.Count, history.ProjectionRows, models.RowsRead, committed.Reads, explain.Calls));
        }

        /// <summary>Every row, page by page; <paramref name="bounded"/> also checks each page's journal entries against the bound.</summary>
        private static async Task<List<WipReconciliationRow>> AllAsync(InMemoryKernel kernel, int limit, bool bounded)
        {
            var rows = new List<WipReconciliationRow>();
            string? after = null;
            for (var guard = 0; guard < 10_000; guard++)
            {
                var (page, next, counts) = await PageAsync(kernel, limit, after);
                Assert.True(!bounded || counts.Entries <= PagedReadProbe.Bound(limit), $"A page of {limit} read {counts.Entries} journal entries; at most {PagedReadProbe.Bound(limit)}.");
                rows.AddRange(page);
                if (next is null)
                {
                    return rows;
                }

                after = next;
            }

            throw new InvalidOperationException("The reconciliation did not end.");
        }

        /// <summary>Two orders of the history that the first page of <see cref="Page"/> does not show.</summary>
        private static async Task<(string A, string B)> OffFirstPage(InMemoryKernel kernel, IEnumerable<string> orders)
        {
            var (first, _, _) = await PageAsync(kernel, Page);
            var off = orders.Where(o => first.All(r => r.OrderNo != o)).Take(2).ToArray();
            Assert.Equal(2, off.Length);
            return (off[0], off[1]);
        }

        /// <summary>The order's WIP on 1520 by its production reference, summed from the journal independently.</summary>
        private static decimal LedgerWip(InMemoryKernel kernel, string order) =>
            kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)).Sum(l => l.Amount.Amount);

        /// <summary>
        /// G-K, then G-MO1 (G-K's dates come first, erratum PW-E1), then <paramref name="orders"/> TABLE orders of 1, each
        /// released, with B 4 and SW 16 consumed, 0.5 h CNC and the output of its lot (the workers caught up).
        /// </summary>
        private static (ManufacturingHarness H, string Kit, string Table, List<string> Orders) History(int orders)
        {
            var h = new ManufacturingHarness(ClockedKernel(Givens(), [.. TestModules(), new WipLinesModule()]), Company);
            foreach (var command in GStockM2().Append(StockIn(Nov(1), Plant, RLine(B, 400m, 4.00m), RLine(Sw, 2000m, 0.10m))))
            {
                h.Run(command);
            }

            var kit = GK(h).Order;
            var table = GMo1(h).Order;
            var list = new List<string>();
            for (var i = 0; i < orders; i++)
            {
                var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(6))));
                h.Run(Release(order, Nov(6)));
                h.Run(Consume(order, Nov(7), Comp(1, 4m), Comp(2, 16m)));
                h.Run(Time(order, Nov(7), Op(10, 0.5m)));
                h.Run(Output(order, Nov(8), 1m, lot: $"P-{i}"));
                list.Add(order);
            }

            return (h, kit, table, list);
        }

        /// <summary>
        /// The long history: <paramref name="entries"/> entries of 10 lines each on 1520 across November and December, none
        /// with a production reference (a legacy WIP balance, manual journals), and 40 entries of 10 lines on two orders
        /// that are not on the first page (<paramref name="a"/>, <paramref name="b"/>). Posted straight to the kernel, after
        /// the workers caught up. Returns what each of the two gets.
        /// </summary>
        private static decimal LongHistory(InMemoryKernel kernel, int entries, string a, string b)
        {
            for (var i = 0; i < entries; i++)
            {
                Run(kernel, new PostWipLines(Id(), Nov(10).AddDays(i % 50), $"LW-{i}", 10, 1.00m, null));
            }

            for (var i = 0; i < 40; i++)
            {
                Run(kernel, new PostWipLines(Id(), Nov(10).AddDays(i), $"OW-{i}", 10, 0.01m, i % 2 == 0 ? a : b));
            }

            // Per order: 20 entries × 10 lines × 0.01.
            return 20 * 10 * 0.01m;
        }

        [Fact]
        public async Task E89_a_page_reads_the_ledger_by_the_page_however_long_the_WIP_history()
        {
            // [SCENARIO] E89 (#515 item 4): 30 TABLE orders after G-K and G-MO1; first page of 10. Then 300 more entries of
            // 10 unreferenced 1520 lines and 40 entries of 10 lines on two orders off that page (3,400 more WIP lines): the
            // first page reads at most Bound(10) journal entries and not more than before; its rows are unchanged.
            var (h, kit, table, orders) = History(30);
            var (before, _, short_) = await PageAsync(h.Kernel, Page);
            var (a, b) = await OffFirstPage(h.Kernel, [kit, table, .. orders]);

            LongHistory(h.Kernel, 300, a, b);
            var (after, _, long_) = await PageAsync(h.Kernel, Page);

            Assert.Equal(before, after);
            var detail = $"short history {short_}; long history {long_}";
            Assert.True(long_.Ledger <= PagedReadProbe.Bound(Page), $"A page of {Page} must read its ledger side by the page (at most {PagedReadProbe.Bound(Page)}). " + detail);
            Assert.True(long_.Ledger <= short_.Ledger + 2, "The ledger read must not grow with WIP lines of other orders or without a reference. " + detail);
            Assert.True(long_.States <= PagedReadProbe.Bound(Page), "States read by the page (PW57). " + detail);

            // Every later page too.
            Assert.Equal(32, (await AllAsync(h.Kernel, Page, bounded: true)).Count);
        }

        [Fact]
        public async Task E89_every_row_is_exactly_what_the_ledger_and_the_cost_stream_say()
        {
            // [SCENARIO] E89 exactness (MF110, PW54, PW55): on the long history every order is listed once; ledger WIP is the
            // journal's sum of its referenced 1520 lines; difference = ledger WIP − (charged − attributed); the two
            // orders it touched differ by exactly the 2.00 posted on each, every other order by 0.00; charged and attributed
            // are what they were before the long history (the lines touch no cost stream). Green today; it must stay green.
            var (h, kit, table, orders) = History(30);
            var plain = (await AllAsync(h.Kernel, Page, bounded: false)).ToDictionary(r => r.OrderNo, StringComparer.Ordinal);
            var (a, b) = await OffFirstPage(h.Kernel, [kit, table, .. orders]);
            var injected = LongHistory(h.Kernel, 300, a, b);

            var rows = await AllAsync(h.Kernel, Page, bounded: false);

            Assert.Equal(orders.Count + 2, rows.Count);
            Assert.Equal(rows.Count, rows.Select(r => r.OrderNo).Distinct(StringComparer.Ordinal).Count());
            foreach (var row in rows)
            {
                Assert.Equal(LedgerWip(h.Kernel, row.OrderNo), row.LedgerWip);
                Assert.Equal(row.LedgerWip - (row.Charged - row.Attributed), row.Difference);
                Assert.Equal((plain[row.OrderNo].Charged, plain[row.OrderNo].Attributed), (row.Charged, row.Attributed));
                Assert.Equal(row.OrderNo == a || row.OrderNo == b ? injected : 0.00m, row.Difference);
                Assert.Equal(0.00m, plain[row.OrderNo].Difference);
            }
        }

        [Fact]
        public async Task E89_the_G_V_history_reconciles_to_zero_on_every_page()
        {
            // [SCENARIO] E89 exactness on M2's G-V (specific serial machines, shipments, reversals; all 17 steps): one row
            // per order, ledger WIP = the journal's referenced 1520 lines, difference 0.00 — as before the change (green
            // today; it must stay green). Pages of 1, so every page boundary is crossed.
            var h = NewHarness();
            var docs = GV(h);

            var rows = await AllAsync(h.Kernel, 1, bounded: false);

            var row = Assert.Single(rows, r => r.OrderNo == docs.Order);
            Assert.Equal(LedgerWip(h.Kernel, docs.Order), row.LedgerWip);
            Assert.Equal(0.00m, row.Difference);
            Assert.Equal(row.Charged - row.Attributed, row.LedgerWip);
        }

        [Fact]
        public async Task Issue538_summary_surfaces_unreferenced_WIP_lines_in_O1_and_explains_them_without_cost_object()
        {
            var (h, kit, table, orders) = History(10);
            var definition = Assert.Single(h.Kernel.Catalog.Queries, q => q.Name == ProductionReadNames.WipReconciliation);
            var scope = new ReadScope(TestContexts.Default.Tenant, Company, h.Kernel, h.Kernel, new ExplainService(h.Kernel.Catalog, h.Kernel))
            {
                Committed = h.Kernel,
                Today = AsOf,
            };

            // Before unreferenced manual lines: WIP account balance == referenced ledger WIP, unreferenced == 0, no warning.
            var cleanPage = await definition.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, Page), Ct);
            var cleanSummary = Assert.IsType<WipReconciliationSummary>(cleanPage.Summary);
            Assert.Equal(0.00m, cleanSummary.UnreferencedDifference);
            Assert.Equal(cleanSummary.AccountBalance, cleanSummary.ReferencedLedgerWip);
            Assert.Empty(cleanSummary.Warnings);

            // Post 300 unreferenced entries of 10 × 1.00 = 3,000.00 on 1520 plus 40 referenced entries (4.00) on two orders.
            var (a, b) = await OffFirstPage(h.Kernel, [kit, table, .. orders]);
            LongHistory(h.Kernel, 300, a, b);

            var dirtyPage = await definition.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, Page), Ct);
            var summary = Assert.IsType<WipReconciliationSummary>(dirtyPage.Summary);
            Assert.Equal(3000.00m, summary.UnreferencedDifference);
            Assert.Equal(summary.ReferencedLedgerWip + 3000.00m, summary.AccountBalance);
            var accountSummary = Assert.Single(summary.Accounts, acc => acc.Account == Wip);
            Assert.Equal(3000.00m, accountSummary.UnreferencedDifference);
            Assert.Equal(new BalanceTarget(Account: Wip, WithoutCostObject: true), accountSummary.ExplainUnreferenced);

            var warning = Assert.Single(summary.Warnings);
            Assert.Equal(ProductionErrors.WipUnreferencedBalance, warning.Code);
            Assert.Equal(Wip, warning.Args!["account"]);
            Assert.Equal("3000.00", warning.Args["balance"]);

            // Following the next step explains only the 300 unreferenced entries totalling 3,000.00.
            var explanation = await scope.Explain.ExplainAsync(TestContexts.Default, new ExplainRequest(accountSummary.ExplainUnreferenced, MaxEntries: 10), Ct);
            Assert.NotNull(explanation);
            Assert.Equal(3000.00m, explanation.Amount);
            Assert.Equal(300, explanation.EntryCount);
            Assert.True(explanation.Truncated);
            Assert.All(explanation.Entries.SelectMany(e => e.Lines), l => Assert.Null(l.Line.CostObject));
        }
    }

    /// <summary>
    /// Test-only: posts one balanced entry of <paramref name="Lines"/> lines of <paramref name="Amount"/> each on the WIP
    /// account (1520), with the production reference of <paramref name="OrderNo"/> or none, against overhead absorption
    /// (4430). Never shipped.
    /// </summary>
    [ContractName("perfwip.post-lines")]
    public sealed record PostWipLines(Guid CommandId, DateOnly PostingDate, string DocumentNo, int Lines, decimal Amount, string? OrderNo) : Command(CommandId);

    [ContractName("perfwip.posted")]
    public sealed record WipLinesPosted(string DocumentNo) : Event;

    public sealed record WipLinesState(string DocumentNo);

    public sealed class WipLinesModule : IModule
    {
        public const string Category = "perfwip.entry";

        public string Name => "perfwip";

        public void Register(IModuleBuilder builder) => builder
            .Event<WipLinesPosted>()
            .Projection<WipLinesState>(Category, (_, e) => e is WipLinesPosted p ? new WipLinesState(p.DocumentNo) : null)
            .Handle<PostWipLines>(Post);

        private static Decision Post(PostWipLines c, IReadContext reads)
        {
            var eur = new Currency("EUR", 2);
            var reference = c.OrderNo is null ? null : new CostObjectRef(CostObjectKinds.ProductionOrder, c.OrderNo);
            var lines = Enumerable.Range(0, c.Lines)
                .Select(_ => new JournalLine(Wip, new Money(c.Amount, eur), Dimensions.None, Description: "WIP line", CostObject: reference))
                .Append(new JournalLine(OverheadAbsorption, new Money(-c.Amount * c.Lines, eur), Dimensions.None, Description: "WIP line"));
            var entry = new JournalEntry(c.PostingDate, lines, c.DocumentNo, "WIP lines");
            return Decision.Emit(StreamId.For(Category, c.CommandId), new WipLinesPosted(c.DocumentNo)).AndPost(entry);
        }
    }
}
