using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// docs/specs/general-journal-ui.md GJU13 on PostgreSQL (Testcontainers; needs Docker): the same commands on both kernels
/// give the same <c>journal.list</c> pages and cursors, the same journal record and the same account lines with their
/// sources. The comparison is never between two empty answers.
/// </summary>
public sealed class GeneralJournalUiPostgresTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 30).Select(i => new Guid($"36300000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Script() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[1]),
        NewCustomer(Ids[2]),
        SalesInvoice(currency: null, postingDate: Nov(5), commandId: Ids[3]),                                   // SI-1
        new PostJournal(Ids[4], Nov(30), "Bonus accrual", [L(Expenses, 900.00m), L(Loans, -900.00m)]),           // GJ-1
        new PostJournal(Ids[5], Nov(30), "November rent accrual", [L(Expenses, 500.00m, "Office rent"), L(Loans, -500.00m)], Dec1), // GJ-2
        new PostJournal(Ids[6], Nov(2), "Fuel cards", [L(Expenses, 30.00m), L(Bank, -30.00m)]),                   // GJ-3
        new ReverseJournal(Ids[7], "GJ-1", Nov30),
    ];

    private static async Task<string> ReadAllAsync(ReadScope scope, ModuleCatalog catalog)
    {
        var list = catalog.Queries.SingleOrDefault(q => q.Name == JournalReads.List)
            ?? throw new Xunit.Sdk.XunitException("No query journal.list is registered (spec general-journal-ui §1).");
        var lines = catalog.Queries.Single(q => q.Name == JournalReads.AccountLines);
        var record = catalog.RecordReads.SingleOrDefault(r => r.Entity == JournalReads.Entity)
            ?? throw new Xunit.Sdk.XunitException("No record general-journal is registered (spec general-journal-ui §2).");

        var pages = new List<object>();
        string? after = null;
        do
        {
            var page = await list.Read(scope, JournalReads.Request(limit: 2, after: after), Ct);
            pages.Add(new { rows = page.Rows.Select(JournalReads.Wire).ToArray(), next = page.Next });
            after = page.Next;
        }
        while (after is not null && pages.Count < 10);

        var searched = await list.Read(scope, JournalReads.Request(q: "rent", status: "posted", from: Nov(1), to: Nov30), Ct);
        var gj1 = await record.Read(scope, "GJ-1", Ct);
        var gj2 = await record.Read(scope, "GJ-2", Ct);
        var expenseLines = await lines.Read(scope, JournalReads.Request(limit: 50, account: Expenses), Ct);
        var receivableLines = await lines.Read(scope, JournalReads.Request(limit: 50, account: Receivables), Ct);

        return JsonSerializer.Serialize(new
        {
            pages,
            searched = searched.Rows.Select(JournalReads.Wire).ToArray(),
            gj1 = gj1 is null ? (JsonElement?)null : JournalReads.Wire(gj1.Values),
            gj2 = gj2 is null ? (JsonElement?)null : JournalReads.Wire(gj2.Values),
            expenses = expenseLines.Rows.Select(WithoutEntrySequence).ToArray(),
            receivables = receivableLines.Rows.Select(WithoutEntrySequence).ToArray(),
        });
    }

    /// <summary>An account line without its id (the kernel's entry sequence, which only has to increase, not to agree).</summary>
    private static Dictionary<string, JsonElement> WithoutEntrySequence(object row) =>
        JournalReads.Wire(row).EnumerateObject().Where(p => p.Name != "id").ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);

    [Fact]
    public async Task GJU13_the_list_the_record_and_the_account_lines_read_the_same_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var command in Script())
        {
            var a = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            var b = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(a.Committed && a.Succeeded, Json(a.Errors));
            Assert.True(b.Committed && b.Succeeded, Json(b.Errors));
        }

        var inMemory = await ReadAllAsync(new ReadScope(TestContexts.Default.Tenant, Company, memory, memory, memory.Explainer()), memory.Catalog);
        var onPostgres = await ReadAllAsync(new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)), pg.Catalog);

        Assert.Equal(inMemory, onPostgres);
        Assert.Contains("\"GJ-3\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"reversed\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"general-journal\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"sales-invoice\"", inMemory, StringComparison.Ordinal);
    }
}
