using Microsoft.Extensions.Configuration;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Plugins;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Contracts;
using NewDay.Modules.Crm;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Planning;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.Sales;
using NewDay.Modules.SalesAssistant;
using NewDay.Modules.TaxReturns;

namespace NewDay.Server;

/// <summary>
/// The modules this distribution ships, in hook order. Program.cs runs them; the contract drift test
/// generates <c>contracts/</c> from the same list, so the checked-in contracts are the shipped ones.
/// </summary>
public static class Distribution
{
    /// <summary>Configuration key of the ECB daily feed URL; when set, the real ECB feed is read (spec X57).</summary>
    public const string EcbUrlKey = "ExchangeRates:Ecb:Url";

    /// <summary>
    /// Configuration key that allows the fixed local rates outside Development when no ECB URL is set (spec X57).
    /// Fixed rates are recorded with the source <c>fixed</c>, never <c>ECB</c>.
    /// </summary>
    public const string UseFixedKey = "ExchangeRates:UseFixed";

    /// <summary>
    /// Configuration key that registers the local fake of the tax authority's filing channel outside Development and
    /// Testing (spec slice-3/tax-returns K56). There is no real channel in this slice.
    /// </summary>
    public const string UseLocalTaxAuthorityKey = "TaxFiling:UseLocalAuthority";

    /// <summary>
    /// The filing channel implementations the server registers for the filing worker (spec slice-3/tax-returns K56):
    /// the local fake of the tax authority's channel in Development and Testing, or when
    /// <see cref="UseLocalTaxAuthorityKey"/> is true; otherwise none, so a filing through it is recorded as failed
    /// (<c>channel-unavailable</c>) rather than pretend to reach the authority.
    /// </summary>
    /// <param name="configuration">The server's configuration.</param>
    /// <param name="environment">The host environment.</param>
    public static IReadOnlyList<ITaxFilingChannel> TaxFilingChannels(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var local = environment.IsDevelopment() || environment.IsEnvironment("Testing") || configuration.GetValue<bool?>(UseLocalTaxAuthorityKey) == true;
        return local ? [new LocalEmtaFilingChannel()] : [];
    }

    /// <summary>A new instance of every shipped module, in hook order.</summary>
    public static IReadOnlyList<IModule> Modules() =>
    [
        new FinanceModule(),
        new SalesModule(),
        new CrmModule(),
        new SalesAssistantModule(),
        new PurchasingModule(),
        new TaxReturnsModule(),
        new PaymentsModule(),
        new PurchasePaymentsModule(),
        new ProjectsModule(),
        new BankModule(),
        new LedgerModule(),
        new ContractsModule(),
        new DocumentsModule(),
        new ReportingModule(),
        new HomeModule(),
        new InboxModule(),
        new EInvoicingModule(),
        new SchedulerModule(),
        new FeatureFlagsModule(),
        new CompanyArchiveModule(),
        new PolicyModule(),
        new ActivityLogModule(),
        new CustomFieldsModule(),
        new ExtensionsModule(),
        new InventoryModule(),
        new OrdersModule(),
        new ManufacturingModule(),
        new PlanningModule(),
        new EuLocalizationModule(),
        new EstonianLocalizationModule(),
        new IdentityModule(),
        new SystemModule(),
    ];

    /// <summary>
    /// The exchange rate sources the server registers (spec X57, decision 21): the ECB feed at <see cref="EcbUrlKey"/>
    /// when configured; otherwise, in Development or with <see cref="UseFixedKey"/> true, the fixed local rates, which
    /// answer the source code <c>ECB</c> but are recorded with the source <c>fixed</c>; otherwise a configuration error.
    /// </summary>
    /// <param name="configuration">The server's configuration.</param>
    /// <param name="http">The HTTP client the ECB source uses.</param>
    /// <param name="environment">The host environment.</param>
    /// <exception cref="InvalidOperationException">No ECB URL is configured outside Development and fixed rates were not asked for.</exception>
    public static IReadOnlyList<IExchangeRateSource> ExchangeRateSources(IConfiguration configuration, HttpClient http, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(http);
        return ExchangeRateSources(configuration, () => http, environment);
    }

    /// <summary>The same, over a client factory: the ECB source takes a client per fetch (the server's <c>IHttpClientFactory</c>).</summary>
    /// <param name="configuration">The server's configuration.</param>
    /// <param name="clients">Gives the HTTP client of one fetch.</param>
    /// <param name="environment">The host environment.</param>
    /// <exception cref="InvalidOperationException">The ECB URL is not an absolute http(s) URL, or none is configured outside Development and fixed rates were not asked for.</exception>
    public static IReadOnlyList<IExchangeRateSource> ExchangeRateSources(IConfiguration configuration, Func<HttpClient> clients, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(environment);
        if (configuration[EcbUrlKey] is { Length: > 0 } url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var daily) || (daily.Scheme != Uri.UriSchemeHttps && daily.Scheme != Uri.UriSchemeHttp))
            {
                throw new InvalidOperationException($"{EcbUrlKey} must be an absolute http(s) URL of the ECB daily feed; got '{url}'.");
            }

            return [new EcbExchangeRateSource(clients, daily, new Uri(daily, "eurofxref-hist-90d.xml"))];
        }

        if (environment.IsDevelopment() || configuration.GetValue<bool?>(UseFixedKey) == true)
        {
            return [new FixedExchangeRateSource(EcbReferenceRates.SourceCode, "EUR", FixedExchangeRateSource.LocalRates, recordedAs: FixedExchangeRateSource.FixedOrigin)];
        }

        throw new InvalidOperationException(
            $"No exchange rate source is configured for environment '{environment.EnvironmentName}': set {EcbUrlKey} to the ECB daily feed "
            + $"(e.g. {EcbReferenceRates.DailyFeed}), or set {UseFixedKey}=true to book fixed local rates (recorded with source 'fixed').");
    }
}
