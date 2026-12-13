namespace NewDay.Kernel.Testing;

/// <summary>
/// Reads a list query page by page (or a lookup) of the default test company through a <see cref="CountingStateStore"/>,
/// and fails when a page reads more than O(page) states (docs/specs/paged-read-models.md L20, L24): a list that still
/// reads its whole category fails here once the company has more rows than a page.
/// </summary>
public static class PagedReadProbe
{
    /// <summary>The most states a page of <paramref name="limit"/> rows may read: 4 × (limit + 1) + 20.</summary>
    /// <param name="limit">The page size.</param>
    public static int Bound(int limit) => (4 * (limit + 1)) + 20;

    /// <summary>A read scope of the default test company over <paramref name="store"/>.</summary>
    /// <param name="kernel">The kernel (read models and explain).</param>
    /// <param name="store">The state store the reads use.</param>
    public static ReadScope Scope(InMemoryKernel kernel, IStateStore store)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return new ReadScope(TestContexts.Default.Tenant, TestContexts.Default.Company, store, kernel, kernel.Explainer())
        {
            Committed = kernel,
            // Lists sorted in memory in the company's collation, as the host's reads (list-usability-2 section 7).
            Collation = kernel.Catalog.CompanyCollation(TestContexts.Default.Company, kernel),
        };
    }

    /// <summary>Every row of a query through its cursors.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="kernel">The kernel.</param>
    /// <param name="query">The query name.</param>
    /// <param name="filters">The filters, or null.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="ScenarioFailedException">A page read more than <see cref="Bound"/> states, a full page came without a cursor, or the list did not end.</exception>
    public static async Task<List<TRow>> AllAsync<TRow>(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string>? filters, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var definition = kernel.Catalog.Queries.SingleOrDefault(q => q.Name == query) ?? throw new ScenarioFailedException($"No query {query}.");
        var store = new CountingStateStore(kernel);
        var rows = new List<TRow>();
        string? after = null;
        for (var guard = 0; guard < 100_000; guard++)
        {
            store.Reset();
            var page = await definition.Read(Scope(kernel, store), new QueryRequest(filters ?? new Dictionary<string, string>(), after, limit), cancellationToken).ConfigureAwait(false);
            if (store.StatesRead > Bound(limit))
            {
                throw new ScenarioFailedException($"{query}: a page of {limit} read {store.StatesRead} states (category rows {store.CategoryRows}, index rows {store.IndexRows}, single reads {store.GetCalls}); at most {Bound(limit)}.");
            }

            if (page.Rows.Count > limit || (page.Next is not null && page.Rows.Count != limit))
            {
                throw new ScenarioFailedException($"{query}: a page of limit {limit} had {page.Rows.Count} rows and next {page.Next ?? "none"}.");
            }

            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            after = page.Next;
        }

        throw new ScenarioFailedException(query + " did not end.");
    }

    /// <summary>One lookup search and the states it read.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="entity">The lookup entity.</param>
    /// <param name="text">The search text.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<(IReadOnlyList<LookupOption> Options, int StatesRead)> LookupAsync(InMemoryKernel kernel, string entity, string text, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var lookup = kernel.Catalog.Lookups.SingleOrDefault(l => l.Entity == entity) ?? throw new ScenarioFailedException($"No lookup {entity}.");
        var store = new CountingStateStore(kernel);
        var options = await lookup.Search(Scope(kernel, store), text, limit, cancellationToken).ConfigureAwait(false);
        return (options, store.StatesRead);
    }
}
