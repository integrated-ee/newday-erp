using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The finance module's read surface (ADR 0008): the tenant's companies (behind <c>GET /companies</c>)
/// and the lookups of setup codes that commands refer to (posting groups, tax categories, product
/// groups, currencies). Reads only; current state from the kernel's state store.
/// </summary>
internal static class FinanceReads
{
    /// <summary>The most rows a lookup or list reads per company.</summary>
    private const int MaxRows = 5000;

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        SetupReads.Register(CalendarReads.Register(AccountReads.Register(CurrencyReads.Register(builder))))
            .Query(QueryDefinition.For<CompanyRow>(FinanceReadNames.CompanyList, "company", CompaniesAsync, ReadScopeKind.Tenant))
            .Lookup(new LookupDefinition(FinanceReadNames.CustomerPostingGroup, PostingGroupsAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.TaxCategory, TaxCategoriesAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.ProductGroup, ProductGroupsAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.Currency, CurrencyReads.LookupAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.Country, CountryCodes.LookupAsync) { CodesOf = "region", HoldsNoCompanyData = true });

    private static async Task<QueryPage> CompaniesAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await scope.AllStatesWithinCapAsync(FinanceStreams.CompanyCategory, "", MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<CompanyState>()
            .Select(c => new CompanyRow(c.CompanyId.ToString("D"), c.Name, c.RegistrationNo, c.BaseCurrency, c.Country, c.TimeZone));
        return QueryPaging.Page(rows, r => r.Name.ToLowerInvariant() + "\n" + r.Id, request);
    }

    private static async Task<IReadOnlyList<LookupOption>> PostingGroupsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await scope.AllStatesWithinCapAsync(FinanceStreams.CustomerPostingGroupCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
                .Select(r => r.State)
                .OfType<CustomerPostingGroupState>()
                .OrderBy(g => g.Code, StringComparer.Ordinal)
                .Select(g => new LookupOption(g.Code, g.Code, g.Description)),
            text,
            limit);

    private static async Task<IReadOnlyList<LookupOption>> TaxCategoriesAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await scope.AllStatesWithinCapAsync(FinanceStreams.TaxCategoryCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
                .Select(r => r.State)
                .OfType<TaxCategoryState>()
                .OrderBy(c => c.Code, StringComparer.Ordinal)
                .Select(c => new LookupOption(c.Code, c.Code, c.Name)),
            text,
            limit);

    /// <summary>Product posting groups: those with a record (detail = description) and codes used only in the general posting setup.</summary>
    private static async Task<IReadOnlyList<LookupOption>> ProductGroupsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var described = (await scope.AllStatesWithinCapAsync(FinanceStreams.ProductPostingGroupCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<ProductPostingGroupState>()
            .ToDictionary(g => g.Code, g => g.Description, StringComparer.Ordinal);
        var codes = (await scope.AllStatesWithinCapAsync(FinanceStreams.GeneralPostingSetupCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<GeneralPostingSetupState>()
            .Select(s => s.ProductGroup)
            .Concat(described.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(g => g, StringComparer.Ordinal);
        return LookupDefinition.Match(codes.Select(g => new LookupOption(g, g, described.GetValueOrDefault(g))), text, limit);
    }
}
