using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class CrmPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The CRM scenarios on the PostgreSQL kernel (needs Docker): the same commands give the same events,
/// record versions, numbers, lines and history as in memory (R1, R6, R13, R16–R18, R22, R25, R27, R32,
/// R33, R37), and two invoices from one accepted quote racing each other commit exactly once (R43).
/// </summary>
public sealed class CrmKernelParityTests(CrmPostgres postgres) : IClassFixture<CrmPostgres>
{
    private static readonly DateTimeOffset AtNine = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    // Fixed command ids: ids derive stream versions, plan ids and the audit, so both kernels get the same commands.
    private static Guid Cmd(int n) => new(FormattableString.Invariant($"c7a00000-0000-4000-8000-{n:D12}"));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Script() =>
    [
        new CreateCompany(Cmd(1), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        new ApplyCountryPack(Cmd(2), EstonianLocalizationModule.PackCode),
        new CreateCustomer(Cmd(3), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
        NewCompanyContact(commandId: Cmd(4)),
        new UpdateContact(Cmd(5), ContactK, Phone: Optional.Of("+372 611 1111")),
        new LinkContactParty(Cmd(6), ContactK, CrmPartyKinds.Customer, CustomerC),
        new CreateOpportunity(Cmd(7), OpportunityO, "Website rebuild", ContactK, 12_000.00m, Dec15),
        new MoveOpportunity(Cmd(8), OpportunityO, "PROPOSAL"),
        new LogInteraction(Cmd(9), new Guid("00000000-0000-4000-8000-0000000001b1"), InteractionKind.Task, "Send the offer", ContactId: ContactK, OpportunityId: OpportunityO, DueDate: Day("2026-11-10")),
        new CompleteTask(Cmd(10), new Guid("00000000-0000-4000-8000-0000000001b1"), AtNine, "Sent"),
        new CreateSalesQuote(Cmd(11), QuoteQ, CustomerC, Nov5, Nov30, R27Lines(), OpportunityId: OpportunityO),
        new IssueSalesQuote(Cmd(12), QuoteQ),
        new AcceptSalesQuote(Cmd(13), QuoteQ, Nov5),
        InvoiceFromQuote(commandId: Cmd(14)),
        new WinOpportunity(Cmd(15), OpportunityO, Nov30, "Accepted SQ-1"),
    ];

    [Fact]
    public async Task The_crm_scenarios_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(AtNine);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory, memory, memory.Catalog);
        var onPostgres = await PlayAsync(pg, pg, pg.Catalog);

        foreach (var outcome in new[] { inMemory, onPostgres })
        {
            Assert.Equal(new[] { "C-0001", "SQ-1", "SI-1" }, outcome.Numbers); // C-0001: creating the customer draws its number (spec slice-4/parties P1)
            Assert.Contains("\"sales.quote-invoiced\"", outcome.Steps, StringComparison.Ordinal);
            Assert.Contains("crm.move-opportunity", outcome.History, StringComparison.Ordinal);
            Assert.Contains("contact.update", outcome.History, StringComparison.Ordinal);
        }

        Assert.Equal(inMemory.Steps, onPostgres.Steps);
        Assert.Equal(inMemory.Numbers, onPostgres.Numbers);
        Assert.Equal(inMemory.History, onPostgres.History);
        Assert.Equal(inMemory.Quote, onPostgres.Quote);
    }

