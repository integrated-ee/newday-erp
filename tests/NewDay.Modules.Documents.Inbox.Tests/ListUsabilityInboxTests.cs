using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/list-usability-2.md LV37 (#364): the inbox searched by file name and sender, filtered by status (options
/// new, done, dismissed) and sorted by file name or received time, never showing another company's items.
/// </summary>
public sealed class ListUsabilityInboxTests
{
    /// <summary>IN14's givens: P1 uploaded at 10:00 and dismissed; S1 by mail at 11:00 from billing@vendor.example; C1 in another company.</summary>
    private static InMemoryKernel Items()
    {
        var kernel = NewKernel();
        Given(kernel, Person, Upload(P1), new DismissInboxItem(Id(), ItemOf(P1), "spam"));
        Given(kernel, Mailbox, FromMail(S1, fileName: "statement.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.BankStatement, format: "camt.053", receivedAt: At.AddHours(1)));
        Given(kernel, Person with { Company = OtherCompany }, Upload(C1, fileName: "other.csv", mediaType: InboundMediaTypes.Csv));
        return kernel;
    }

    private static string[] Files(InMemoryKernel kernel, string? q = null, string? sort = null, string? status = null)
    {
        var query = Assert.Single(kernel.Catalog.Queries, x => x.Name == InboxReadNames.ItemsQuery);
        var request = new QueryRequest(status is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["status"] = status }, null, 1)
        {
            // A person reads (docs/specs/agent-redaction.md decision 13).
            SeesUntrustedText = true,
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
        };
        var files = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = query.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), request, Ct).GetAwaiter().GetResult();
            files.AddRange(page.Rows.Cast<InboxItemRow>().Select(r => r.FileName!));
            if (page.Next is null)
            {
                return [.. files];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("inbox.items did not end.");
    }

    [Fact]
    public void LV37_the_inbox_by_status_search_and_sort()
    {
        // [SCENARIO] LV37.
        var kernel = Items();

        Assert.Equal(["statement.xml", "p1.pdf"], Files(kernel));
        Assert.Equal(["statement.xml"], Files(kernel, status: "new"));
        Assert.Equal(["p1.pdf"], Files(kernel, status: "dismissed"));
        Assert.Equal(["statement.xml"], Files(kernel, q: "billing"));
        Assert.Equal(["p1.pdf"], Files(kernel, q: "p1"));
        Assert.Empty(Files(kernel, q: "other"));
        Assert.Equal(["p1.pdf", "statement.xml"], Files(kernel, sort: "fileName"));
        Assert.Equal(["statement.xml", "p1.pdf"], Files(kernel, sort: "-receivedAt"));
        Assert.Equal(["p1.pdf", "statement.xml"], Files(kernel, sort: "receivedAt"));
    }
}
