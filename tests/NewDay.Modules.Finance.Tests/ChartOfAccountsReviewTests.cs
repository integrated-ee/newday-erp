using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Review fixes on the chart of accounts (PR #258): the balance runs to the host's today (open question 1), a
/// cursor the query did not make is refused like other lists, a line on a number with no account record has no
/// name with finance installed (A16), and balance-only reads never read account names.
/// </summary>
public sealed class ChartOfAccountsReviewTests
{
    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static ReadScope ScopeOn(InMemoryKernel kernel, DateOnly today, IExplainService? explain = null) =>
        Scope(kernel, explain) with { Today = today };

    private static async Task<JsonRows> ListOnAsync(InMemoryKernel kernel, DateOnly today) =>
        new([.. (await Query(kernel, FinanceReadNames.AccountList).Read(ScopeOn(kernel, today), new QueryRequest(new Dictionary<string, string>(), null, 100), Ct)).Rows.Select(Wire)]);

    private sealed record JsonRows(System.Text.Json.JsonElement[] Rows);

    [Fact]
    public async Task Q1_lines_posted_after_the_hosts_today_are_not_in_the_list_or_record_balance_but_are_in_the_journal_lines()
    {
        var kernel = NewKernel();
        Post(kernel, Nov5, "D1", ("1000", 100.00m), ("3000", -100.00m));
        Post(kernel, Nov5.AddDays(1), "D2", ("1000", 40.00m), ("3000", -40.00m));

        var onNov5 = await ListOnAsync(kernel, Nov5);
        var onNov6 = await ListOnAsync(kernel, Nov5.AddDays(1));
        var record = await Record(kernel, FinanceReadNames.Account).Read(ScopeOn(kernel, Nov5), "1000", Ct);
        var lines = await LinesOfAsync(kernel, "1000");

        Assert.Equal((100.00m, -100.00m), (Amount(Row(onNov5.Rows, "1000"), "balance"), Amount(Row(onNov5.Rows, "3000"), "balance")));
        Assert.Equal((140.00m, -140.00m), (Amount(Row(onNov6.Rows, "1000"), "balance"), Amount(Row(onNov6.Rows, "3000"), "balance")));
        Assert.NotNull(record);
        Assert.Equal(100.00m, Amount(Wire(record.Values), "balance"));
        Assert.Equal(["D2", "D1"], lines.Select(l => Text(l, "documentNo")).ToArray());
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("12")]
    [InlineData("12:x")]
    [InlineData("-1:0")]
    public async Task An_unreadable_journal_lines_cursor_is_refused_like_other_lists(string after)
    {
        var kernel = NewKernel();
        Post(kernel, Nov5, "D1", ("1000", 1.00m), ("3000", -1.00m));

        await Assert.ThrowsAsync<FormatException>(() => PageAsync(kernel, FinanceReadNames.AccountJournalLines, new Dictionary<string, string> { ["account"] = "1000" }, after));
    }

    [Fact]
    public async Task A16_with_finance_installed_a_line_on_a_number_without_an_account_record_has_no_name()
    {
        var kernel = NewKernel();

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostTestJournal(Id(), Nov5, "X-1", [new TestJournalLine("9999", 5.00m), new TestJournalLine("1000", -5.00m)])));
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new PostTestJournal(Id(), Nov5, "X-2", [new TestJournalLine("9999", 5.00m), new TestJournalLine("1000", -5.00m)])));
        var explained = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget("X-1")), Ct);

        Assert.True(result.Committed);
        foreach (var step in new[] { Assert.Single(result.Steps), Assert.Single(simulated.Steps) })
        {
            Assert.False(step.AccountNames.ContainsKey("9999"));
            Assert.Equal("Cash", step.AccountNames["1000"]);
        }

        Assert.NotNull(explained);
        var lines = Assert.Single(explained.Entries).Lines;
        Assert.Equal([("9999", (string?)null), ("1000", "Cash")], lines.Select(l => (l.Line.Account, l.AccountName)).ToArray());
    }

    [Fact]
    public async Task A_balance_only_explain_reads_no_account_names()
    {
        var kernel = NewKernel();
        Post(kernel, Nov5, "D1", ("1000", 1.00m), ("3000", -1.00m));
        var history = new CountingHistory(kernel);
        var explain = new ExplainService(kernel.Catalog, history);

        var named = await explain.ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget("1000")), Ct);
        var unnamed = await explain.ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget("1000")) { NameAccounts = false }, Ct);

        Assert.Equal("Cash", Assert.Single(Assert.Single(named!.Entries).Lines).AccountName);
        Assert.Null(Assert.Single(Assert.Single(unnamed!.Entries).Lines).AccountName);
        Assert.Equal(1, history.StreamBatches);
    }

    /// <summary>Counts batched stream reads over the in-memory kernel's history.</summary>
    private sealed class CountingHistory(InMemoryKernel inner) : IKernelHistory
    {
        private readonly IKernelHistory _inner = inner;

        public int StreamBatches { get; private set; }

        public Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default) =>
            _inner.SummarizeEntriesAsync(tenant, company, query, cancellationToken);

        public Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, int limit, long? after = null, CancellationToken cancellationToken = default) =>
            _inner.FindEntriesAsync(tenant, company, query, limit, after, cancellationToken);

        public Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            _inner.FindAuditAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            _inner.FindEventsAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            _inner.ReadStreamAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(TenantId tenant, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken = default)
        {
            StreamBatches++;
            return _inner.ReadStreamsAsync(tenant, streams, cancellationToken);
        }

        public Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default) =>
            _inner.ReadRecordVersionsAsync(tenant, record, cancellationToken);
    }
}