    [Fact]
    public async Task R43_two_invoices_from_one_accepted_quote_at_the_same_time_commit_exactly_once()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Script().Take(13))
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        // Both postings leave the barrier together, so they really race for the quote and the SI series.
        using var start = new Barrier(2);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(
            () =>
            {
                start.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(InvoiceFromQuote()), Ct);
            },
            Ct)));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var refused = Assert.Single(results, r => !r.Committed);
        Assert.Contains(refused.Errors, e => e.Code == CrmErrors.QuoteAlreadyInvoiced);
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct)); // no gap: one invoice, SI-1
        var quote = await pg.StateAsync<SalesQuoteState>(CrmStreams.Quote(Company, QuoteQ), Ct);
        Assert.Equal("SI-1", quote!.InvoiceNo);
        Assert.Single(await pg.ReadJournalAsync(Ct));
    }

    [Fact]
    public async Task R51_retried_issue_and_invoice_from_a_quote_return_the_stored_results_on_postgres()
    {
        // The caller lost the replies and retries with the same command ids: no second SQ or SI number,
        // no second entry, and the retry of the invoice is not refused as quote.already-invoiced.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        var script = Script().Take(14).ToArray();
        foreach (var command in script)
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(given.Errors)}");
        }

        var issueAgain = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(script[11]), Ct);
        var invoiceAgain = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(script[13]), Ct);

        Assert.True(issueAgain.Committed && issueAgain.Duplicate, Json(issueAgain.Errors));
        Assert.True(invoiceAgain.Committed && invoiceAgain.Duplicate, Json(invoiceAgain.Errors));
        Assert.Equal(new[] { "SQ-1" }, issueAgain.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(new[] { "SI-1" }, invoiceAgain.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, CrmNumberSeries.Quote, Ct));
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        Assert.Single(await pg.ReadJournalAsync(Ct));
        var quoteEvents = await pg.ReadStreamAsync(TestContexts.Default.Tenant, CrmStreams.Quote(Company, QuoteQ), Ct);
        Assert.Single(quoteEvents, e => e.Event is SalesQuoteInvoiced);
        Assert.Single(quoteEvents, e => e.Event is SalesQuoteIssued);
    }

    [Fact]
    public async Task Quote_numbers_issued_concurrently_are_unique_and_gapless()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Script().Take(3))
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        var quotes = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var q in quotes)
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewQuote(q)), Ct)).Committed);
        }

        var issued = await Task.WhenAll(quotes.Select(q => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Issue(q)), Ct), Ct)));

        Assert.All(issued, r => Assert.True(r.Committed, Json(r.Errors)));
        var numbers = new List<string>();
        foreach (var q in quotes)
        {
            numbers.Add((await pg.StateAsync<SalesQuoteState>(CrmStreams.Quote(Company, q), Ct))!.No!);
        }

        Assert.Equal(Enumerable.Range(1, 12).Select(n => FormattableString.Invariant($"SQ-{n}")).Order(StringComparer.Ordinal), numbers.Order(StringComparer.Ordinal));
    }

    private sealed record Outcome(string Steps, IReadOnlyList<string> Numbers, string History, string Quote);

    private static async Task<Outcome> PlayAsync(IKernel kernel, IKernelHistory history, ModuleCatalog catalog)
    {
        var steps = new List<object>();
        var numbers = new List<string>();
        foreach (var command in Script())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
            numbers.AddRange(result.Numbers.Select(n => n.Value));
        }

        var explainer = new ExplainService(catalog, history);
        var histories = new List<object>();
        foreach (var stream in new[] { CrmStreams.Contact(Company, ContactK), CrmStreams.Opportunity(Company, OpportunityO), CrmStreams.Quote(Company, QuoteQ) })
        {
            var h = await explainer.GetHistoryAsync(TestContexts.Default, new HistoryRequest(stream), Ct);
            histories.Add(new { h.Version, Changes = h.Changes.Select(c => new { c.FromVersion, c.ToVersion, c.CommandId, c.CommandName, c.Actor, c.Events, c.Before, c.After, c.Fields }).ToArray() });
        }

        var quoteState = kernel is InMemoryKernel memory
            ? memory.State<SalesQuoteState>(CrmStreams.Quote(Company, QuoteQ))
            : await ((PostgresKernel)kernel).StateAsync<SalesQuoteState>(CrmStreams.Quote(Company, QuoteQ), Ct);

        return new Outcome(Json(steps), numbers, Json(histories), Json(quoteState));
    }
}
