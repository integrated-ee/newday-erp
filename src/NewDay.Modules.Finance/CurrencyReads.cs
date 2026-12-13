using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The currency screen (spec X60–X61): the list of the company's created currencies with their latest
/// rate, the currency record with its whole rate table (newest first) and history, and the list view.
/// </summary>
internal static class CurrencyReads
{
    /// <summary>The currency list (X60), in the Finance section for everyone (spec reports-and-navigation-ui RN60, amending ui-polish U48).</summary>
    internal const string CurrencyListView = """
        {
          "id": "currency.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Valuutad", "en": "Currencies" },
          "query": "currency.list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 50,
          "columns": [
            { "field": "code" },
            { "field": "name" },
            { "field": "decimals" },
            { "field": "rate" },
            { "field": "rateDate" },
            { "field": "source" }
          ]
        }
        """;

    /// <summary>The currencies by code (ordinal); partition <c>{company}</c>.</summary>
    internal const string CurrencyIndex = "finance.currency-list";

    /// <summary>The currency lookup: by code, word starts of code and name.</summary>
    internal const string CurrencyLookupIndex = "finance.currency-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int CurrencyLookupVersion = 2;

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .ListIndex<CurrencyState>(CurrencyIndex, FinanceStreams.CurrencyCategory, (stream, c) => [new(ListKeys.Company(stream), c.Code)])
            .ListIndex<CurrencyState>(CurrencyLookupIndex, CurrencyLookupVersion, FinanceStreams.CurrencyCategory, (stream, c) => ListKeys.Lookup(ListKeys.Company(stream), c.Code, Option(c)))
            .RecordRead(RecordReadDefinition.For<CurrencyView>(FinanceReadNames.Currency, FinanceStreams.CurrencyCategory, ReadCurrencyAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "currency.set-exchange-rate",
                        new Dictionary<string, string> { ["currency"] = "code", ["validFrom"] = "$today" },
                        new Dictionary<string, string> { ["en"] = "Set exchange rate", ["et"] = "Määra valuutakurss" }),
                ],
            })
            .Query(QueryDefinition.For<CurrencyListRow>(FinanceReadNames.CurrencyList, FinanceReadNames.Currency, ListAsync))
            .View(CurrencyListView);

    private static async Task<RecordSnapshot?> ReadCurrencyAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (id is not { Length: 3 } || !id.All(char.IsAsciiLetterUpper))
        {
            return null;
        }

        var stream = FinanceStreams.Currency(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: CurrencyState currency } row)
        {
            return null;
        }

        var latest = currency.Rates.Count > 0 ? currency.Rates[^1] : null;
        return new RecordSnapshot(stream, row.Version, new CurrencyView(
            currency.Code,
            currency.Name,
            currency.Decimals,
            latest?.Rate,
            latest?.ValidFrom,
            latest?.Source,
            [.. currency.Rates.Reverse().Select(r => new ExchangeRateView(r.ValidFrom, r.Rate, r.Source))]));
    }

    /// <summary>The currencies by code in either direction; a search is checked on each row (docs/specs/list-usability-2.md, a filtering scan).</summary>
    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var matches = ListPaging.Keep<CurrencyListRow>(request);
        var checks = ListKeys.SearchText(request.Search).Length > 0;
        var scan = ListIndexReads.ListScan(ListKeys.Company(scope.Company), request.Sort ?? new QuerySort("code", false), "code", null, checks, r => matches(Row((CurrencyState)r.State)));
        return (await scope.PageAsync(request, CurrencyIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(r => Row((CurrencyState)r.State));
    }

    private static CurrencyListRow Row(CurrencyState c)
    {
        var latest = c.Rates.Count > 0 ? c.Rates[^1] : null;
        return new CurrencyListRow(c.Code, c.Code, c.Name, c.Decimals, latest?.Rate, latest?.ValidFrom, latest?.Source);
    }

    /// <summary>
    /// The company's base currency first, then the other currencies by code, matching the text (L24): what a document's
    /// currency field offers.
    /// </summary>
    internal static async Task<IReadOnlyList<LookupOption>> LookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        if (limit < 1)
        {
            return [];
        }

        var options = new List<LookupOption>();
        string? baseCurrency = null;
        if ((await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false))?.State is CompanyState company)
        {
            baseCurrency = company.BaseCurrency;
            var name = baseCurrency is { Length: 3 }
                && (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Currency(scope.Company, baseCurrency), cancellationToken).ConfigureAwait(false))?.State is CurrencyState c
                    ? c.Name
                    : null;
            var first = new LookupOption(baseCurrency, baseCurrency, name);
            if (ListKeys.Matches(first, text))
            {
                options.Add(first);
            }
        }

        var others = await scope.LookupAsync(CurrencyLookupIndex, text, limit, r => r.State is CurrencyState c ? Option(c) : null, r => ((CurrencyState)r.State).Code, cancellationToken).ConfigureAwait(false);
        options.AddRange(others.Where(o => o.Id != baseCurrency));
        return [.. options.Take(limit)];
    }

    private static LookupOption Option(CurrencyState c) => new(c.Code, c.Code, c.Name);
}

