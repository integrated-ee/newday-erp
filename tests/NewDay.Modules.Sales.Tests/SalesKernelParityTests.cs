using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class SalesPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The slice's sales scenarios (C1+C2, V1, V4, V7, E1, E2) run with identical inputs on the PostgreSQL
/// kernel and the in-memory kernel: the events, journal lines, numbers, explain facts and record history
/// must be the same, so what the module tests prove in memory holds in production. Needs Docker.
/// </summary>
public sealed class SalesKernelParityTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    // Fixed command ids, so both kernels get exactly the same commands (ids derive stream versions,
    // plan ids and the audit; random ids would make the comparison meaningless).
    private static readonly Guid CompanyCmd = new("5a1e0000-0000-4000-8000-000000000001");
    private static readonly Guid PackCmd = new("5a1e0000-0000-4000-8000-000000000002");
    private static readonly Guid CustomerCmd = new("5a1e0000-0000-4000-8000-000000000003");
    private static readonly Guid RenameCmd = new("5a1e0000-0000-4000-8000-000000000004");
    private static readonly Guid UsdCmd = new("5a1e0000-0000-4000-8000-000000000005");
    private static readonly Guid RateCmd = new("5a1e0000-0000-4000-8000-000000000006");
    private static readonly Guid InvoiceCmd = new("5a1e0000-0000-4000-8000-000000000007");
    private static readonly Guid CreditCmd = new("5a1e0000-0000-4000-8000-000000000008");
    private static readonly Guid UsdInvoiceCmd = new("5a1e0000-0000-4000-8000-000000000009");

    private sealed record Outcome(
        string Steps,
        IReadOnlyList<string> Numbers,
        IReadOnlyList<(string Account, decimal Amount)[]> Entries,
        string Balance,
        string Documents,
        string History,
        IReadOnlyList<StoredRecordVersion> CustomerVersions);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task Customers_invoices_credit_memos_and_explain_agree_on_postgres_and_in_memory()
    {
        // [SCENARIO] Design rule 3 and the test strategy: a module proven on the in-memory kernel must
        // behave the same on PostgreSQL. Same commands in, same events, lines, numbers, facts and history out.
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory, memory, memory.Catalog);
        var onPostgres = await PlayAsync(pg, pg, pg.Catalog);

        // What the slice spec says, on both kernels.
        foreach (var outcome in new[] { inMemory, onPostgres })
        {
            Assert.Equal(new[] { "SI-1", "SC-1", "SI-2" }, outcome.Numbers);
            Assert.Equal(new[] { (EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m) }, outcome.Entries[0]);
            Assert.Equal(new[] { (EstonianAccounts.Receivables, -434.00m), (EstonianAccounts.Revenue, 350.00m), (EstonianAccounts.VatPayable, 84.00m) }, outcome.Entries[1]);
            Assert.Equal(new[] { (EstonianAccounts.Receivables, 114.08m), (EstonianAccounts.Revenue, -92.00m), (EstonianAccounts.VatPayable, -22.08m) }, outcome.Entries[2]);
            // E2 must have produced facts, or the parity below would hold for two empty explanations.
            Assert.Contains("\"tax.rate\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("\"350.00\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("\"100.00 USD\"", outcome.Documents, StringComparison.Ordinal);
            Assert.Contains("sales.post-credit-memo", outcome.Balance, StringComparison.Ordinal);
            Assert.Contains("customer.update", outcome.History, StringComparison.Ordinal);

            // C1 + C2: customer C is a record with two saved versions, each tied to the command that made it.
            var c = SalesStreams.Customer(Company, CustomerC);
            Assert.Equal(new[] { 1L, 2L }, outcome.CustomerVersions.Select(v => v.Version).ToArray());
            Assert.Equal(new[] { CustomerCmd, RenameCmd }, outcome.CustomerVersions.Select(v => v.CommandId).ToArray());
            Assert.All(outcome.CustomerVersions, v => Assert.Equal(c, v.Record));
            Assert.Equal(
                new CustomerState(CustomerC, "Acme Group OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 2, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic, Number: "C-0001"), // Number: spec slice-4/parties P1 (#248)
                outcome.CustomerVersions[1].State);
        }

        Assert.Equal(
            Json(inMemory.CustomerVersions.Select(v => new { v.Record, v.Version, v.State, v.CommandId })),
            Json(onPostgres.CustomerVersions.Select(v => new { v.Record, v.Version, v.State, v.CommandId })));

        Assert.Equal(inMemory.Steps, onPostgres.Steps);
        Assert.Equal(inMemory.Balance, onPostgres.Balance);
        Assert.Equal(inMemory.Documents, onPostgres.Documents);
        Assert.Equal(inMemory.History, onPostgres.History);
    }

    private static async Task<Outcome> PlayAsync(IKernel kernel, IKernelHistory history, ModuleCatalog catalog)
    {
        var steps = new List<object>();
        var numbers = new List<string>();
        var entries = new List<(string, decimal)[]>();

        async Task<ExecutionResult> Exec(CommandContext context, Command command)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
            return result;
        }

        async Task Post(CommandContext context, Command command)
        {
            var result = await Exec(context, command);
            numbers.Add(Assert.Single(result.Numbers).Value);
            entries.Add(AccountsAndAmounts(Assert.Single(result.JournalEntries)));
        }

        await Exec(TestContexts.Default, NewCompany(CompanyCmd));
        await Exec(TestContexts.Default, ApplyPack(PackCmd));
        await Exec(TestContexts.Default, NewCustomer(commandId: CustomerCmd)); // C1
        await Exec(TestContexts.AgentForUser, new UpdateCustomer(RenameCmd, CustomerC, Name: "Acme Group OÜ")); // C2
        await Exec(TestContexts.Default, CreateUsd(UsdCmd));
        await Exec(TestContexts.Default, UsdRate(new DateOnly(2026, 11, 1), 0.92m, RateCmd));
        await Post(TestContexts.AgentForUser, V1Invoice(InvoiceCmd)); // V1
        await Post(TestContexts.Default, CreditMemo("SI-1", new DateOnly(2026, 11, 20), CreditCmd)); // V4
        await Post(TestContexts.Default, new PostSalesInvoice(UsdInvoiceCmd, CustomerC, Nov5, [Line(1m, 100.00m)], Currency: Usd)); // V7

        var explainer = new ExplainService(catalog, history);
        var balance = await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(EstonianAccounts.Receivables, SalesStreams.Party(CustomerC))), Ct);
        var documents = new List<object?>();
        foreach (var no in new[] { "SI-1", "SC-1", "SI-2" })
        {
            documents.Add(Project(await explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(no)), Ct)));
        }

        var customer = await explainer.GetHistoryAsync(TestContexts.Default, new HistoryRequest(SalesStreams.Customer(Company, CustomerC)), Ct);
        var changes = customer.Changes.Select(c => new { c.FromVersion, c.ToVersion, c.CommandId, c.CommandName, c.Actor, c.OnBehalfOf, c.Events, c.Before, c.After, c.Fields }).ToArray();

        var versions = await history.ReadRecordVersionsAsync(TestContexts.Default.Tenant, SalesStreams.Customer(Company, CustomerC), Ct);

        return new Outcome(Json(steps), numbers, entries, Json(Project(balance)), Json(documents), Json(new { customer.Version, changes }), versions);
    }

    /// <summary>An explanation without journal sequences and commit times, which differ between kernels by design.</summary>
    private static object? Project(Explanation? explanation) => explanation is null ? null : new
    {
        explanation.Amount,
        explanation.Currency,
        explanation.EntryCount,
        Entries = explanation.Entries.Select(e => new
        {
            e.PostingDate,
            e.DocumentNo,
            e.Description,
            e.Amount,
            Command = new { e.Command.CommandId, e.Command.CommandName, e.Command.Actor, e.Command.OnBehalfOf },
            Lines = e.Lines.Select(l => new
            {
                l.Index,
                l.Line,
                Facts = l.Facts.Select(f => new { f.Code, f.Value, Source = f.Source?.ToString() }).ToArray(),
            }).ToArray(),
        }).ToArray(),
    };
}
