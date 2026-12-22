namespace NewDay.Kernel;

// Global search (spec docs/specs/global-search.md, #122): what a module declares (SearchDefinition, SearchCard) and the
// search itself (GlobalSearch). The layout of the kernel's search.* list indexes and the matching are in SearchIndex.cs.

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
    /// <summary>
    /// The highest version of a source: the index's version is <see cref="GlobalSearch.LayoutVersion"/> × 1000 + the source's,
    /// so a higher one would equal a version of the next layout.
    /// </summary>
    public const int MaxVersion = 999;

    private readonly Func<StreamId, object, SearchCard?> _card;

    private SearchDefinition(string entity, string category, int version, Type stateType, Func<StreamId, object, SearchCard?> card)
    {
        Entity = entity;
        Category = category;
        Version = version;
        StateType = stateType;
        _card = card;
    }

    /// <summary>The record type's entity name.</summary>
    public string Entity { get; }

    /// <summary>The category of the states.</summary>
    public string Category { get; }

    /// <summary>The version of the card, 1 to <see cref="MaxVersion"/>; raise it when the card changes what it lists.</summary>
    public int Version { get; }

    /// <summary>True when the title is a document number: hits of one tier are in number order.</summary>
    public bool NumberTitle { get; init; }

    /// <summary>
    /// Whether the card may return personal terms (<see cref="SearchTerm.Personal"/>). Only a declared type gets the
    /// three-character read; a card that returns a personal term without the declaration is a fault of the source.
    /// </summary>
    public bool PersonalTerms { get; init; }

    /// <summary>The module's own exact match for codes the index may not hold whole, or null.</summary>
    public Func<ReadScope, string, CancellationToken, Task<IReadOnlyList<StreamId>>>? Exact { get; init; }

    /// <summary>The state type the card reads; the catalog checks it against the category's.</summary>
    internal Type StateType { get; }

    /// <summary>Declares a search source.</summary>
    /// <typeparam name="TState">The category's state type.</typeparam>
    /// <param name="entity">The entity of a record type registered with a record read on the same category.</param>
    /// <param name="category">The category.</param>
    /// <param name="version">The version of the card, 1 to <see cref="MaxVersion"/>.</param>
    /// <param name="card">The pure card of a state; null leaves the state out.</param>
    /// <exception cref="ArgumentException">The entity is malformed, the category is blank or the version is not 1 to <see cref="MaxVersion"/>.</exception>
    public static SearchDefinition For<TState>(string entity, string category, int version, Func<StreamId, TState, SearchCard?> card)
        where TState : class
    {
        ReadNames.CheckEntity(entity, nameof(entity));
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version, MaxVersion);
        ArgumentNullException.ThrowIfNull(card);
        return new SearchDefinition(entity, category, version, typeof(TState), (stream, state) => state is TState typed ? card(stream, typed) : null);
    }

    /// <summary>
    /// The card of a state, or null when the state is not searchable: the module's card says so, or its title reads
    /// <see cref="ErasedPersonalData.Placeholder"/> (an erased party lists nowhere). A personal term that reads the
    /// placeholder, and a term without text, is left out (docs/specs/global-search.md decision 10).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="state">Its state.</param>
    public SearchCard? CardOf(StreamId stream, object state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_card(stream, state) is not { } card || card.Title == ErasedPersonalData.Placeholder)
        {
            return null;
        }

        return card.Terms.All(IsSearched) ? card : card with { Terms = [.. card.Terms.Where(IsSearched)] };

        static bool IsSearched(SearchTerm term) =>
            !string.IsNullOrWhiteSpace(term.Text) && !(term.Personal && term.Text == ErasedPersonalData.Placeholder);
    }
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
/// <param name="Hits">The hits, best first; none when the type's read stopped before it found one.</param>
/// <param name="More">
/// True when the type held more than the hits, or its read stopped at its bound. With no hits it says only that: the record
/// may exist. A longer text alone does not find it, because only the first three characters of a personal term are looked up;
/// another word of the name, the record's whole number, a legal person's whole registration or VAT number, or the type's
/// list can.
/// </param>
public sealed record SearchGroupResult(string Entity, IReadOnlyList<SearchHitResult> Hits, bool More);

/// <summary>The answer of a search.</summary>
/// <param name="Groups">The types with hits, best first, then the types whose read stopped without one, by entity. A type read to its end without a match is not here.</param>
public sealed record SearchResult(IReadOnlyList<SearchGroupResult> Groups);

