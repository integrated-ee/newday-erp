using System.Reflection;
using System.Runtime.ExceptionServices;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §6 on PostgreSQL (needs Docker): G63 (what the revaluation does not use does not rerun it while it
/// waits between its phases), G64 (what it uses does, and it never commits a result from the items as they were), G66
/// (a database of the release before gets the rows folded from its log on first use, the retired rows dropped), and the
/// invariants "on PostgreSQL the same histories give the same rows and revaluations as in memory" and "rebuilding gives
/// the same rows (states and versions)".
/// </summary>
public sealed class RevaluationOpenItemsPostgresTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private static RevaluedItem Pi1At095 => new("PI-1", V, Payables, Usd, -1000.00m, -920.00m, 0.95m, -950.00m, -30.00m);

    private static RevaluedItem Si1At095 => new("SI-1", C, Receivables, Usd, 124.00m, 114.08m, 0.95m, 117.80m, 3.72m);

    private static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Events, s.JournalEntries, s.Numbers, s.Errors }).ToArray());

    private static async Task<ExecutionResult> MustAsync(IKernel kernel, Command command, CommandContext? context = null)
    {
        var result = await kernel.ExecuteAsync(context ?? TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static async Task GivenAsync(IKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            _ = await MustAsync(kernel, command);
        }
    }

    /// <summary>The rows of both categories of the default company on PostgreSQL, as <see cref="OpenItemsKit.RowSnapshot(InMemoryKernel)"/> writes them.</summary>
    internal static async Task<SortedDictionary<string, string>> RowSnapshotAsync(PostgresKernel kernel)
    {
        var rows = new List<KeyValuePair<StreamId, StreamSnapshot>>();
        foreach (var category in new[] { OpenCategory, ActivityCategory })
        {
            string? after = null;
            while (true)
            {
                var page = await kernel.ListStatesAsync(TestContexts.Default.Tenant, category, CompanyKey(Company) + ":", after, 500, Ct);
                rows.AddRange(page.Select(r => KeyValuePair.Create(r.Stream, new StreamSnapshot(r.State, r.Version))));
                if (page.Count < 500)
                {
                    break;
                }

                after = page[^1].Stream.Key;
            }
        }

        return RowSnapshot(rows);
    }

    /// <summary>A kernel whose BetweenPhases hook commits <paramref name="interfering"/> from another kernel when the target plan first waits.</summary>
    private sealed class Interference
    {
        public Guid Target { get; set; }

        public PostgresKernel? Other { get; set; }

        public Command[] Interfering { get; set; } = [];

        public List<int> Attempts { get; } = [];

        public ExecutionResult? Committed { get; private set; }

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != Target)
                {
                    return;
                }

                Attempts.Add(attempt);
                if (attempt == 0)
                {
                    Committed = await Other!.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Interfering), ct);
                    Assert.True(Committed.Committed && Committed.Succeeded, Json(Committed.Errors));
                }
            },
        };
    }

    private static Command[] Section6Givens() => [NewCompany(), ApplyPack(), .. Section6Setup(), SalesInvoice(), PurchaseInvoice(1000.00m)];

    // --- G63 ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task G63_changes_the_revaluation_does_not_use_commit_while_it_waits_and_it_commits_on_its_first_decision()
    {
        // [SCENARIO] G63. SI-3 (14) 50.00 USD posted 5 Oct, paid in full 10 Oct; SI-5 (08) 40.00 EUR; SI-8 (15, PI-1's
        // bucket) 20.00 USD posted 2 Dec; 10.00 of SI-1 (04) paid 1 Dec. EUR invoices fill SI-2, SI-4, SI-6 and SI-7, so
        // the numbers, and so the buckets, are the spec's.
        var database = await postgres.CreateDatabaseAsync();
        var interference = new Interference();
        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Hooks = interference.Hooks }, Ct);
        await using var other = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        interference.Other = other;
        await GivenAsync(kernel, Section6Givens());
        await GivenAsync(kernel, SaleOf(1.00m, Oct(1), currency: null), SaleOf(50.00m, Oct(5)));
        await GivenAsync(kernel, Receive(50.00m, Oct(10), "SI-3"), SaleOf(1.00m, Oct(1), currency: null), SaleOf(40.00m, Nov(6), currency: null));
        await GivenAsync(kernel, SaleOf(1.00m, Oct(1), currency: null), SaleOf(1.00m, Oct(1), currency: null));
        var si8 = await MustAsync(kernel, SaleOf(20.00m, Dec(2)));
        Assert.Equal("SI-8", NumberOf(si8, SalesNumberSeries.Invoice));
        await GivenAsync(kernel, Receive(10.00m, Dec1, "SI-1"));
        Assert.Equal((14, 8, 15, 15), (BucketOf("SI-3"), BucketOf("SI-5"), BucketOf("SI-8"), BucketOf("PI-1")));

        // In one other plan: SI-5 and SI-8 paid on 3 Dec, 20.00 more of SI-1 on 4 Dec (SI-1 already had a December event).
        interference.Interfering = [Receive(40.00m, Dec(3), "SI-5", currency: Eur), Receive(20.00m, Dec(3), "SI-8"), Receive(20.00m, Dec(4), "SI-1")];
        var revaluation = new PostRevaluation(Id(), Nov30);
        interference.Target = revaluation.CommandId;
        var reruns = kernel.Reruns;

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(revaluation), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.NotNull(interference.Committed);
        Assert.Equal([0], interference.Attempts);
        Assert.Equal(reruns, kernel.Reruns); // decided once: under the reads before #301, SI-1's read alone reran it
        Assert.Equal(Json(new[] { Pi1At095, Si1At095 }), Json(Assert.Single(result.Events.Select(e => e.Event).OfType<RevaluationPosted>()).Items));
        var reads = ReadStreams(result);
        foreach (var no in new[] { "SI-3", "SI-5", "SI-8" })
        {
            Assert.DoesNotContain(PaymentStreams.OpenItem(Company, no).ToString(), reads);
        }

        var si1 = await kernel.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "SI-1"), Ct);
        Assert.Equal(94.00m, ((OpenItemState)si1!.State).Remaining);
    }

    // --- G64 ---------------------------------------------------------------------------------------------------------------

    public static TheoryData<string> G64Cases() => ["a", "b", "c", "d"];

    [Theory]
    [MemberData(nameof(G64Cases))]
    public async Task G64_a_change_the_revaluation_uses_reruns_it_and_it_commits_once_on_the_new_state(string @case)
    {
        // [SCENARIO] G64: §6 givens and G63's SI-3 (here SI-2: no filler), paid in full 10 Oct.
        var database = await postgres.CreateDatabaseAsync();
        var interference = new Interference();
        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Hooks = interference.Hooks }, Ct);
        await using var other = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        interference.Other = other;
        await GivenAsync(kernel, Section6Givens());
        var si3 = NumberOf(await MustAsync(kernel, SaleOf(50.00m, Oct(5))), SalesNumberSeries.Invoice);
        var paid = Receive(50.00m, Oct(10), si3);
        await GivenAsync(kernel, paid);

        RevaluedItem[] expected;
        (decimal Gains, decimal Losses) totals = (3.72m, 30.00m);
        switch (@case)
        {
            case "a": // SI-1 paid in full on 5 Dec: it leaves its open row, but was open in full on 30 Nov.
                interference.Interfering = [Receive(124.00m, Dec(5), "SI-1")];
                expected = [Pi1At095, Si1At095];
                break;
            case "b": // 62.00 of SI-1 paid on 20 Nov: open 62.00 on 30 Nov (G32).
                interference.Interfering = [Receive(62.00m, Nov(20), "SI-1")];
                expected = [Pi1At095, new("SI-1", C, Receivables, Usd, 62.00m, 57.04m, 0.95m, 58.90m, 1.86m)];
                totals = (1.86m, 30.00m);
                break;
            case "c": // SI-3's settlement unapplied on 3 Dec: SI-3 is a candidate now, but open 0.00 on 30 Nov.
                interference.Interfering = [new UnapplySettlement(Id(), paid.CommandId, Dec(3))];
                expected = [Pi1At095, Si1At095];
                break;
            default: // SI-2 50.00 USD posted 29 Nov at 0.92 (46.00): 47.50 at 0.95, +1.50.
                interference.Interfering = [SaleOf(50.00m, Nov(29))];
                expected = [Pi1At095, Si1At095, new("SI-3", C, Receivables, Usd, 50.00m, 46.00m, 0.95m, 47.50m, 1.50m)];
                totals = (5.22m, 30.00m);
                break;
        }

        var revaluation = new PostRevaluation(Id(), Nov30);
        interference.Target = revaluation.CommandId;
        var reruns = kernel.Reruns;

        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(revaluation), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "The change is one the revaluation uses, so the kernel must decide it again.");
        Assert.Equal(0, interference.Attempts[0]); // the other commit happened while this decision waited
        var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<RevaluationPosted>());
        Assert.Equal(Json(OrderedAsLines(expected)), Json(posted.Items));
        Assert.Equal(totals, (posted.Gains, posted.Losses));
        Assert.Equal("RV-1", Assert.Single(result.Numbers).Value);
        Assert.Null(await kernel.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.Revaluation(Company, "RV-2"), Ct));
    }

    // --- G66 ---------------------------------------------------------------------------------------------------------------

    /// <summary>The G66 history with fixed command ids, so both kernels run exactly the same commands.</summary>
    private static (CommandContext Context, Command Command)[] G66Script()
    {
        var i = 0;
        Guid Next() => new($"66000000-0000-4000-8000-{++i:D12}");
        var writeOff = new WriteOffOpenItem(Next(), "SI-4", Nov(13), "Rounding by the payer");
        var ids = Enumerable.Range(0, 30).Select(_ => Next()).ToArray();
        Command[] company =
        [
            ApplyPack(ids[0]), NewCustomer(ids[1]), NewVendor(ids[2]), CreateUsd(ids[3]), UsdRate(Dec2025(1), 0.90m, ids[4]),
            SaleOf(200.00m, Dec2025(15), commandId: ids[5]),                       // SI-0 (SI-1)
            Receive(80.00m, Dec2025(20), "SI-1", commandId: ids[6]),               // PR-1
            new OpenFiscalYear(ids[7], new DateOnly(2026, 1, 1)),
            UsdRate(Oct(1), 0.92m, ids[8]), UsdRate(Nov30, 0.95m, ids[9]),
            SalesInvoice(commandId: ids[10]),                                     // §4 SI-1 (SI-2)
            new Purchasing.PostPurchaseInvoice(ids[11], VendorV, "V-1", Nov(5), Nov(5), [new Purchasing.PurchaseLine("Goods", 1m, 1000.00m, Localization.EE.EstonianAccounts.Purchases, Localization.EE.EstonianTaxCategories.Exempt)], Currency: Usd), // PI-1
            SaleOf(50.00m, Nov(6), currency: null, commandId: ids[12]),             // SI-2 EUR (SI-3)
            Receive(50.00m, Nov(10), commandId: ids[13]),                           // PR-1 (PR-2), not applied
            new PostStandaloneSalesCreditMemo(ids[14], CustomerC, Nov(20), "EXT-1", [new SalesLine("Discount", 1m, 10.00m, Localization.EE.EstonianPostingGroups.Services, Localization.EE.EstonianTaxCategories.Exempt)], Currency: Usd), // SC-1
            new SetPaymentSetup(ids[15], WriteOffTolerance: 1.00m, WriteOffGainsAccount: "3100", WriteOffLossesAccount: Localization.EE.EstonianAccounts.Rounding),
            SaleOf(30.00m, Nov(10), commandId: ids[16]),                            // SI-4 (27.60)
            Receive(29.00m, Nov(12), "SI-4", commandId: ids[17]),                   // SI-4 open 1.00 / 0.92
            writeOff,
            new UnapplySettlement(ids[18], writeOff.CommandId, Dec1),
            Receive(124.00m, Dec(3), "SI-2", commandId: ids[19]),                   // §4 SI-1 paid in full
            new ReverseSalesCreditMemo(ids[20], "SC-1", Dec(4)),
        ];
        return [(TenantLevel, NewCompany(new Guid("66000000-0000-4000-8000-999999999999"))), .. company.Select(c => (TestContexts.Default, c))];
    }

    [Fact]
    public async Task G66_a_database_of_the_release_before_gets_the_rows_from_its_log_once_and_revalues_as_in_memory()
    {
        // [SCENARIO] G66: the release before is a ledger module without the new rows and with ledger.currency-items (old
        // key and fold) and ledger.currencies. Under it the whole history commits; then two kernels of this release start
        // on the database at once.
        var database = await postgres.CreateDatabaseAsync();
        var script = G66Script();
        await using (var before = await PostgresKernel.CreateAsync(database, ReleaseBefore(), cancellationToken: Ct))
        {
            foreach (var (context, command) in script)
            {
                _ = await MustAsync(before, command, context);
            }
        }

        Assert.True(await CountRowsAsync(database, "ledger.currency-items") > 0, "The release before must have written its rows.");
        Assert.Equal(0, await CountRowsAsync(database, OpenCategory));

        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var (context, command) in script)
        {
            var committed = memory.Execute(context, CommandPlan.Of(command));
            Assert.True(committed.Committed && committed.Succeeded, Json(committed.Errors));
        }

        var started = await Task.WhenAll(
            Task.Run(() => PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct), Ct),
            Task.Run(() => PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct), Ct));
        await using var first = started[0];
        await using var second = started[1];
        await Task.WhenAll(
            first.GetStateAsync(TestContexts.Default.Tenant, OpenRow(4), Ct),
            second.GetStateAsync(TestContexts.Default.Tenant, OpenRow(4), Ct));

        Assert.NotEmpty(RowSnapshot(memory));
        Assert.Equal(Json(RowSnapshot(memory)), Json(await RowSnapshotAsync(first)));
        Assert.Equal(Json(RowSnapshot(memory)), Json(await RowSnapshotAsync(second)));
        Assert.Equal(0, await CountRowsAsync(database, "ledger.currency-items"));
        Assert.Equal(0, await CountRowsAsync(database, "ledger.currencies"));

        var revaluation = new PostRevaluation(new Guid("66000000-0000-4000-8000-888888888888"), Nov30);
        var inMemory = memory.Execute(TestContexts.Default, CommandPlan.Of(revaluation));
        var onPostgres = await first.ExecuteAsync(TestContexts.Default, CommandPlan.Of(revaluation), Ct);

        Assert.True(onPostgres.Committed && onPostgres.Succeeded, Json(onPostgres.Errors));
        var posted = Assert.Single(onPostgres.Events.Select(e => e.Event).OfType<RevaluationPosted>());
        Assert.Equal(
            Json(OrderedAsLines(
                Pi1At095,
                new RevaluedItem("SC-1", C, Receivables, Usd, -10.00m, -9.20m, 0.95m, -9.50m, -0.30m),
                new RevaluedItem("SI-1", C, Receivables, Usd, 120.00m, 108.00m, 0.95m, 114.00m, 6.00m),   // SI-0
                Si1At095 with { DocumentNo = "SI-2" })),                                                   // §4 SI-1
            Json(posted.Items));
        Assert.Equal((9.72m, 30.30m), (posted.Gains, posted.Losses));
        Assert.Equal(Describe(inMemory), Describe(onPostgres));
    }

    private static async Task<long> CountRowsAsync(string database, string category)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM stream WHERE category = $1", connection) { Parameters = { new() { Value = category } } };
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>The modules of the release before: the ledger module without the §6 rows, with the retired ones.</summary>
    private static IModule[] ReleaseBefore() =>
        [.. AllModules().Select(m => m is LedgerModule ? new ReleaseBeforeLedger() : m)];

    /// <summary>The ledger module as the release before registered it: no open-item or item-activity rows; ledger.currency-items and ledger.currencies.</summary>
    private sealed class ReleaseBeforeLedger : IModule
    {
        public string Name => LedgerModule.ModuleName;

        public void Register(IModuleBuilder builder)
        {
            new LedgerModule().Register(SkippingBuilder.Wrap(builder, OpenCategory, ActivityCategory, "ledger.currency-items", "ledger.currencies"));
            builder
                .SyncProjection<OpenItemOpened, ReleaseBeforeNumbers>(
                    "ledger.currency-items",
                    (stream, e) => e.Role == OpenItemRole.Payment ? null : CompanyOf(stream) + ":" + e.Currency + ":" + e.PostingDate.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
                    (state, e) => new ReleaseBeforeNumbers([.. state?.Nos ?? [], e.DocumentNo]))
                .SyncProjection<CurrencyCreated, ReleaseBeforeCurrencies>(
                    "ledger.currencies",
                    (stream, _) => CompanyOf(stream),
                    (state, e) => new ReleaseBeforeCurrencies([.. state?.Codes ?? [], e.Code]));
        }

        private static string CompanyOf(StreamId stream) => stream.Key[..stream.Key.IndexOf(':', StringComparison.Ordinal)];
    }

    // --- invariants: PostgreSQL equals in memory; rebuild equals live -------------------------------------------------------

    [Fact]
    public async Task The_same_histories_give_the_same_rows_and_revaluations_on_PostgreSQL_as_in_memory_and_a_rebuild_changes_no_row()
    {
        // Few samples: each replays a random history on a fresh database. One without a document is drawn again, at most Check.WhereLimit times.
        foreach (var history in OpenItemsHistory.Histories.Where(HasRows).Array[3].Single())
        {
            try
            {
                await SameOnPostgresAsync(history.Setup, history.Ops);
            }
            catch (Exception e)
            {
                throw WithHistory(history, e);
            }
        }
    }

    /// <summary>False for a history without any document, about 1 of 300: it has no row, so it would compare nothing (#1019).</summary>
    private static bool HasRows((OpenItemsHistory.Setup Setup, OpenItemsHistory.Op[] Ops) history)
    {
        try
        {
            return RowSnapshot(new OpenItemsHistory.Runner().Run(history.Setup, history.Ops).Kernel).Count > 0;
        }
        catch (Exception e)
        {
            throw WithHistory(history, e);
        }
    }

    /// <summary>The failure with the history it came from, so that the history can be run again.</summary>
    private static InvalidOperationException WithHistory((OpenItemsHistory.Setup Setup, OpenItemsHistory.Op[] Ops) history, Exception failure) =>
        new("History: " + Json(new { history.Setup, history.Ops }), failure);

    private async Task SameOnPostgresAsync(OpenItemsHistory.Setup setup, OpenItemsHistory.Op[] ops)
    {
        {
            var runner = new OpenItemsHistory.Runner().Run(setup, ops);
            await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
            foreach (var (context, command) in runner.Committed)
            {
                _ = await MustAsync(pg, command, context);
            }

            var live = await RowSnapshotAsync(pg);
            Assert.NotEmpty(live);
            Assert.Equal(Json(RowSnapshot(runner.Kernel)), Json(live));
            foreach (var date in OpenItemsHistory.PeriodEnds)
            {
                var command = new PostRevaluation(Id(), date);
                Assert.Equal(
                    Describe(runner.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command))),
                    Describe(await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(command), Ct)));
            }

            _ = await pg.RebuildProjectionsAsync(Ct);
            Assert.Equal(Json(live), Json(await RowSnapshotAsync(pg)));
        }
    }
}

