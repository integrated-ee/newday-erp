namespace NewDay.Kernel.Tests;

/// <summary>A document list row that declares search, sort and a date range (docs/specs/slice-4/list-usability.md LU1).</summary>
public sealed record ToyDocumentRow(
    [Hidden] string Id,
    [Label("en", "Number"), Searchable, Sortable] string Number,
    [Hidden, Filter] string PartyId,
    [Label("en", "Party"), Searchable, Sortable] string PartyName,
    [Label("en", "Posting date"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Due date"), Sortable, RangeFilter] DateOnly DueDate,
    [Label("en", "Total"), Money] decimal Total,
    [Label("en", "Status"), Filter, Option("posted", "en", "Posted"), Option("credited", "en", "Credited")] string Status);

/// <summary>A row with neither search, sort nor ranges: today's lists.</summary>
public sealed record ToyPlainRow([Hidden] string Id, [Label("en", "Name")] string Name, [Filter] string OwnerId);

/// <summary>Two members both claim to be the default order (LU3).</summary>
public sealed record TwoDefaultsRow([Hidden] string Id, [Sortable(SortOrder.Ascending)] string Name, [Sortable(SortOrder.Descending)] DateOnly Date);

/// <summary>A range filter on text (LU3): a range needs a date.</summary>
public sealed record TextRangeRow([Hidden] string Id, [RangeFilter] string Name);

/// <summary>Search on an amount (LU3): search needs text.</summary>
public sealed record AmountSearchRow([Hidden] string Id, [Searchable] decimal Total);

/// <summary>
/// docs/specs/slice-4/list-usability.md section 1 (#245) in the kernel's read surface: the <c>sort</c> parameter
/// (LU2), what a query declares on its row type (LU1) and the row types it refuses (LU3).
/// </summary>
public sealed class ListUsabilityQueryContractTests
{
    private static readonly Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> NoRows =
        (_, _, _) => Task.FromResult(new QueryPage([], null));

    // ---- LU2: the sort parameter --------------------------------------------------------------------------

    [Theory]
    [InlineData("name", "name", false)]
    [InlineData("-postingDate", "postingDate", true)]
    [InlineData("customerName", "customerName", false)]
    public void LU2_sort_reads_a_field_with_an_optional_minus_for_descending(string text, string field, bool descending)
    {
        var sort = QuerySort.Parse(text);

        Assert.Equal(new QuerySort(field, descending), sort);
        Assert.Equal(text, sort.ToParameter());
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("--x")]
    [InlineData(" name")]
    [InlineData("name ")]
    [InlineData("name,id")]
    [InlineData("+name")]
    [InlineData("na me")]
    public void LU2_anything_else_is_a_format_error(string text)
    {
        Assert.Throws<FormatException>(() => QuerySort.Parse(text));
    }

    // ---- LU1: what a query declares --------------------------------------------------------------------------

    [Fact]
    public void LU1_a_query_exposes_its_searchable_sortable_and_range_members_in_declaration_order_and_its_default_order()
    {
        // [SCENARIO] LU1: the generated metadata and the REST checks read these; a member marked twice or in another
        // order would move the columns the search box and the headers offer.
        var query = QueryDefinition.For<ToyDocumentRow>("toy.document-list", "toy-document", NoRows);

        Assert.Equal(["number", "partyName"], query.Searchable);
        Assert.Equal(["number", "partyName", "postingDate", "dueDate"], query.Sortable);
        Assert.Equal(["postingDate", "dueDate"], query.Ranges);
        Assert.Equal(new QuerySort("postingDate", Descending: true), query.DefaultSort);
        Assert.Equal(["partyId", "status"], query.Filters);
    }

    [Fact]
    public void LU1_a_query_without_the_attributes_has_no_search_sort_ranges_or_default()
    {
        var query = QueryDefinition.For<ToyPlainRow>("toy.plain-list", "toy-plain", NoRows);

        Assert.Empty(query.Searchable);
        Assert.Empty(query.Sortable);
        Assert.Empty(query.Ranges);
        Assert.Null(query.DefaultSort);
    }

    // ---- LU3: refused row types ---------------------------------------------------------------------------------

    [Fact]
    public void LU3_two_default_orders_are_refused_naming_the_query_and_a_member()
    {
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<TwoDefaultsRow>("toy.two-defaults", "toy-two", NoRows));

        Assert.Contains("toy.two-defaults", e.Message, StringComparison.Ordinal);
        Assert.Contains("date", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LU3_a_range_filter_on_text_is_refused()
    {
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<TextRangeRow>("toy.text-range", "toy-text", NoRows));

        Assert.Contains("toy.text-range", e.Message, StringComparison.Ordinal);
        Assert.Contains("name", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LU3_search_on_a_non_text_member_is_refused()
    {
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<AmountSearchRow>("toy.amount-search", "toy-amount", NoRows));

        Assert.Contains("toy.amount-search", e.Message, StringComparison.Ordinal);
        Assert.Contains("total", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LU1_a_request_without_the_new_members_searches_nothing_and_uses_the_default_order()
    {
        // The positional request of #271 stays valid: no search, no sort, no ranges.
        var request = new QueryRequest(new Dictionary<string, string>(), null, 10);

        Assert.Null(request.Search);
        Assert.Null(request.Sort);
        Assert.Empty(request.Ranges);
    }
}
