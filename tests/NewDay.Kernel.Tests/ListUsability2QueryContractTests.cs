namespace NewDay.Kernel.Tests;

/// <summary>A row with a yes/no filter, search on optional text and a timestamp sort (docs/specs/list-usability-2.md LV4).</summary>
public sealed record ToyFlagRow(
    [Hidden] string Id,
    [Label("en", "Name"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Email"), Searchable] string? Email,
    [Label("en", "Received"), Sortable] DateTimeOffset ReceivedAt,
    [Label("en", "Blocked"), Filter] bool Blocked);

/// <summary>
/// docs/specs/list-usability-2.md LV4 (#364) in the kernel's read surface: a yes/no equality filter, search on an
/// optional text member and a sort on a timestamp are part of the query contract (LU3's refusals stand).
/// </summary>
public sealed class ListUsability2QueryContractTests
{
    private static readonly Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> NoRows =
        (_, _, _) => Task.FromResult(new QueryPage([], null));

    [Fact]
    public void LV4_a_yes_no_filter_search_on_optional_text_and_a_timestamp_sort_build()
    {
        // [SCENARIO] LV4: account.list blocked, contact.list email and inbox.items receivedAt need these three.
        var query = QueryDefinition.For<ToyFlagRow>("toy.flag-list", "toy-flag", NoRows);

        Assert.Equal(["name", "email"], query.Searchable);
        Assert.Equal(["name", "receivedAt"], query.Sortable);
        Assert.Equal(["blocked"], query.Filters);
        Assert.Equal(new QuerySort("name", Descending: false), query.DefaultSort);
        Assert.Empty(query.Ranges);
    }
}
