using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/agent-redaction.md (#576) AR8 for <c>inbox.items</c>: a redacted reader's <c>q</c> skips the file name and the
/// sender (decision 7), so an agent cannot probe them letter by letter.
/// </summary>
public sealed class InboxRedactedSearchTests
{
    private static string[] Ids(InMemoryKernel kernel, string q, bool person)
    {
        var query = Assert.Single(kernel.Catalog.Queries, x => x.Name == InboxReadNames.ItemsQuery);
        var request = new QueryRequest(new Dictionary<string, string>(), null, 1) { Search = q, SeesUntrustedText = person };
        var ids = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = query.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), request, Ct).GetAwaiter().GetResult();
            ids.AddRange(page.Rows.Cast<InboxItemRow>().Select(r => r.Id));
            if (page.Next is null)
            {
                return [.. ids];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("inbox.items did not end.");
    }

    [Theory]
    [InlineData("billing")]
    [InlineData("p1")]
    [InlineData("statement")]
    public void AR8_a_redacted_readers_search_by_file_name_or_sender_finds_nothing(string q)
    {
        // [SCENARIO] AR8 with LV37's givens: P1 uploaded, S1 mailed from billing@vendor.example.
        var kernel = NewKernel();
        Given(kernel, Person, Upload(P1));
        Given(kernel, Mailbox, FromMail(S1, fileName: "statement.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.BankStatement, format: "camt.053", receivedAt: At.AddHours(1)));

        Assert.NotEmpty(Ids(kernel, q, person: true));
        Assert.Empty(Ids(kernel, q, person: false));
    }
}
