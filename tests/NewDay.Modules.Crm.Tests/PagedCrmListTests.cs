using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// 5050 company contacts (plus K and its person P), 5050 opportunities with K (plus one with P), 5050 interactions with
/// K (plus one with P) and 5050 quotes to C (plus one to D); seeded once, in memory.
/// </summary>
public sealed class ManyCrmRecords
{
    public const int Each = 5050;

    public static readonly Guid PersonOpportunity = new("00000000-0000-4000-8000-0000000000d2");

    public ManyCrmRecords()
    {
        Kernel = NewKernel(NewCustomer(CustomerD, "Delta AS"), NewCompanyContact(), NewPerson());
        var commands = new List<Command>();
        for (var i = 0; i < Each; i++)
        {
            commands.Add(NewCompanyContact(Guid.NewGuid(), FormattableString.Invariant($"Contact {i:D4} OÜ")));
            commands.Add(NewOpportunity(Guid.NewGuid()));
            commands.Add(new LogInteraction(Id(), Guid.NewGuid(), InteractionKind.Call, FormattableString.Invariant($"Call {i}"), OccurredAt: At("2026-11-05T10:00:00Z").AddMinutes(i), ContactId: ContactK));
            commands.Add(NewQuote(Guid.NewGuid(), lines: [Line(1m, 10m)]));
        }

        commands.Add(NewOpportunity(PersonOpportunity, contactId: PersonP));
        commands.Add(new LogInteraction(Id(), Guid.NewGuid(), InteractionKind.Meeting, "Meeting P", OccurredAt: At("2026-11-06T10:00:00Z"), ContactId: PersonP));
        commands.Add(NewQuote(Guid.NewGuid(), lines: [Line(1m, 20m)], customerId: CustomerD));
        Given(Kernel, TestContexts.Default, [.. commands]);
    }

    public InMemoryKernel Kernel { get; }
}

/// <summary>
/// docs/specs/paged-read-models.md L20, L22, L24 for the CRM lists (#256): past the old 5000 cap every row is listed
/// once, every page reads O(page), filters read their own partition. Their order is not pinned by a spec (open
/// question 3), so these tests prove every-row-once and cost, not the order.
/// </summary>
public sealed class PagedCrmListTests(ManyCrmRecords data) : IClassFixture<ManyCrmRecords>
{
    private Task<List<TRow>> AllAsync<TRow>(string query, Dictionary<string, string>? filters = null, int limit = QueryDefinition.MaxLimit) =>
        PagedReadProbe.AllAsync<TRow>(data.Kernel, query, filters, limit, Ct);

    private static void Once(IEnumerable<string> ids, int expected)
    {
        var list = ids.ToList();
        Assert.Equal(expected, list.Count);
        Assert.Equal(expected, list.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task L20_every_crm_list_pages_through_more_than_5000_rows_once_each()
    {
        Once((await AllAsync<ContactListRow>(CrmReadNames.ContactList)).Select(r => r.Id), ManyCrmRecords.Each + 2);
        Once((await AllAsync<OpportunityListRow>(CrmReadNames.OpportunityList)).Select(r => r.Id), ManyCrmRecords.Each + 1);
        Once((await AllAsync<InteractionListRow>(CrmReadNames.InteractionList)).Select(r => r.Id), ManyCrmRecords.Each + 1);
        Once((await AllAsync<SalesQuoteListRow>(CrmReadNames.QuoteList)).Select(r => r.Id), ManyCrmRecords.Each + 1);
    }

    [Fact]
    public async Task L22_a_filter_reads_its_own_partition_among_5000_others()
    {
        // [SCENARIO] L22: the person's opportunity and interaction, the company's people, D's quote: one row each, read
        // without the 5050 rows of K or C.
        var opportunities = await AllAsync<OpportunityListRow>(CrmReadNames.OpportunityList, new() { ["contactId"] = PersonP.ToString("D") }, QueryDefinition.DefaultLimit);
        var interactions = await AllAsync<InteractionListRow>(CrmReadNames.InteractionList, new() { ["contactId"] = PersonP.ToString("D") }, QueryDefinition.DefaultLimit);
        var people = await AllAsync<ContactListRow>(CrmReadNames.ContactList, new() { ["companyContactId"] = ContactK.ToString("D") }, QueryDefinition.DefaultLimit);
        var quotes = await AllAsync<SalesQuoteListRow>(CrmReadNames.QuoteList, new() { ["customerId"] = CustomerD.ToString("D") }, QueryDefinition.DefaultLimit);

        Assert.Equal([ManyCrmRecords.PersonOpportunity.ToString("D")], opportunities.Select(r => r.Id));
        Assert.Equal(["Meeting P"], interactions.Select(r => r.Subject));
        Assert.Equal([PersonP.ToString("D")], people.Select(r => r.Id));
        Assert.Equal([CustomerD.ToString("D")], quotes.Select(r => r.CustomerId));
    }

    [Fact]
    public async Task L24_the_contact_lookup_finds_a_word_start_past_5000_contacts_reading_only_the_options()
    {
        // [SCENARIO] L24: "puit" finds K "Põhja Puit OÜ" among 5052 contacts; "hja" (inside a word) does not.
        var (found, read) = await PagedReadProbe.LookupAsync(data.Kernel, CrmReadNames.Contact, "puit", LookupDefinition.DefaultLimit, Ct);
        var (inside, _) = await PagedReadProbe.LookupAsync(data.Kernel, CrmReadNames.Contact, "hja", LookupDefinition.DefaultLimit, Ct);

        Assert.Equal([ContactK.ToString("D")], found.Select(o => o.Id));
        Assert.Empty(inside);
        Assert.True(read <= PagedReadProbe.Bound(LookupDefinition.DefaultLimit), $"read {read} states");
    }
}
