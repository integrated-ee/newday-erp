using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Review finding M2 on PR #736 (docs/specs/list-usability-2.md section 7, #327): the inbox's file name sort is keyed in
/// the company's collation, as every list of names is. The slot is answered here by a collation that swaps P and S, an
/// order no pack ships, so the test sees the slot decide.
/// </summary>
public sealed class InboxCollationReviewTests
{
    private sealed class SwapPs : TextCollation
    {
        public static readonly SwapPs Instance = new();

        private SwapPs()
            : base("x-swap-ps")
        {
        }

        public override string SortKey(string? text) => new([.. ListKeys.Text(text).Select(c => c switch { 'P' => 'S', 'S' => 'P', _ => c })]);
    }

    private sealed class SwapPsModule : IModule
    {
        public string Name => "test.collation";

        public void Register(IModuleBuilder builder) => builder.Provide(TextCollations.Company, new Provider());

        private sealed class Provider : IChainedProvider<CompanyCollationRequest, TextCollation>
        {
            public TextCollation Provide(CompanyCollationRequest request, TextCollation previous, IReadContext reads) => SwapPs.Instance;
        }
    }

    private static string[] Files(InMemoryKernel kernel, string sort)
    {
        var query = Assert.Single(kernel.Catalog.Queries, x => x.Name == InboxReadNames.ItemsQuery);
        var request = new QueryRequest(new Dictionary<string, string>(), null, 1)
        {
            SeesUntrustedText = true,
            Sort = new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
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
    public void M2_the_inbox_file_name_sort_follows_the_company_collation()
    {
        var kernel = new InMemoryKernel(new InboxModule(), new SwapPsModule());
        Given(kernel, Person, Upload(P1));
        Given(kernel, Mailbox, FromMail(S1, fileName: "statement.xml", mediaType: InboundMediaTypes.Xml, kind: InboundKinds.BankStatement, format: "camt.053", receivedAt: At.AddHours(1)));

        Assert.Equal(["statement.xml", "p1.pdf"], Files(kernel, "fileName"));
        Assert.Equal(["p1.pdf", "statement.xml"], Files(kernel, "-fileName"));
    }
}
