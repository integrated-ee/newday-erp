using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// docs/specs/paged-read-models.md open question 3, as decided: contacts by name ignoring case; opportunities latest
/// expected close date first (the state has no creation date); interactions and quotes newest first. Each list is read
/// one row per page, so the order holds across cursors too.
/// </summary>
public sealed class CrmListOrderTests
{
    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static Task<List<TRow>> AllAsync<TRow>(InMemoryKernel kernel, string query) =>
        PagedReadProbe.AllAsync<TRow>(kernel, query, null, 1, Ct);

    [Fact]
    public async Task Contacts_are_listed_by_name_ignoring_case()
    {
        var kernel = NewKernel(
            NewCompanyContact(Guid.NewGuid(), "zeta OÜ"),
            NewCompanyContact(Guid.NewGuid(), "Alfa AS"),
            NewCompanyContact(Guid.NewGuid(), "beta OÜ"));

        var rows = await AllAsync<ContactListRow>(kernel, CrmReadNames.ContactList);

        Assert.Equal(["Alfa AS", "beta OÜ", "zeta OÜ"], rows.Select(r => r.Name));
    }

    [Fact]
    public async Task Opportunities_are_listed_latest_expected_close_date_first()
    {
        var kernel = NewKernel(NewCompanyContact());
        Given(
            kernel,
            TestContexts.Default,
            NewOpportunity(Guid.NewGuid()) with { Name = "Mid", ExpectedCloseDate = new DateOnly(2026, 12, 15) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Late", ExpectedCloseDate = new DateOnly(2027, 1, 31) },
            NewOpportunity(Guid.NewGuid()) with { Name = "Soon", ExpectedCloseDate = new DateOnly(2026, 11, 30) });

        var rows = await AllAsync<OpportunityListRow>(kernel, CrmReadNames.OpportunityList);

        Assert.Equal(["Late", "Mid", "Soon"], rows.Select(r => r.Name));
    }

    [Fact]
    public async Task Interactions_are_listed_newest_first()
    {
        var kernel = NewKernel(NewCompanyContact());
        Given(
            kernel,
            TestContexts.Default,
            new LogInteraction(Id(), Guid.NewGuid(), InteractionKind.Call, "Tuesday", OccurredAt: At("2026-11-03T10:00:00Z"), ContactId: ContactK),
            new LogInteraction(Id(), Guid.NewGuid(), InteractionKind.Call, "Thursday", OccurredAt: At("2026-11-05T10:00:00Z"), ContactId: ContactK),
            new LogInteraction(Id(), Guid.NewGuid(), InteractionKind.Call, "Monday", OccurredAt: At("2026-11-02T10:00:00Z"), ContactId: ContactK));

        var rows = await AllAsync<InteractionListRow>(kernel, CrmReadNames.InteractionList);

        Assert.Equal(["Thursday", "Tuesday", "Monday"], rows.Select(r => r.Subject));
    }

    [Fact]
    public async Task Quotes_are_listed_newest_first()
    {
        var kernel = NewKernel();
        Given(
            kernel,
            TestContexts.Default,
            NewQuote(Guid.NewGuid(), lines: [Line(1m, 10m)]) with { QuoteDate = Nov5.AddDays(-2), Reference = "older" },
            NewQuote(Guid.NewGuid(), lines: [Line(1m, 10m)]) with { QuoteDate = Nov5, Reference = "newest" },
            NewQuote(Guid.NewGuid(), lines: [Line(1m, 10m)]) with { QuoteDate = Nov5.AddDays(-5), Reference = "oldest" });

        var rows = await AllAsync<SalesQuoteListRow>(kernel, CrmReadNames.QuoteList);

        Assert.Equal([Nov5, Nov5.AddDays(-2), Nov5.AddDays(-5)], rows.Select(r => r.QuoteDate));
    }
}
