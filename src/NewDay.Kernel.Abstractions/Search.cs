namespace NewDay.Kernel;

// Global search (spec docs/specs/global-search.md, #122): the public signatures of increment A. The bodies are stubs
// that the tests compile against; the implementation replaces them.

/// <summary>What a search term is.</summary>
public enum SearchTermKind
{
    /// <summary>An identifier the reader may type whole: a number, a code, a registration number, an e-mail address.</summary>
    Code,

    /// <summary>Words: a name, a description.</summary>
    Name,
}

/// <summary>A text a record is found by.</summary>
/// <param name="Text">The text, as the state holds it.</param>
/// <param name="Kind">What the text is.</param>
/// <param name="Personal">True for a term built from a <see cref="PersonalDataAttribute"/> member: the index holds only three-rune prefixes of it.</param>
public sealed record SearchTerm(string Text, SearchTermKind Kind, bool Personal = false);

/// <summary>What a state shows as a search hit and what it is found by.</summary>
/// <param name="Title">The hit's title; shown, not searched.</param>
/// <param name="Detail">The hit's second line, or null; shown, not searched.</param>
/// <param name="Terms">The texts the record is found by.</param>
public sealed record SearchCard(string Title, string? Detail, IReadOnlyList<SearchTerm> Terms);

/// <summary>How a record matched, best first.</summary>
public enum SearchMatch
{
    /// <summary>A code term equals the search text, or the source's own exact read found the record.</summary>
    Exact,

    /// <summary>A term starts with the search text.</summary>
    Prefix,

    /// <summary>Only the text from a word start inside a term starts with the search text.</summary>
    Word,
}

/// <summary>A search source: how the records of one type are found by global search (<see cref="IModuleBuilder.Search"/>).</summary>
public sealed record SearchDefinition
{
    private SearchDefinition(string entity, string category, int version)
    {
        Entity = entity;
        Category = category;
        Version = version;
    }

    /// <summary>The record type's entity name.</summary>
    public string Entity { get; }

    /// <summary>The category of the states.</summary>
    public string Category { get; }

    /// <summary>The version of the card, at least 1; raise it when the card changes what it lists.</summary>
    public int Version { get; }

    /// <summary>True when the title is a document number: hits of one tier are in number order.</summary>
    public bool NumberTitle { get; init; }

    /// <summary>The module's own exact match for codes the index may not hold whole, or null.</summary>
    public Func<ReadScope, string, CancellationToken, Task<IReadOnlyList<StreamId>>>? Exact { get; init; }

    /// <summary>Declares a search source.</summary>
    /// <typeparam name="TState">The category's state type.</typeparam>
    /// <param name="entity">The entity of a record type registered with a record read on the same category.</param>
    /// <param name="category">The category.</param>
    /// <param name="version">The version of the card, at least 1.</param>
    /// <param name="card">The pure card of a state; null leaves the state out.</param>
    /// <exception cref="ArgumentException">The entity is malformed, the category is blank or the version is below 1.</exception>
    public static SearchDefinition For<TState>(string entity, string category, int version, Func<StreamId, TState, SearchCard?> card)
        where TState : class => throw new NotImplementedException();

    /// <summary>The card of a state, or null when the state is not searchable.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="state">Its state.</param>
    public SearchCard? CardOf(StreamId stream, object state) => throw new NotImplementedException();
}

/// <summary>A search as the core takes it.</summary>
/// <param name="Text">The search text as typed.</param>
/// <param name="Types">The entities to search, or null for every one the reader may read.</param>
/// <param name="Limit">Hits per type.</param>
public sealed record SearchRequest(string Text, IReadOnlyList<string>? Types, int Limit);

/// <summary>A record found.</summary>
/// <param name="Stream">The record's stream.</param>
/// <param name="Id">The id its record read takes.</param>
/// <param name="Title">The title.</param>
/// <param name="Detail">The second line, or null.</param>
/// <param name="Match">How it matched.</param>
public sealed record SearchHitResult(StreamId Stream, string Id, string Title, string? Detail, SearchMatch Match);

/// <summary>The records found of one type.</summary>
/// <param name="Entity">The type.</param>
/// <param name="Hits">The hits, best first.</param>
/// <param name="More">True when the type held more, or a read stopped at its bound.</param>
public sealed record SearchGroupResult(string Entity, IReadOnlyList<SearchHitResult> Hits, bool More);

/// <summary>The answer of a search.</summary>
/// <param name="Groups">The types with hits, best first.</param>
public sealed record SearchResult(IReadOnlyList<SearchGroupResult> Groups);

/// <summary>Searches the records of a company over the search sources (docs/specs/global-search.md).</summary>
public static class GlobalSearch
{
    /// <summary>The version of the layout of the search indexes' entries.</summary>
    public const int LayoutVersion = 1;

    /// <summary>The most index rows the three-character reads of one type read.</summary>
    public const int PersonalBudget = 1000;

    /// <summary>The fewest runes of a search text after folding.</summary>
    public const int MinLength = 2;

    /// <summary>The most runes of a search text after folding.</summary>
    public const int MaxLength = 100;

    /// <summary>Hits per type when the request names no limit.</summary>
    public const int DefaultLimit = 5;

    /// <summary>The most hits per type a request may ask for.</summary>
    public const int MaxLimit = 20;

    /// <summary>Runs a search.</summary>
    /// <param name="scope">The read's scope.</param>
    /// <param name="sources">The search sources.</param>
    /// <param name="records">The record reads.</param>
    /// <param name="request">The search.</param>
    /// <param name="readable">Whether the reader may read a record type.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="QueryRefusedException">The request is refused with a <see cref="SearchErrorCodes"/> code.</exception>
    public static Task<SearchResult> SearchAsync(
        ReadScope scope,
        IReadOnlyList<SearchDefinition> sources,
        IReadOnlyList<RecordReadDefinition> records,
        SearchRequest request,
        Func<string, bool> readable,
        CancellationToken cancellationToken = default) => throw new NotImplementedException();
}

/// <summary>The codes a search is refused with.</summary>
public static class SearchErrorCodes
{
    /// <summary>The search text has fewer than <see cref="GlobalSearch.MinLength"/> runes.</summary>
    [Text("en", "The search text is too short.")]
    [Text("et", "Otsingutekst on liiga lühike.")]
    public const string QueryTooShort = "search.query-too-short";

    /// <summary>The search text has more than <see cref="GlobalSearch.MaxLength"/> runes.</summary>
    [Text("en", "The search text is too long.")]
    [Text("et", "Otsingutekst on liiga pikk.")]
    public const string QueryTooLong = "search.query-too-long";

    /// <summary>A named type is not a searchable type the reader may read.</summary>
    [Text("en", "There is no such searchable record type.")]
    [Text("et", "Sellist otsitavat kirjeliiki pole.")]
    public const string UnknownType = "search.unknown-type";
}
