using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

// A stand-in for any posting module (sales, purchases, payments): it posts the journal entry it is given, so the chart
// of accounts can be read over arbitrary balanced postings (spec chart-of-accounts A2, A8, A20).

/// <summary>Posts one journal entry with the given lines (debit positive) and document number.</summary>
[ContractName("testjournal.post")]
public sealed record PostTestJournal(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<TestJournalLine> Lines) : Command(CommandId);

/// <summary>One line of <see cref="PostTestJournal"/>.</summary>
public sealed record TestJournalLine(string Account, decimal Amount, string? Description = null);

[ContractName("testjournal.posted")]
public sealed record TestJournalPosted(string DocumentNo) : Event;

public sealed record TestJournalState(int Entries);

public sealed class TestJournalModule : IModule
{
    public const string Category = "testjournal.doc";

    public string Name => "testjournal";

    public void Register(IModuleBuilder builder) => builder
        .Event<TestJournalPosted>()
        .Projection<TestJournalState>(Category, (state, _) => new TestJournalState((state?.Entries ?? 0) + 1))
        .Handle<PostTestJournal>((c, _) =>
        {
            var entry = new JournalEntryBuilder(c.PostingDate, Eur).DocumentNo(c.DocumentNo);
            foreach (var line in c.Lines)
            {
                entry.Line(new JournalLine(line.Account, new Money(line.Amount, Eur), Dimensions.None, Description: line.Description));
            }

            return Decision.Emit(StreamId.For(Category, c.CommandId), new TestJournalPosted(c.DocumentNo)).AndPost(entry.Build());
        });
}