/// <summary>
/// Searches the records of a company over the search sources (docs/specs/global-search.md): bounded prefix reads of the
/// kernel's <c>search.{entity}</c> list indexes, every row matched in memory against the card of its opened state, the
/// same code over both kernels.
/// </summary>
public static class GlobalSearch
{
    /// <summary>The version of the layout of the search indexes' entries.</summary>
    public const int LayoutVersion = 1;

    /// <summary>The most index rows one type reads of the group of the search text's first three characters.</summary>
    public const int PersonalBudget = 1000;

    /// <summary>
    /// The most index rows one type reads of the group of each later word of the search text, besides
    /// <see cref="PersonalBudget"/> and only when that ran out.
    /// </summary>
    public const int WordBudget = 500;

    /// <summary>The most different groups of later words one type reads.</summary>
    public const int WordGroups = 4;

    /// <summary>The fewest runes of a search text after folding.</summary>
    public const int MinLength = 2;

    /// <summary>The most runes of a search text after folding.</summary>
    public const int MaxLength = 100;

    /// <summary>Hits per type when the request names no limit.</summary>
    public const int DefaultLimit = 5;

    /// <summary>The most hits per type a request may ask for.</summary>
    public const int MaxLimit = 20;

    /// <summary>
    /// The rows of one page of a three-character read. The group is read in two partitions in turn, a page each, so a small
    /// one is read to its end although the other uses the rest of <see cref="PersonalBudget"/>.
    /// </summary>
    private const int PersonalPage = 250;

