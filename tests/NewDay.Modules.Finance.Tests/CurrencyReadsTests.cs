using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec X60–X61: the currency screen. The list shows each created currency with its latest rate, date
/// and source; the record shows every rate newest first, its history, and an action to set a rate.
/// </summary>
public sealed class CurrencyReadsTests
{
    private static readonly DateOnly Nov5 = new(2026, 11, 5);
    private static readonly DateOnly Nov6 = new(2026, 11, 6);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModuleCatalog Catalog => ModuleCatalog.Build([new FinanceModule()]);

    private static InMemoryKernel KernelWithRates()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        foreach (var command in new Command[]
                 {
                     NewCompany(),
                     new CreateCurrency(Id(), "USD", "US dollar", 2),
                     new CreateCurrency(Id(), "GBP", "Pound sterling", 2),
                     new CreateCurrency(Id(), "SEK", "Swedish krona", 2),
                     new SetExchangeRate(Id(), "USD", new DateOnly(2026, 11, 1), 0.92m),
                     new ImportExchangeRates(Id(), "XRATE", Nov5, "EUR", [new ImportedRate("USD", 1.1590m), new ImportedRate("GBP", 0.8750m)], RateQuotation.UnitsPerBase),
                     new ImportExchangeRates(Id(), "XRATE", Nov6, "EUR", [new ImportedRate("USD", 1.1600m)], RateQuotation.UnitsPerBase),
                 })
        {
            Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Succeeded, command.GetType().Name);
        }

        return kernel;
    }

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    [Fact]
    public void The_finance_module_registers_the_currency_list_record_and_view()
    {
        var catalog = Catalog;

        var record = Assert.Single(catalog.RecordReads, r => r.Entity == FinanceReadNames.Currency);
        Assert.Equal((FinanceStreams.CurrencyCategory, typeof(CurrencyView), true), (record.Category, record.ViewType, record.History));
        var action = Assert.Single(record.Actions);
        Assert.Equal("currency.set-exchange-rate", action.Command);
        Assert.Equal("code", action.Prefill["currency"]);

        var query = Assert.Single(catalog.Queries, q => q.Name == FinanceReadNames.CurrencyList);
        Assert.Equal((FinanceReadNames.Currency, typeof(CurrencyListRow), ReadScopeKind.Company), (query.Entity, query.RowType, query.Scope));

        var view = JsonElement.Parse(Assert.Single(catalog.Views, v => v.Contains("\"currency.list\"", StringComparison.Ordinal)));
        Assert.Equal(("grid", FinanceReadNames.CurrencyList), (view.GetProperty("kind").GetString(), view.GetProperty("query").GetString()));
        Assert.Equal("Valuutad", view.GetProperty("title").GetProperty("et").GetString());
    }

    [Fact]
    public async Task X60_the_list_shows_every_created_currency_by_code_with_its_latest_rate_date_and_source()
    {
        var kernel = KernelWithRates();
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == FinanceReadNames.CurrencyList);

        var page = await query.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        Assert.Equal(
            new object[]
            {
                new CurrencyListRow("GBP", "GBP", "Pound sterling", 2, 1.1428571429m, Nov5, "XRATE"),
                new CurrencyListRow("SEK", "SEK", "Swedish krona", 2, null, null, null),
                new CurrencyListRow("USD", "USD", "US dollar", 2, 0.8620689655m, Nov6, "XRATE"),
            },
            page.Rows.ToArray());
    }

    [Fact]
    public async Task X60_the_list_shows_only_the_callers_company()
    {
        var kernel = KernelWithRates();
        var other = new ReadScope(TestContexts.Default.Tenant, new CompanyId(Guid.NewGuid()), kernel, kernel, kernel.Explainer());
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == FinanceReadNames.CurrencyList);

        var page = await query.Read(other, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        Assert.Empty(page.Rows);
    }

    [Fact]
    public async Task X61_the_record_shows_every_rate_newest_first_with_its_source()
    {
        var kernel = KernelWithRates();
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == FinanceReadNames.Currency);

        var snapshot = await record.Read(Scope(kernel), "USD", Ct);

        Assert.NotNull(snapshot);
        Assert.Equal((FinanceStreams.Currency(Company, "USD"), 4L), (snapshot.Stream, snapshot.Version));
        var view = Assert.IsType<CurrencyView>(snapshot.Values);
        Assert.Equal(("USD", "US dollar", 2, (decimal?)0.8620689655m, (DateOnly?)Nov6, "XRATE"), (view.Code, view.Name, view.Decimals, view.Rate, view.RateDate, view.Source));
        Assert.Equal(
            new[]
            {
                new ExchangeRateView(Nov6, 0.8620689655m, "XRATE"),
                new ExchangeRateView(Nov5, 0.8628127696m, "XRATE"),
                new ExchangeRateView(new DateOnly(2026, 11, 1), 0.92m, null),
            },
            view.Rates.ToArray());
    }

    [Theory]
    [InlineData("JPY")]
    [InlineData("usd")]
    [InlineData("EUR")]
    public async Task X61_a_currency_the_company_has_not_created_has_no_record(string code)
    {
        var kernel = KernelWithRates();
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == FinanceReadNames.Currency);

        Assert.Null(await record.Read(Scope(kernel), code, Ct));
    }
}
