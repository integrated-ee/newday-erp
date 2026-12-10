using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// ADR 0024 (amends ADR 0009 item 4), the read side: the ledger stores a receivable line's text as the document number
/// only and names the customer by party reference; the surfaces that show journal lines to people show the text
/// followed by the customer's name, read now (<see cref="JournalLineText"/>, <see cref="PartyLineNames"/>): a simulated
/// or executed step's lines, explain and the account's journal lines. After an erasure the name reads as the
/// placeholder, never the plaintext, and the stored texts never change. Private customer M ("Mari Maasikas") with the
/// real modules and the Estonian pack, in memory and on PostgreSQL (Docker).
/// </summary>
public sealed class PartyLineTextTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly Guid M = new("00000000-0000-4000-8000-00000000c0e2");

    private const string MName = "Mari Maasikas";

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static PostSalesInvoice InvoiceToM() => new(Id(), M, new DateOnly(2026, 11, 5), [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    /// <summary>Company EE (fiscal year 2026), private customer M, SI-1 to M credited in full the next day (balance zero).</summary>
    private static InMemoryKernel NewKernel(TestClock clock)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [
            NewCompany() with { FiscalYearStart = new DateOnly(2026, 1, 1) },
            ApplyPack(),
            new CreateCustomer(Id(), M, MName, EstonianPostingGroups.Domestic, 14, null, null, "Kase 1, Tartu", PartyVatTreatment.Domestic),
            InvoiceToM(),
            CreditMemo("SI-1", new DateOnly(2026, 11, 6)),
        ]);
        return kernel;
    }

    private static async Task<string?[]> AccountLineTextsAsync(InMemoryKernel kernel) =>
        [.. (await kernel.Explainer().AccountLinesAsync(TestContexts.Default, EstonianAccounts.Receivables, 10, null, Ct)).Select(l => l.Description)];

    private static async Task<string?> ExplainedReceivableTextAsync(InMemoryKernel kernel, string documentNo)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(documentNo)), Ct);
        Assert.NotNull(explanation);
        var receivable = Assert.Single(explanation.Entries).Lines[0];
        return JournalLineText.Display(receivable.Line, receivable.Facts);
    }

    [Fact]
    public void A_simulated_step_shows_the_receivable_line_with_the_customers_name_and_stores_the_number_only()
    {
        var kernel = NewKernel(new TestClock(Start));
        var plan = CommandPlan.Of(InvoiceToM());

        var result = kernel.Simulate(TestContexts.Default, plan);

        Assert.True(result.Succeeded, Json(result.Errors));
        var step = Assert.Single(result.Steps);
        var texts = Assert.Single(PartyLineNames.Texts(kernel.Catalog, TestContexts.Default, result.PlanId, 0, step));
        Assert.Equal(new[] { "SI-2 " + MName, "SI-2 Teenused", "SI-2 Standardmäär 24%" }, texts);
        Assert.Equal("SI-2", Assert.Single(step.JournalEntries).Lines[0].Description);
    }

    [Fact]
    public async Task Explain_and_the_accounts_lines_show_the_customers_name_after_the_number()
    {
        var kernel = NewKernel(new TestClock(Start));

        Assert.Equal(new[] { "SC-1 " + MName, "SI-1 " + MName }, await AccountLineTextsAsync(kernel));
        Assert.Equal("SI-1 " + MName, await ExplainedReceivableTextAsync(kernel, "SI-1"));
        Assert.All(kernel.Journal, p => Assert.DoesNotContain(MName, p.Entry.Lines.Select(l => l.Description ?? string.Empty)));
    }

    [Theory]
    [InlineData("2027-02-01T09:00:00Z")] // during retention: the document data is restricted
    [InlineData("2034-01-01T09:00:00Z")] // after retention: both keys are shredded
    public async Task After_erasure_the_lines_show_the_placeholder_never_the_name_and_the_ledger_is_unchanged(string erasedAt)
    {
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock);
        var journalBefore = Json(kernel.Journal.Select(p => new { p.CommandId, p.Entry }));
        clock.Now = DateTimeOffset.Parse(erasedAt, System.Globalization.CultureInfo.InvariantCulture);
        var person = TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

        var erased = kernel.Execute(person, CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M)])));

        Assert.True(erased.Committed, Json(erased.Errors));
        var placeholder = ErasedPersonalData.Placeholder;
        Assert.Equal(new[] { "SC-1 " + placeholder, "SI-1 " + placeholder }, await AccountLineTextsAsync(kernel));
        Assert.Equal("SI-1 " + placeholder, await ExplainedReceivableTextAsync(kernel, "SI-1"));
        Assert.Equal(journalBefore, Json(kernel.Journal.Select(p => new { p.CommandId, p.Entry })));
    }

    [Fact]
    public async Task On_postgresql_the_accounts_lines_show_the_placeholder_after_erasure_and_the_ledger_keeps_the_number()
    {
        var clock = new TestClock(Start);
        await using var pg = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(),
            AllModules(),
            new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() },
            Ct);
        foreach (var command in new Command[]
        {
            NewCompany() with { FiscalYearStart = new DateOnly(2026, 1, 1) },
            ApplyPack(),
            new CreateCustomer(Id(), M, MName, EstonianPostingGroups.Domestic, 14, null, null, "Kase 1, Tartu", PartyVatTreatment.Domestic),
            InvoiceToM(),
            CreditMemo("SI-1", new DateOnly(2026, 11, 6)),
        })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var explainer = new ExplainService(ModuleCatalog.Build(AllModules()), pg);
        async Task<string?[]> TextsAsync() =>
            [.. (await explainer.AccountLinesAsync(TestContexts.Default, EstonianAccounts.Receivables, 10, null, Ct)).Select(l => l.Description)];
        Assert.Equal(new[] { "SC-1 " + MName, "SI-1 " + MName }, await TextsAsync());

        clock.Now = new DateTimeOffset(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);
        var person = TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };
        var erased = await pg.ExecuteAsync(person, CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M)])), Ct);

        Assert.True(erased.Committed, Json(erased.Errors));
        Assert.Equal(new[] { "SC-1 " + ErasedPersonalData.Placeholder, "SI-1 " + ErasedPersonalData.Placeholder }, await TextsAsync());
        Assert.All(await pg.ReadJournalAsync(Ct), p => Assert.DoesNotContain(MName, p.Entry.Lines.Select(l => l.Description ?? string.Empty)));
    }
}