/// <summary>Givens and reads of the chart of accounts tests: a small country-neutral chart and the finance read surface.</summary>
public static class ChartOfAccountsGiven
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Today's date as the reads see it (UTC): every given posting is dated before it.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>The chart, in number order. 1200 and 2100 are control accounts (no direct posting).</summary>
    public static readonly string[] Chart = ["1000", "1200", "1210", "2100", "2410", "2800", "3000", "4000"];

    /// <summary>Another company of the tenant, with an account of its own.</summary>
    public static readonly Guid OtherCompany = new("00000000-0000-4000-8000-0000000000c2");

    public static CommandContext Other => TestContexts.Default with { Company = new CompanyId(OtherCompany) };

    public static Command[] ChartCommands() =>
    [
        new CreateAccount(Id(), "1000", "Cash", AccountCategory.Asset),
        new CreateAccount(Id(), "1200", "Receivables", AccountCategory.Asset, DirectPosting: false),
        new CreateAccount(Id(), "1210", "Doubtful receivables", AccountCategory.Asset),
        new CreateAccount(Id(), "2100", "Payables", AccountCategory.Liability, DirectPosting: false),
        new CreateAccount(Id(), "2410", "VAT payable", AccountCategory.Liability),
        new CreateAccount(Id(), "2800", "Share capital", AccountCategory.Equity),
        new CreateAccount(Id(), "3000", "Revenue", AccountCategory.Income),
        new CreateAccount(Id(), "4000", "Purchases", AccountCategory.Expense),
    ];

    /// <summary>The company with the chart, and another company with account 0500 (never listed in ours).</summary>
    public static InMemoryKernel NewKernel()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), new TestJournalModule());
        Given(kernel, NewCompany());
        Given(kernel, ChartCommands());
        Given(kernel, Other, new CreateCompany(Id(), OtherCompany, "Other Ltd", "87654321", "EUR", Country, new DateOnly(2026, 1, 1)));
        Given(kernel, Other, new CreateAccount(Id(), "0500", "Other company's cash", AccountCategory.Asset));
        return kernel;
    }

    public static void Given(InMemoryKernel kernel, params Command[] commands) => Given(kernel, TestContexts.Default, commands);

    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }
    }

    /// <summary>Posts one entry in the default company.</summary>
    public static void Post(InMemoryKernel kernel, DateOnly date, string documentNo, params (string Account, decimal Amount)[] lines) =>
        Given(kernel, new PostTestJournal(Id(), date, documentNo, [.. lines.Select(l => new TestJournalLine(l.Account, l.Amount, documentNo + " " + l.Account))]));

    public static ReadScope Scope(InMemoryKernel kernel, IExplainService? explain = null) =>
        new(TestContexts.Default.Tenant, Company, kernel, kernel, explain ?? kernel.Explainer());

    public static QueryDefinition Query(InMemoryKernel kernel, string name) => Assert.Single(kernel.Catalog.Queries, q => q.Name == name);

    public static RecordReadDefinition Record(InMemoryKernel kernel, string entity) => Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == entity);

    public static LookupDefinition Lookup(InMemoryKernel kernel, string entity) => Assert.Single(kernel.Catalog.Lookups, l => l.Entity == entity);

    /// <summary>One page of a query, rows as the web app reads them (camelCase JSON).</summary>
    public static async Task<(JsonElement[] Rows, string? Next)> PageAsync(
        InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters = null, string? after = null, int limit = 100, IExplainService? explain = null)
    {
        var page = await Query(kernel, query).Read(Scope(kernel, explain), new QueryRequest(filters ?? new Dictionary<string, string>(), after, limit), Ct);
        return ([.. page.Rows.Select(Wire)], page.Next);
    }

    /// <summary>Every row of a query, read page by page.</summary>
    public static async Task<JsonElement[]> AllRowsAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters = null, int limit = 100)
    {
        var rows = new List<JsonElement>();
        string? after = null;
        for (var pages = 0; pages < 1000; pages++)
        {
            var (page, next) = await PageAsync(kernel, query, filters, after, limit);
            rows.AddRange(page);
            if (next is null)
            {
                return [.. rows];
            }

            after = next;
        }

        throw new InvalidOperationException($"{query} never ended its paging.");
    }

    /// <summary>The account's journal lines, every page.</summary>
    public static Task<JsonElement[]> LinesOfAsync(InMemoryKernel kernel, string account, int limit = 100) =>
        AllRowsAsync(kernel, FinanceReadNames.AccountJournalLines, new Dictionary<string, string> { ["account"] = account }, limit);

    /// <summary>The record's values as the web app reads them; fails when the record is not found.</summary>
    public static async Task<(RecordSnapshot Snapshot, JsonElement Values)> AccountRecordAsync(InMemoryKernel kernel, string no)
    {
        var snapshot = await Record(kernel, FinanceReadNames.Account).Read(Scope(kernel), no, Ct);
        Assert.NotNull(snapshot);
        return (snapshot, Wire(snapshot.Values));
    }

    public static async Task<decimal> ExplainedBalanceAsync(InMemoryKernel kernel, string account)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(account, To: Today), MaxEntries: 1), Ct);
        return explanation?.Amount ?? 0m;
    }

    public static JsonElement Wire(object? value) => JsonElement.Parse(KernelJson.Serialize(value));

    public static string? Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : null;

    public static decimal Amount(JsonElement e, string property) => e.GetProperty(property).GetDecimal();

    public static bool Flag(JsonElement e, string property) => e.GetProperty(property).GetBoolean();

    public static JsonElement Row(JsonElement[] rows, string no) => Assert.Single(rows, r => Text(r, "no") == no);

    /// <summary>Debit minus credit of a journal-line row.</summary>
    public static decimal Net(JsonElement line) => Amount(line, "debit") - Amount(line, "credit");
}

/// <summary>Counts how the read surface asks the ledger, so a list that explains row by row is caught (spec A3).</summary>
public sealed class CountingExplain(IExplainService inner) : IExplainService
{
    private readonly List<string[]> _accountBatches = [];

    public int Explains { get; private set; }

    public int PartyBatches { get; private set; }

    public IReadOnlyList<string[]> AccountBatches => _accountBatches;

    public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default)
    {
        Explains++;
        return inner.ExplainAsync(context, request, cancellationToken);
    }

    public Task<IReadOnlyDictionary<PartyRef, decimal>> PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        PartyBatches++;
        return inner.PartyBalancesAsync(context, parties, cancellationToken);
    }

    public Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default)
    {
        _accountBatches.Add([.. accounts]);
        return inner.AccountBalancesAsync(context, accounts, asOf, cancellationToken);
    }
}
