namespace NewDay.Kernel.Tests;

/// <summary>A row with a reference filter (a picker over the toy customer lookup) and an option filter (FP1).</summary>
public sealed record ToyPickRow(
    [Hidden] string Id,
    [Label("en", "Number"), Searchable, Sortable(SortOrder.Ascending)] string Number,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = "toy-customer")] string CustomerId,
    [Label("en", "Status"), Filter, Option("open", "en", "Open"), Option("closed", "en", "Closed")] string Status);

/// <summary>A reference filter whose lookup is blank (FP2).</summary>
public sealed record BlankLookupRow([Hidden] string Id, [Label("en", "Customer"), Filter(Lookup = " ")] string CustomerId);

/// <summary>A reference filter whose lookup is not an entity name (FP2).</summary>
public sealed record MalformedLookupRow([Hidden] string Id, [Label("en", "Customer"), Filter(Lookup = "Toy Customer")] string CustomerId);

/// <summary>A filter that is both a select (options) and a picker (a lookup) (FP2).</summary>
public sealed record OptionAndLookupRow(
    [Hidden] string Id,
    [Label("en", "Status"), Filter(Lookup = "toy-status"), Option("open", "en", "Open"), Option("closed", "en", "Closed")] string Status);

/// <summary>
/// docs/specs/filter-pickers.md FP1, FP2 (#367) in the kernel's read surface: <c>[Filter(Lookup = …)]</c> declares that a
/// filter's values are ids of a lookup's options, so the list's filter bar can show it as a picker; the filter itself is
/// unchanged.
/// </summary>
public sealed class FilterPickersQueryContractTests
{
    private static readonly Func<ReadScope, QueryRequest, CancellationToken, Task<QueryPage>> NoRows =
        (_, _, _) => Task.FromResult(new QueryPage([], null));

    [Fact]
    public void FP1_a_filter_with_a_lookup_is_a_filter_as_before_and_names_its_lookup()
    {
        // [SCENARIO] FP1: the reference filter stays an equality filter (same name, same REST parameter); only the
        // reference filter is in FilterLookups, the option filter is not.
        var query = QueryDefinition.For<ToyPickRow>("toy.pick-list", "toy-pick", NoRows);

        Assert.Equal(["customerId", "status"], query.Filters);
        Assert.Equal(new Dictionary<string, string> { ["customerId"] = "toy-customer" }, query.FilterLookups);
    }

    [Fact]
    public void FP1_a_query_without_reference_filters_has_no_filter_lookups()
    {
        var query = QueryDefinition.For<ToyFlagRow>("toy.flag-list", "toy-flag", NoRows);

        Assert.Empty(query.FilterLookups);
    }

    [Fact]
    public void FP2_a_blank_lookup_is_refused_naming_the_query_and_the_member()
    {
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<BlankLookupRow>("toy.blank-lookup", "toy-blank", NoRows));

        Assert.Contains("toy.blank-lookup", e.Message, StringComparison.Ordinal);
        Assert.Contains("customerId", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FP2_a_lookup_that_is_not_an_entity_name_is_refused_naming_the_query_and_the_member()
    {
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<MalformedLookupRow>("toy.malformed-lookup", "toy-malformed", NoRows));

        Assert.Contains("toy.malformed-lookup", e.Message, StringComparison.Ordinal);
        Assert.Contains("customerId", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FP2_a_filter_cannot_be_both_a_select_and_a_picker()
    {
        // [SCENARIO] FP2: options make a select; a lookup makes a picker; a member with both would show two controls for
        // one parameter.
        var e = Assert.Throws<ArgumentException>(() => QueryDefinition.For<OptionAndLookupRow>("toy.option-lookup", "toy-option", NoRows));

        Assert.Contains("toy.option-lookup", e.Message, StringComparison.Ordinal);
        Assert.Contains("status", e.Message, StringComparison.Ordinal);
    }
}
