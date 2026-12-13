using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Review finding M2 on PR #736 (docs/specs/list-usability-2.md section 7, #327): the CRM lists and lookups order names
/// in the company's collation, as every list of names does. The test company is Estonian (the pack is applied), so
/// Š, Z, Ž come between S and T and Õ, Ä, Ö, Ü after W; today's ordinal order would put them last.
/// </summary>
public sealed class CrmCollationReviewTests
{
    private static readonly string[] Names = ["Õun OÜ", "Šokolaad OÜ", "Tamm AS", "Ärikas AS", "Saar OÜ", "Zoja AS"];

    private static readonly string[] Estonian = ["Saar OÜ", "Šokolaad OÜ", "Zoja AS", "Tamm AS", "Õun OÜ", "Ärikas AS"];

    [Fact]
    public async Task M2_contacts_list_and_lookup_by_name_in_the_Estonian_alphabet()
    {
        var kernel = NewKernel([.. Names.Select(n => (Command)NewCompanyContact(Guid.NewGuid(), n))]);

        Assert.Equal(Estonian, CrmListReads.All<ContactListRow>(kernel, CrmReadNames.ContactList, CrmListReads.Request(2)).Select(r => r.Name));
        Assert.Equal(Estonian, CrmListReads.All<ContactListRow>(kernel, CrmReadNames.ContactList, CrmListReads.Request(2, sort: "name")).Select(r => r.Name));
        var (options, _) = await PagedReadProbe.LookupAsync(kernel, CrmReadNames.Contact, "", 20, Ct);
        Assert.Equal(Estonian, options.Select(o => o.Label));
    }

    [Fact]
    public async Task M2_opportunities_sort_by_name_and_their_lookup_in_the_Estonian_alphabet()
    {
        var kernel = NewKernel(NewCompanyContact());
        Given(kernel, TestContexts.Default, [.. Names.Select(n => (Command)(NewOpportunity(Guid.NewGuid()) with { Name = n, ExpectedCloseDate = Nov30 }))]);

        Assert.Equal(Estonian, CrmListReads.All<OpportunityListRow>(kernel, CrmReadNames.OpportunityList, CrmListReads.Request(2, sort: "name")).Select(r => r.Name));
        Assert.Equal(Estonian, CrmListReads.All<OpportunityListRow>(kernel, CrmReadNames.OpportunityList, CrmListReads.Request(2)).Select(r => r.Name));
        var (options, _) = await PagedReadProbe.LookupAsync(kernel, CrmReadNames.Opportunity, "", 20, Ct);
        Assert.Equal(Estonian, options.Select(o => o.Label));
    }
}