    /// <summary>Runs a search.</summary>
    /// <param name="scope">The read's scope.</param>
    /// <param name="sources">The search sources.</param>
    /// <param name="records">The record reads.</param>
    /// <param name="request">The search.</param>
    /// <param name="readable">Whether the reader may read a record type.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="QueryRefusedException">The request is refused with a <see cref="SearchErrorCodes"/> code.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The request's limit is not 1 to <see cref="MaxLimit"/>.</exception>
    public static async Task<SearchResult> SearchAsync(
        ReadScope scope,
        IReadOnlyList<SearchDefinition> sources,
        IReadOnlyList<RecordReadDefinition> records,
        SearchRequest request,
        Func<string, bool> readable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readable);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.Limit, MaxLimit);
        var q = QueryText(request.Text);

        // Only what the reader may read exists for the search: a type left out here is refused by name as an unknown one
        // and leaves no trace in the answer (decision 7).
        var allowed = sources.Where(s => readable(s.Entity)).ToArray();
        var searched = request.Types is null ? allowed : Named(request.Types, allowed);
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        var groups = new List<SearchGroupResult>();
        foreach (var source in searched)
        {
            var record = records.FirstOrDefault(r => string.Equals(r.Entity, source.Entity, StringComparison.Ordinal))
                ?? throw new ArgumentException($"The search source '{source.Entity}' has no record read.", nameof(records));
            var read = new TypeSearch(scope, source, request.Text, q, request.Limit);
            await read.RunAsync(cancellationToken).ConfigureAwait(false);

            // A type read to the end without a match is left out. One whose read stopped is there although it has no hit:
            // "nothing found" would be a claim the search cannot make.
            if (read.Matches.Count > 0 || read.Stopped)
            {
                groups.Add(Ranked(source, record, read, request.Limit, collation));
            }
        }

        return new SearchResult([.. groups
            .OrderBy(g => g.Hits.Count == 0)
            .ThenBy(g => g.Hits.Count == 0 ? default : g.Hits[0].Match)
            .ThenBy(g => g.Entity, StringComparer.Ordinal)]);
    }

    /// <summary>The search text as the terms are compared with (<see cref="ListKeys.SearchText"/>), its length checked in runes.</summary>
    private static string QueryText(string? text)
    {
        var q = ListKeys.SearchText(text);
        var length = q.EnumerateRunes().Count();
        return length < MinLength
            ? throw new QueryRefusedException(new TypedError(
                SearchErrorCodes.QueryTooShort,
                $"Give a search text of at least {MinLength} characters.",
                "q",
                "search-text-length"))
            : length > MaxLength
            ? throw new QueryRefusedException(new TypedError(
                SearchErrorCodes.QueryTooLong,
                $"Give a search text of at most {MaxLength} characters.",
                "q",
                "search-text-length"))
            : q;
    }

    /// <summary>
    /// The sources named, each once. The refusal of a name that is none of <paramref name="allowed"/> does not repeat it and
    /// lists only what the reader may search, so a type the reader may not read reads exactly as one that does not exist.
    /// </summary>
    private static SearchDefinition[] Named(IReadOnlyList<string> types, SearchDefinition[] allowed)
    {
        var names = types.ToHashSet(StringComparer.Ordinal);
        if (names.Any(n => !allowed.Any(s => string.Equals(s.Entity, n, StringComparison.Ordinal))))
        {
            var list = allowed.Length == 0 ? "none" : string.Join(", ", allowed.Select(s => s.Entity).Order(StringComparer.Ordinal));
            throw new QueryRefusedException(new TypedError(
                SearchErrorCodes.UnknownType,
                $"types names a record type you cannot search. The types you can search: {list}.",
                "types",
                "search-type-exists"));
        }

        return [.. allowed.Where(s => names.Contains(s.Entity))];
    }

    /// <summary>The best matches of a type: by tier, then title (number order or the company's collation), then record id.</summary>
    private static SearchGroupResult Ranked(SearchDefinition source, RecordReadDefinition record, TypeSearch read, int limit, TextCollation collation)
    {
        var hits = read.Matches
            .Select(m => (
                Hit: new SearchHitResult(m.Key, RecordLink.Of(m.Key, [record])!.Id, m.Value.Card.Title, m.Value.Card.Detail, m.Value.Match),
                Order: source.NumberTitle ? ListKeys.Number(m.Value.Card.Title) : ListKeys.Text(m.Value.Card.Title, collation)))
            .OrderBy(h => h.Hit.Match)
            .ThenBy(h => h.Order, ListIndexOrder.Comparer)
            .ThenBy(h => h.Hit.Id, StringComparer.Ordinal)
            .Take(limit)
            .Select(h => h.Hit)
            .ToArray();
        return new SearchGroupResult(source.Entity, hits, read.Matches.Count > limit || read.Stopped);
    }

    /// <summary>The bounded reads of one type (docs/specs/global-search.md, <i>Reading one type</i>) and the matches they found.</summary>
    private sealed class TypeSearch(ReadScope scope, SearchDefinition source, string text, string q, int limit)
    {
        private readonly string _index = SearchIndex.Name(source.Entity);
        private readonly string _company = ListKeys.Company(scope.Company);
        private readonly HashSet<StreamId> _seen = [];
        private HashSet<StreamId> _exact = [];

        /// <summary>The matching records, each with its card as read now.</summary>
        public Dictionary<StreamId, (SearchCard Card, SearchMatch Match)> Matches { get; } = [];

        /// <summary>
        /// True when a read stopped at its bound. A read that took exactly its bound cannot know whether its keys ended there,
        /// so it counts as stopped: <c>more</c> may then promise a record there is not, never hide one. For a type with personal
        /// terms: none of its groups was finished.
        /// </summary>
        public bool Stopped { get; private set; }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            await ReadExactAsync(cancellationToken).ConfigureAwait(false);

            // The order of the partitions is the order of the tiers, so an exact code is found before any prefix.
            var ends = new List<PrefixEnd>();
            foreach (var partition in SearchIndex.Partitions)
            {
                ends.Add(await ReadPrefixAsync(partition, cancellationToken).ConfigureAwait(false));
            }

            // The groups hold every key of the prefix reads, so one group that is finished missed nothing.
            var stopped = source.PersonalTerms
                ? !await ReadGroupsAsync(ends.TrueForAll(e => e == PrefixEnd.Ended), cancellationToken).ConfigureAwait(false)
                : ends.Contains(PrefixEnd.Bound);

            Stopped |= stopped;
        }

        /// <summary>The records the module's own exact match names, of this type and company only, at most one more than asked for.</summary>
        private async Task ReadExactAsync(CancellationToken cancellationToken)
        {
            if (source.Exact is null)
            {
                return;
            }

            var found = await source.Exact(scope, text, cancellationToken).ConfigureAwait(false);
            var own = found
                .Where(s => s.Category == source.Category && s.Key.StartsWith(scope.CompanyPrefix, StringComparison.Ordinal))
                .Distinct()
                .ToArray();
            _exact = [.. own];
            foreach (var stream in own.Take(limit + 1))
            {
                if (await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is { } row)
                {
                    Add(row);
                }
            }

            Stopped = own.Length > limit + 1;
        }

        /// <summary>How the read of a partition by the whole search text ended.</summary>
        private enum PrefixEnd
        {
            /// <summary>Its keys ended: every match under it was seen.</summary>
            Ended,

            /// <summary>More records match than asked for: the answer says so without the rest.</summary>
            Enough,

            /// <summary>Its bound was reached first.</summary>
            Bound,
        }

        /// <summary>Reads a partition by the whole search text until its keys end, enough records match or its bound is reached.</summary>
        private async Task<PrefixEnd> ReadPrefixAsync(string partition, CancellationToken cancellationToken)
        {
            var left = 4 * (limit + 1);
            ListIndexCursor? after = null;
            while (left > 0)
            {
                if (Matches.Count > limit)
                {
                    return PrefixEnd.Enough;
                }

                var take = Math.Min(limit + 1, left);
                var page = await PageAsync(partition, ListKeys.Cut(q), after, take, cancellationToken).ConfigureAwait(false);
                if (page.Count < take)
                {
                    return PrefixEnd.Ended;
                }

                after = page[^1].Cursor;
                left -= take;
            }

            return PrefixEnd.Bound;
        }

        /// <summary>
        /// Reads the three-character groups the matches are in; true when one of them was finished, so no match was missed. A
        /// term that matches holds the whole search text from its start or from a word start, so it is in the group of the
        /// text; and it holds each later word of the text at a word start too, so it is also in the group of each of those in
        /// <c>|words</c>. The later ones are read only when the first ran out of rows, each with its own rows: a rare second
        /// word finds a name whose first word is in thousands (docs/specs/global-search.md erratum 1).
        /// </summary>
        /// <param name="prefixesEnded">Whether the reads by the whole search text saw every key under it.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        private async Task<bool> ReadGroupsAsync(bool prefixesEnded, CancellationToken cancellationToken)
        {
            if (await ReadGroupAsync(SearchIndex.Group(q), [SearchIndex.Starts, SearchIndex.Words], PersonalBudget, prefixesEnded, cancellationToken).ConfigureAwait(false))
            {
                return true;
            }

            foreach (var group in SearchIndex.LaterWordGroups(q).Take(WordGroups))
            {
                if (await ReadGroupAsync(group, [SearchIndex.Words], WordBudget, prefixesEnded, cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Reads the entries of a group in the given partitions, a page of each in turn, until the group is finished or
        /// <paramref name="budget"/> rows are read; true when it is finished. A partition is finished when its keys ended. When the
        /// reads by the whole text saw every open term, only the personal ones are left, and their key is the group itself, which
        /// comes before every longer key: then a page that ends on a longer key finishes the partition too (erratum 9). A
        /// group of one or two characters holds longer personal keys, so only the end of its keys finishes it.
        /// </summary>
        private async Task<bool> ReadGroupAsync(string group, string[] partitions, int budget, bool prefixesEnded, CancellationToken cancellationToken)
        {
            var personalFirst = prefixesEnded && SearchIndex.IsWholeGroup(group);
            var reads = new Queue<(string Partition, ListIndexCursor? After)>(partitions.Select(p => (p, (ListIndexCursor?)null)));
            var left = budget;
            while (left > 0 && reads.TryDequeue(out var read))
            {
                var take = Math.Min(PersonalPage, left);
                var page = await PageAsync(read.Partition, group, read.After, take, cancellationToken).ConfigureAwait(false);
                left -= page.Count;
                if (page.Count == take && !(personalFirst && page[^1].SortKey != group))
                {
                    reads.Enqueue((read.Partition, page[^1].Cursor));
                }
            }

            return reads.Count == 0;
        }

        private async Task<IReadOnlyList<ListIndexRow>> PageAsync(string partition, string prefix, ListIndexCursor? after, int take, CancellationToken cancellationToken)
        {
            var read = new ListIndexRead(_index, SearchIndex.Partition(_company, partition), take) { After = after, Prefix = prefix };
            var page = await scope.State.ListIndexAsync(scope.Tenant, read, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                Add(row.Row);
            }

            return page;
        }

        /// <summary>Keeps a record when the card of its state matches; a record is under several keys and is matched once.</summary>
        private void Add(StateRow row)
        {
            if (_seen.Add(row.Stream) && source.CardOf(row.Stream, row.State) is { } card
                && (_exact.Contains(row.Stream) ? SearchMatch.Exact : SearchIndex.Match(card, q)) is { } match)
            {
                Matches[row.Stream] = (card, match);
            }
        }
    }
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
