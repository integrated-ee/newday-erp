using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/list-usability-2.md LV75-LV77 (re-review m3 of #364) on lists read in memory: a cursor holds only the last
/// row's key, never a value it was sorted by (no name in an address or a header); it is bound to its company; and a cursor
/// whose row has left the list is refused (<see cref="FormatException"/>, on REST 400 <c>query.invalid-paging</c>), never
/// a page from a guessed position.
/// </summary>
public sealed class ListUsabilityCursorTests
{
    private static readonly Guid OtherCompany = new("00000000-0000-4000-8000-0000003640cc");

    private static CommandContext InOther => TestContexts.Default with { Company = new CompanyId(OtherCompany) };

    private static QueryRequest Request(int limit, string? sort = null, IReadOnlyDictionary<string, string>? filters = null) =>
        new(filters ?? new Dictionary<string, string>(), null, limit) { Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')) };

    private static Task<QueryPage> PageAsync(InMemoryKernel kernel, string query, QueryRequest request, Guid? company = null) =>
        Assert.Single(kernel.Catalog.Queries, q => q.Name == query)
            .Read(new ReadScope(TestContexts.Default.Tenant, new CompanyId(company ?? Company.Value), kernel, kernel, kernel.Explainer()), request, Ct);

    /// <summary>The cursor as text and every segment of it read as base64url and as base64, so an encoded name is found too.</summary>
    private static IEnumerable<string> Readings(string cursor)
    {
        yield return cursor;
        yield return Uri.UnescapeDataString(cursor);
        foreach (var part in cursor.Split('.', '~', ':', '|').Append(cursor))
        {
            foreach (var candidate in new[] { part.Replace('-', '+').Replace('_', '/'), part })
            {
                var padded = candidate.PadRight(candidate.Length + ((4 - (candidate.Length % 4)) % 4), '=');
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(padded);
                }
                catch (FormatException)
                {
                    continue;
                }

                yield return Encoding.UTF8.GetString(bytes);
                yield return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    [Theory]
    [InlineData("-name")]
    [InlineData("name")]
    public async Task LV75_a_cursor_of_a_list_sorted_by_a_persons_name_holds_no_part_of_the_name(string sort)
    {
        // [SCENARIO] LV75: resources are people (personal data); resource.list?sort=-name&limit=1 hands out a cursor after
        // "Mari Maasikas" or "Jaan Tamm" that holds the row's id, not the name, in any encoding.
        var kernel = NewKernel();

        var page = await PageAsync(kernel, ProjectReadNames.ResourceList, Request(1, sort));

        Assert.NotNull(page.Next);
        foreach (var reading in Readings(page.Next))
        {
            foreach (var word in new[] { "Mari", "Maasikas", "Jaan", "Tamm", "MARI", "JAAN", "MAA", "TAM" })
            {
                Assert.DoesNotContain(word, reading, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task LV76_a_cursor_of_company_A_is_refused_in_company_B()
    {
        // [SCENARIO] LV76: both companies list WEB-1 and FIX-1 under the same codes; A's cursor after FIX-1 is not B's.
        var kernel = NewKernel(NewWeb1(), NewFix1());
        Given(
            kernel,
            InOther,
            new CreateCompany(Id(), OtherCompany, "Other OÜ", "87654321", Eur, "EE", new DateOnly(2026, 1, 1)),
            ApplyPack(),
            NewCustomer(),
            NewCalendar(),
            NewR1(),
            NewR2(),
            NewWeb1(),
            NewFix1());
        var first = Request(1, "code");
        var inA = await PageAsync(kernel, ProjectReadNames.ProjectList, first);
        var inB = await PageAsync(kernel, ProjectReadNames.ProjectList, first, OtherCompany);
        Assert.Equal("FIX-1", Assert.IsType<ProjectListRow>(Assert.Single(inA.Rows)).Code);
        Assert.Equal("FIX-1", Assert.IsType<ProjectListRow>(Assert.Single(inB.Rows)).Code);

        var nextInA = await PageAsync(kernel, ProjectReadNames.ProjectList, first with { After = inA.Next });
        Assert.Equal("WEB-1", Assert.IsType<ProjectListRow>(Assert.Single(nextInA.Rows)).Code);
        await Assert.ThrowsAsync<FormatException>(() => PageAsync(kernel, ProjectReadNames.ProjectList, first with { After = inA.Next }, OtherCompany));
    }

    [Fact]
    public async Task LV77_a_cursor_whose_row_has_left_the_list_is_refused()
    {
        // [SCENARIO] LV77: project-entry.list?status=submitted&limit=1 gives E4 (newest) and a cursor after it; E4 is then
        // approved and leaves the list. The cursor is refused, not resumed somewhere else; a fresh read starts again.
        var kernel = NewKernel([NewWeb1(), .. RecordMonth()]);
        var submitted = Request(1, filters: new Dictionary<string, string> { ["status"] = "submitted" });
        var page = await PageAsync(kernel, ProjectReadNames.EntryList, submitted);
        Assert.Equal(E4.ToString("D"), Assert.IsType<ProjectEntryListRow>(Assert.Single(page.Rows)).Id);
        Assert.NotNull(page.Next);

        Given(kernel, TestContexts.Default, Approve(E4));

        await Assert.ThrowsAsync<FormatException>(() => PageAsync(kernel, ProjectReadNames.EntryList, submitted with { After = page.Next }));
        var again = await PageAsync(kernel, ProjectReadNames.EntryList, submitted);
        Assert.Equal(E3.ToString("D"), Assert.IsType<ProjectEntryListRow>(Assert.Single(again.Rows)).Id);
    }
}