/// <summary>A row of <see cref="FinanceReadNames.CurrencyList"/>.</summary>
/// <param name="Id">The currency code (the record id).</param>
/// <param name="Code">The currency code.</param>
/// <param name="Name">The name.</param>
/// <param name="Decimals">Decimals of an amount in it.</param>
/// <param name="Rate">The latest rate (base currency per unit), or null when it has none.</param>
/// <param name="RateDate">The date the latest rate is valid from, or null.</param>
/// <param name="Source">The latest rate's source code, or null when set by hand.</param>
[Label("en", "Currencies")]
[Label("et", "Valuutad")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CurrencyListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable] string Name,
    [Label("en", "Decimals"), Label("et", "Komakohad")] int Decimals,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss"), Scale(10)] decimal? Rate,
    [Label("en", "Rate date"), Label("et", "Kursi kuupäev")] DateOnly? RateDate,
    [Label("en", "Source"), Label("et", "Allikas")] string? Source);

/// <summary>One row of a currency's rate table as its record shows it.</summary>
/// <param name="ValidFrom">The first day the rate applies.</param>
/// <param name="Rate">Base currency per one unit.</param>
/// <param name="Source">The source code, or null when set by hand.</param>
[Label("en", "Exchange rate")]
[Label("et", "Valuutakurss")]
public sealed record ExchangeRateView(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate"), Label("et", "Kurss"), Scale(10)] decimal Rate,
    [Label("en", "Source"), Label("et", "Allikas")] string? Source);

/// <summary>A currency as its record shows it (<c>GET /records/currency/{code}</c>).</summary>
/// <param name="Code">The currency code.</param>
/// <param name="Name">The name.</param>
/// <param name="Decimals">Decimals of an amount in it.</param>
/// <param name="Rate">The latest rate, or null.</param>
/// <param name="RateDate">The date the latest rate is valid from, or null.</param>
/// <param name="Source">The latest rate's source, or null.</param>
/// <param name="Rates">Every rate, newest first.</param>
[Label("en", "Currency")]
[Label("et", "Valuuta")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CurrencyView(
    [Label("en", "Code"), Label("et", "Kood"), Importance(FieldImportance.Primary)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Decimals"), Label("et", "Komakohad")] int Decimals,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss"), Scale(10), Importance(FieldImportance.Primary)] decimal? Rate,
    [Label("en", "Rate date"), Label("et", "Kursi kuupäev"), Importance(FieldImportance.Primary)] DateOnly? RateDate,
    [Label("en", "Source"), Label("et", "Allikas")] string? Source,
    [Label("en", "Rates"), Label("et", "Kursid")] IReadOnlyList<ExchangeRateView> Rates);
