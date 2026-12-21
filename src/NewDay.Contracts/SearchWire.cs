using NewDay.Kernel;

namespace NewDay.Contracts;

// Global search (spec docs/specs/global-search.md, #122): the public signatures of increment A. The route, the MCP tool
// and the seam's registration are the implementation's.

/// <summary>Decides which record types a caller may search (spec global-search decision 7). A host may replace it.</summary>
public interface ISearchTypeAccess
{
    /// <summary>True when <paramref name="caller"/> may read records of type <paramref name="entity"/>.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="entity">The record type.</param>
    bool MaySearch(Caller caller, string entity);
}

/// <summary>The shipped seam: every member of a company may search every type, as for the record read today.</summary>
public sealed class AllSearchTypesReadable : ISearchTypeAccess
{
    /// <inheritdoc/>
    public bool MaySearch(Caller caller, string entity) => throw new NotImplementedException();
}

/// <summary>The parameters of <c>GET /search</c> and of the MCP tool <c>search</c>.</summary>
/// <param name="Q">The search text, 2 to 100 characters.</param>
/// <param name="Types">Record types separated by commas; absent: every searchable type the reader may read.</param>
/// <param name="Limit">Hits per type, 1 to 20; 5 when absent.</param>
public sealed record SearchReadInput(string Q, string? Types, int? Limit);

/// <summary>The answer of a search.</summary>
/// <param name="Groups">The record types with hits, best first.</param>
public sealed record SearchResponse(IReadOnlyList<SearchGroup> Groups);

/// <summary>The hits of one record type.</summary>
/// <param name="Entity">The record type.</param>
/// <param name="Hits">The hits, best first.</param>
/// <param name="More">True when the type holds more.</param>
public sealed record SearchGroup(string Entity, IReadOnlyList<SearchHit> Hits, bool More);

/// <summary>A record found.</summary>
/// <param name="Id">The id <c>GET /records/{entity}/{id}</c> takes.</param>
/// <param name="Title">The title.</param>
/// <param name="Detail">The second line, or null.</param>
/// <param name="Match">How it matched.</param>
public sealed record SearchHit(string Id, string Title, string? Detail, SearchMatch Match);