/// <summary>The old row of the release before: the numbers of a company, currency and posting month.</summary>
public sealed record ReleaseBeforeNumbers(IReadOnlyList<string> Nos);

/// <summary>The old row of the release before: the currencies a company created.</summary>
public sealed record ReleaseBeforeCurrencies(IReadOnlyList<string> Codes);

/// <summary>
/// An <see cref="IModuleBuilder"/> that passes every registration on except the synchronous projections of the given
/// categories: wraps a real module so it registers as an older release did.
/// </summary>
public class SkippingBuilder : DispatchProxy
{
    private IModuleBuilder _inner = null!;
    private HashSet<string> _skip = null!;
    private IModuleBuilder _self = null!;

    public static IModuleBuilder Wrap(IModuleBuilder inner, params string[] categories)
    {
        var proxy = Create<IModuleBuilder, SkippingBuilder>();
        var builder = (SkippingBuilder)(object)proxy;
        builder._inner = inner;
        builder._skip = new HashSet<string>(categories, StringComparer.Ordinal);
        builder._self = proxy;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name.StartsWith("SyncProjection", StringComparison.Ordinal) && args is [string category, ..] && _skip.Contains(category))
        {
            return _self;
        }

        try
        {
            var result = targetMethod.Invoke(_inner, args);
            return ReferenceEquals(result, _inner) ? _self : result;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
    }
}
