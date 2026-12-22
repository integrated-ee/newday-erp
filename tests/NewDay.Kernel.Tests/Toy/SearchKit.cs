using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests.Toy;

/// <summary>
/// Runs global search (docs/specs/global-search.md) over a kernel of either kind, as the read route does: the catalog's
/// sources and record reads, a scope of the company, and the readability predicate a test injects (decision 7).
/// </summary>
public sealed class SearchBooks(ModuleCatalog catalog, IStateStore states, ICommittedReads committed, IReadModelStore readModels, IExplainService explain)
{
    public static readonly string[] Partitions = ["codes", "starts", "words"];

    public ModuleCatalog Catalog => catalog;

    public IStateStore States => states;

    public static SearchBooks Of(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return new SearchBooks(kernel.Catalog, kernel, kernel, kernel, kernel.Explainer());
    }

    public static SearchBooks Of(PostgresKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return new SearchBooks(kernel.Catalog, kernel, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel));
    }

    /// <summary>The same books, their states read through <paramref name="store"/> (a counting store).</summary>
    public SearchBooks Through(IStateStore store) => new(catalog, store, committed, readModels, explain);

    public ReadScope Scope(CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? TestContexts.Default.Company, states, readModels, explain) { Committed = committed };

    public Task<SearchResult> SearchAsync(
        string q, string? types = null, int limit = GlobalSearch.DefaultLimit, Func<string, bool>? readable = null, CompanyId? company = null) =>
        GlobalSearch.SearchAsync(
            Scope(company), catalog.Searches, catalog.RecordReads, new SearchRequest(q, types?.Split(','), limit), readable ?? (_ => true), TestContext.Current.CancellationToken);

    /// <summary>The answer as <see cref="SearchLines.Of(SearchResult)"/> writes it.</summary>
    public async Task<string> FindAsync(
        string q, string? types = null, int limit = GlobalSearch.DefaultLimit, Func<string, bool>? readable = null, CompanyId? company = null) =>
        SearchLines.Of(await SearchAsync(q, types, limit, readable, company));

    /// <summary>The error a search is refused with.</summary>
    public async Task<TypedError> RefusedAsync(string q, string? types = null, int limit = GlobalSearch.DefaultLimit, Func<string, bool>? readable = null) =>
        (await Assert.ThrowsAsync<QueryRefusedException>(() => SearchAsync(q, types, limit, readable))).Error;

    /// <summary>Every entry of <c>search.{entity}</c> in the three partitions of the company, as (stream, <c>partition:key</c>).</summary>
    public async Task<IReadOnlyList<(StreamId Stream, string Entry)>> EntriesAsync(string entity, CompanyId? company = null)
    {
        var found = new List<(StreamId, string)>();
        foreach (var partition in Partitions)
        {
            ListIndexCursor? after = null;
            while (true)
            {
                var read = new ListIndexRead("search." + entity, $"{(company ?? TestContexts.Default.Company).Value:D}|{partition}", 200) { After = after };
                var rows = await states.ListIndexAsync(TestContexts.Default.Tenant, read, TestContext.Current.CancellationToken);
                found.AddRange(rows.Select(r => (r.Row.Stream, partition + ":" + r.SortKey)));
                if (rows.Count < 200)
                {
                    break;
                }

                after = rows[^1].Cursor;
            }
        }

        return found;
    }

    /// <summary>The entries of one state, sorted.</summary>
    public async Task<string[]> EntriesOfAsync(string entity, StreamId stream, CompanyId? company = null) =>
        [.. (await EntriesAsync(entity, company)).Where(e => e.Stream == stream).Select(e => e.Entry).Order(StringComparer.Ordinal)];
}

/// <summary>Search answers as text, for exact assertions.</summary>
public static class SearchLines
{
    /// <summary>One line per group: <c>entity: Title (match), Title (match) +more</c>; the empty text for no groups.</summary>
    public static string Of(SearchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return string.Join('\n', result.Groups.Select(g =>
            $"{g.Entity}: {string.Join(", ", g.Hits.Select(h => $"{h.Title} ({Match(h.Match)})"))}{(g.More ? " +more" : "")}"));
    }

    /// <summary>One group with ids and details: what the oracle must equal.</summary>
    public static string Full(SearchGroupResult group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return Line(group.Entity, group.Hits.Select(h => (h.Id, h.Title, h.Detail, h.Match)), group.More);
    }

    internal static string Line(string entity, IEnumerable<(string Id, string Title, string? Detail, SearchMatch Match)> hits, bool more) =>
        $"{entity}: {string.Join("; ", hits.Select(h => $"{h.Id}|{h.Title}|{h.Detail}|{Match(h.Match)}"))}{(more ? " +more" : "")}";

