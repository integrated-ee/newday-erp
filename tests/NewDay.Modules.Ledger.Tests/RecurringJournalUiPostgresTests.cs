using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// docs/specs/recurring-journal-ui.md RJ10 on PostgreSQL (Testcontainers; needs Docker): the same commands on both
/// kernels give the same <c>journal.recurring-list</c> pages and cursors, the same template records, the same lookup
/// options and the same <c>journal.list?recurringCode=</c> pages. The comparison is never between two empty answers.
/// </summary>
public sealed class RecurringJournalUiPostgresTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 30).Select(i => new Guid($"36600000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Script() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[1]),
        new CreateDimension(Ids[2], "DEPT", "Department"),
        new CreateDimensionValue(Ids[3], "DEPT", "SALES", "Sales"),
        new CreateRecurringJournal(Ids[4], "RENT", "Office rent", [L(Expenses, 500.00m), L(Bank, -500.00m)]),
        new CreateRecurringJournal(Ids[5], "PARENT", "Parent company recharge", [L(Expenses, 300.00m, "Management fee", TemplateExamples.Sales), L(Expenses, 200.00m, "IT services"), L(Loans, -500.00m)]),
        new CreateRecurringJournal(Ids[6], "DEPR", "Depreciation of equipment", [L(Expenses, 120.00m), L(Loans, -120.00m)], ReverseNextDay: true),
        new CreateRecurringJournal(Ids[7], "RENT-2", "Garage rent", [L(Expenses, 90.00m), L(Bank, -90.00m)]),
        new PostRecurringJournal(Ids[8], "RENT", Oct(31)),                                             // GJ-1
        new PostJournal(Ids[9], Nov(15), "Office rent correction", [L(Expenses, 40.00m), L(Loans, -40.00m)]), // GJ-2
        new PostRecurringJournal(Ids[10], "RENT", Nov30),                                              // GJ-3
        new PostRecurringJournal(Ids[11], "RENT-2", Nov30),                                            // GJ-4
        new ReverseJournal(Ids[12], "GJ-1", Oct(31)),
        new UpdateRecurringJournal(Ids[13], "RENT", "Office and parking rent", [L(Expenses, 550.00m), L(Bank, -550.00m)]),
    ];

    private static async Task<string> ReadAllAsync(ReadScope scope, ModuleCatalog catalog)
    {
        var list = catalog.Queries.SingleOrDefault(q => q.Name == TemplateReads.List)
            ?? throw new Xunit.Sdk.XunitException("No query journal.recurring-list is registered (spec recurring-journal-ui §1).");
        var record = catalog.RecordReads.SingleOrDefault(r => r.Entity == TemplateReads.Entity)
            ?? throw new Xunit.Sdk.XunitException("No record recurring-journal is registered (spec recurring-journal-ui §2).");
        var lookup = catalog.Lookups.SingleOrDefault(l => l.Entity == TemplateReads.Entity)
            ?? throw new Xunit.Sdk.XunitException("No lookup recurring-journal is registered (spec recurring-journal-ui §3).");
        var journals = catalog.Queries.Single(q => q.Name == JournalReads.List);

        var pages = new List<object>();
        string? after = null;
        do
        {
            var page = await list.Read(scope, TemplateReads.Request(limit: 2, after: after), Ct);
            pages.Add(new { rows = page.Rows.Select(JournalReads.Wire).ToArray(), next = page.Next });
            after = page.Next;
        }
        while (after is not null && pages.Count < 10);

        var searched = await list.Read(scope, TemplateReads.Request(q: "rent", sort: "-code"), Ct);
        var rent = await record.Read(scope, "RENT", Ct);
        var parent = await record.Read(scope, "PARENT", Ct);
        var options = await lookup.SearchAsync(scope, new LookupRequest("rent", 20, new Dictionary<string, string>()), Ct);
        var rentJournals = await journals.Read(scope, TemplateReads.JournalsOf("RENT", limit: 1), Ct);
        var rentJournals2 = rentJournals.Next is null ? null : await journals.Read(scope, TemplateReads.JournalsOf("RENT", limit: 1, after: rentJournals.Next), Ct);

        return JsonSerializer.Serialize(new
        {
            pages,
            searched = searched.Rows.Select(JournalReads.Wire).ToArray(),
            rent = rent is null ? (JsonElement?)null : JournalReads.Wire(rent.Values),
            rentVersion = rent?.Version,
            parent = parent is null ? (JsonElement?)null : JournalReads.Wire(parent.Values),
            options,
            rentJournals = new { rows = rentJournals.Rows.Select(JournalReads.Wire).ToArray(), next = rentJournals.Next },
            rentJournals2 = rentJournals2 is null ? null : new { rows = rentJournals2.Rows.Select(JournalReads.Wire).ToArray(), next = rentJournals2.Next },
        });
    }

    [Fact]
    public async Task RJ10_the_template_list_records_lookup_and_a_templates_journals_read_the_same_on_postgres_and_in_memory()
    {
        // [SCENARIO] RJ10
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
        Assert.Contains("\"Office and parking rent\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"Management fee\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"DEPT=SALES\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"GJ-3\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"GJ-1\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"RENT-2\"", inMemory, StringComparison.Ordinal);
    }
}
