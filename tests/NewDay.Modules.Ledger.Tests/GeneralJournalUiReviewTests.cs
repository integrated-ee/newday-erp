using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Review of #363 (docs/specs/general-journal-ui.md, ADR 0025) on both kernels (PostgreSQL through Testcontainers; needs
/// Docker): a journal number is whatever the company's series prefix makes it, so a <c>'/'</c> and a space must still open
/// the record, list and link (ADR 0008 item 5); and an account line's source is read as streams only, preferring the
/// stream of the entry's own document number.
/// </summary>
public sealed class GeneralJournalUiReviewTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    /// <summary>A prefix with a '/' and a space, as a company numbering per year and register would use.</summary>
    private const string Prefix = "2026/GJ ";

    private const string FirstJournal = Prefix + "1";

    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 20).Select(i => new Guid($"36300000-0000-4000-9000-{i:D12}"))];

    private static Command[] SlashedSeries() =>
    [
        NewCompany(Ids[0]),
        new DefineNumberSeries(Ids[1], LedgerNumberSeries.Journal, Prefix, 0),
        ApplyPack(Ids[2]),
        new PostJournal(Ids[3], Nov30, "November rent accrual", [L(Expenses, 500.00m), L(Loans, -500.00m)]),
    ];

    private static InMemoryKernel Memory(Command[] script)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var command in script)
        {
            _ = Run(kernel, command);
        }

        return kernel;
    }

    private async Task<PostgresKernel> PostgresAsync(Command[] script)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in script)
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        return pg;
    }

    /// <summary>The record by number and by the route form whose '/' stays escaped, the list row id, and the lines' source id.</summary>
    private static async Task AssertSlashedNumberOpensListsAndLinksAsync(ReadScope scope, ModuleCatalog catalog)
    {
        var record = catalog.RecordReads.Single(r => r.Entity == JournalReads.Entity);
        foreach (var id in new[] { FirstJournal, "2026%2FGJ 1", Uri.EscapeDataString(FirstJournal) })
        {
            var snapshot = await record.Read(scope, id, Ct);
            Assert.True(snapshot is not null, $"general-journal/{id} must open journal \"{FirstJournal}\".");
            Assert.Equal(FirstJournal, JournalReads.Text(JournalReads.Wire(snapshot.Values), "number"));
        }

        var list = await catalog.Queries.Single(q => q.Name == JournalReads.List).Read(scope, JournalReads.Request(), Ct);
        var row = JournalReads.Wire(Assert.Single(list.Rows));
        Assert.Equal((FirstJournal, FirstJournal), (JournalReads.Text(row, "id"), JournalReads.Text(row, "number")));

        var lines = await catalog.Queries.Single(q => q.Name == JournalReads.AccountLines).Read(scope, JournalReads.Request(limit: 10, account: Expenses), Ct);
        var line = JournalReads.Wire(Assert.Single(lines.Rows));
        Assert.Equal(
            (FirstJournal, "general-journal", FirstJournal),
            (JournalReads.Text(line, "documentNo"), JournalReads.Text(line, "sourceEntity"), JournalReads.Text(line, "sourceId")));
    }

    [Fact]
    public async Task A_journal_number_with_a_slash_and_a_space_opens_lists_and_links_in_memory()
    {
        var kernel = Memory(SlashedSeries());

        await AssertSlashedNumberOpensListsAndLinksAsync(JournalReads.Scope(kernel), kernel.Catalog);
    }

    [Fact]
    public async Task A_journal_number_with_a_slash_and_a_space_opens_lists_and_links_on_postgres()
    {
        await using var pg = await PostgresAsync(SlashedSeries());

        await AssertSlashedNumberOpensListsAndLinksAsync(new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)), pg.Catalog);
    }

    private static Command[] CreditedInvoice() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[2]),
        NewCustomer(Ids[4]),
        SalesInvoice(currency: null, postingDate: Nov(5), commandId: Ids[5]),       // SI-1
        new PostSalesCreditMemo(Ids[6], "SI-1", Nov(6)),                             // SC-1 on its stream, then SI-1 credited
    ];

    /// <summary>
    /// The credit memo's command appends on the credit memo's stream first and then on the invoice's: without a preferred
    /// key (or with one it did not append to) the first wins; with the invoice's key, the invoice's stream.
    /// </summary>
    private static async Task<string> RecordStreamsAsync(IKernelHistory history)
    {
        var company = Company.Value.ToString("D");
        var categories = new[] { SalesStreams.InvoiceCategory, SalesStreams.CreditMemoCategory };
        var queries = new[]
        {
            new RecordStreamQuery(Ids[6], null),
            new RecordStreamQuery(Ids[6], company + ":SI-1"),
            new RecordStreamQuery(Ids[6], company + ":nothing"),
            new RecordStreamQuery(Ids[6], company + ":SC-1"),
            new RecordStreamQuery(Ids[19], null),
        };

        var found = await history.FindRecordStreamsAsync(TestContexts.Default.Tenant, queries, categories, Ct);

        Assert.Equal(SalesStreams.CreditMemoCategory, found[queries[0]].Category);
        Assert.Equal(SalesStreams.InvoiceCategory, found[queries[1]].Category);
        Assert.Equal(SalesStreams.CreditMemoCategory, found[queries[2]].Category);
        Assert.Equal(SalesStreams.CreditMemoCategory, found[queries[3]].Category);
        Assert.False(found.ContainsKey(queries[4]), "a command that appended nothing has no record stream.");
        Assert.Empty(await history.FindRecordStreamsAsync(TestContexts.Default.Tenant, queries, [LedgerStreams.JournalCategory], Ct));
        return JsonSerializer.Serialize(queries.Select(q => found.TryGetValue(q, out var s) ? s.ToString() : null));
    }

    [Fact]
    public async Task Record_streams_prefer_the_entrys_document_and_else_take_the_first_on_both_kernels()
    {
        var memory = Memory(CreditedInvoice());
        await using var pg = await PostgresAsync(CreditedInvoice());

        Assert.Equal(await RecordStreamsAsync(memory), await RecordStreamsAsync(pg));
        Assert.Equal(await RecordStreamsAsync(memory), await RecordStreamsAsync(new DefaultHistory(memory)));
    }

    /// <summary>A history that implements only what it must, so <see cref="IKernelHistory.FindRecordStreamsAsync"/> runs its default.</summary>
    private sealed class DefaultHistory(IKernelHistory inner) : IKernelHistory
    {
        public Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default) =>
            inner.ReadRecordVersionsAsync(tenant, record, cancellationToken);

        public Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default) =>
            inner.SummarizeEntriesAsync(tenant, company, query, cancellationToken);

        public Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, int limit, long? after = null, CancellationToken cancellationToken = default) =>
            inner.FindEntriesAsync(tenant, company, query, limit, after, cancellationToken);

        public Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            inner.FindAuditAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            inner.FindEventsAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            inner.ReadStreamAsync(tenant, stream, cancellationToken);
    }
}