    private static string Match(SearchMatch match) => match switch
    {
        SearchMatch.Exact => "exact",
        SearchMatch.Prefix => "prefix",
        SearchMatch.Word => "word",
        _ => throw new ArgumentOutOfRangeException(nameof(match)),
    };
}

/// <summary>A record as the oracle sees it: the spec's card written by the test, not the module's.</summary>
/// <param name="ExactKey">The source's own exact match of a search text, or null for none.</param>
public sealed record OracleRecord(string Entity, string Id, string Title, string? Detail, IReadOnlyList<SearchTerm> Terms, Func<string, bool>? ExactKey = null);

/// <summary>
/// The brute-force answer (GS23): every record's terms matched in memory with the test's own matcher, ranked by tier, title
/// and id. Only <see cref="ListKeys.SearchFold"/>, the fold the spec names, is shared with the product.
/// </summary>
public static class SearchOracle
{
    public static SearchMatch? Match(OracleRecord record, string q)
    {
        ArgumentNullException.ThrowIfNull(record);
        var needle = ListKeys.SearchFold(q).Trim();
        SearchMatch? best = record.ExactKey?.Invoke(q) == true ? SearchMatch.Exact : null;
        foreach (var term in record.Terms)
        {
            var text = ListKeys.SearchFold(term.Text);
            SearchMatch? match =
                term.Kind == SearchTermKind.Code && text == needle ? SearchMatch.Exact
                : text.StartsWith(needle, StringComparison.Ordinal) ? SearchMatch.Prefix
                : WordTails(text).Any(t => t.StartsWith(needle, StringComparison.Ordinal)) ? SearchMatch.Word
                : null;
            if (match is { } m && (best is null || m < best))
            {
                best = m;
            }
        }

        return best;
    }

    /// <summary>The whole answer over the records, as groups in <see cref="SearchLines.Full"/>'s form, in their order.</summary>
    public static string[] Groups(IEnumerable<OracleRecord> records, string q, int limit, IComparer<string> titles) =>
    [
        .. records
            .Select(r => (Record: r, Match: Match(r, q)))
            .Where(r => r.Match is not null)
            .GroupBy(r => r.Record.Entity, StringComparer.Ordinal)
            .Select(g => (Entity: g.Key, Best: g.Min(r => r.Match!.Value), Ranked: g
                .OrderBy(r => r.Match!.Value)
                .ThenBy(r => r.Record.Title, titles)
                .ThenBy(r => r.Record.Id, StringComparer.Ordinal)
                .ToArray()))
            .OrderBy(g => g.Best)
            .ThenBy(g => g.Entity, StringComparer.Ordinal)
            .Select(g => SearchLines.Line(
                g.Entity, g.Ranked.Take(limit).Select(r => (r.Record.Id, r.Record.Title, r.Record.Detail, r.Match!.Value)), g.Ranked.Length > limit)),
    ];

    /// <summary>The text from each word start: a letter or digit that follows neither.</summary>
    private static IEnumerable<string> WordTails(string text)
    {
        for (var i = 1; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]) && !char.IsLetterOrDigit(text[i - 1]))
            {
                yield return text[i..];
            }
        }
    }

    /// <summary>
    /// The groups of the later words of a search text that a search may read (erratum 1): the first three runes from each
    /// word start after the first character, each group once, the first <see cref="GlobalSearch.WordGroups"/> of them.
    /// </summary>
    public static string[] LaterGroups(string q) =>
        [.. WordTails(ListKeys.SearchFold(q).Trim()).Select(t => Runes(t, 3)).Distinct(StringComparer.Ordinal).Take(GlobalSearch.WordGroups)];

    /// <summary>The first <paramref name="count"/> runes of a text.</summary>
    public static string Runes(string text, int count) => string.Concat(text.EnumerateRunes().Take(count).Select(r => r.ToString()));

    /// <summary>
    /// The entries the spec's index layout gives a card, as <c>partition:key</c>, sorted (Model, <i>The index</i>): whole
    /// texts of open terms, three runes of personal ones, word starts after the first.
    /// </summary>
    public static string[] Entries(IEnumerable<SearchTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);
        var entries = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            var text = ListKeys.SearchFold(term.Text);
            string Key(string whole) => term.Personal ? Runes(whole, 3) : whole;
            if (term is { Kind: SearchTermKind.Code, Personal: false })
            {
                entries.Add("codes:" + text);
            }

            entries.Add("starts:" + Key(text));
            entries.UnionWith(WordTails(text).Select(t => "words:" + Key(t)));
        }

        return [.. entries];
    }
}
