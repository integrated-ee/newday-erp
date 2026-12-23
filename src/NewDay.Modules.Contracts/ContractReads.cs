using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>A contract line as the contract record shows it.</summary>
/// <param name="Description">What is billed.</param>
/// <param name="Quantity">How many each period.</param>
/// <param name="UnitPrice">The base unit price, before indexation.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="TaxCategory">The tax category, or null for the sales default.</param>
/// <param name="Dimensions">The line's dimension values, or null. Not shown on the record; carried so that the Edit action
/// prefills every member of <c>contract.update</c>'s line and an unchanged Edit keeps them (#358).</param>
[Label("en", "Contract line")]
[Label("et", "Lepingu rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContractLineView(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string? TaxCategory,
    [Hidden, Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>A price indexation as the contract record shows it.</summary>
/// <param name="EffectiveFrom">The first period start it applies to.</param>
/// <param name="Percent">The change in percent.</param>
[Label("en", "Indexation")]
[Label("et", "Indekseerimine")]
public sealed record ContractIndexationView(
    [Label("en", "Effective from"), Label("et", "Kehtib alates")] DateOnly EffectiveFrom,
    [Label("en", "Percent"), Label("et", "Protsent"), Scale(4)] decimal Percent);

/// <summary>An invoice of a period in the billing ledger, as the contract record shows it.</summary>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day.</param>
/// <param name="Invoice">The sales invoice.</param>
/// <param name="Net">Its net, in the contract's currency.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
[Label("en", "Billed period")]
[Label("et", "Arveldatud periood")]
public sealed record ContractBilledPeriodView(
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Period end"), Label("et", "Perioodi lõpp")] DateOnly PeriodEnd,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice)] RecordRef Invoice,
    [Label("en", "Net"), Label("et", "Netosumma"), Scale(2)] decimal Net,
    [Label("en", "Credit memo"), Label("et", "Kreeditarve"), Reference(SalesReadNames.CreditMemo)] string? CreditMemoNo);

/// <summary>A contract as its record shows it (<c>GET /records/contract/{code}</c>, spec C39): lines, indexations and the billing ledger.</summary>
/// <param name="Code">The contract code.</param>
/// <param name="Description">The description.</param>
/// <param name="Customer">The customer billed.</param>
/// <param name="StartDate">The first day of the first period.</param>
/// <param name="EndDate">The last day, or null.</param>
/// <param name="Interval">The billing interval.</param>
/// <param name="Timing">The billing timing.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="BillFrom">The first period to bill, or null when billing starts with the first period (spec C41–C44).</param>
/// <param name="Lines">The lines.</param>
/// <param name="Indexations">The indexations, by date.</param>
/// <param name="Periods">The billing ledger, oldest first.</param>
/// <param name="BillingProblem">The open refusal of the contract's billing (spec §9, #304), or null.</param>
[Label("en", "Contract")]
[Label("et", "Leping")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContractView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] RecordRef Customer,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly StartDate,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate,
    [Label("en", "Billing interval"), Label("et", "Arveldusperiood"),
     Option("monthly", "en", "Monthly"), Option("monthly", "et", "Igakuine"),
     Option("quarterly", "en", "Quarterly"), Option("quarterly", "et", "Kord kvartalis"),
     Option("yearly", "en", "Yearly"), Option("yearly", "et", "Kord aastas")] string Interval,
    [Label("en", "Billing timing"), Label("et", "Arveldamise aeg"),
     Option("in-advance", "en", "In advance"), Option("in-advance", "et", "Ette"),
     Option("in-arrears", "en", "In arrears"), Option("in-arrears", "et", "Tagantjärele")] string Timing,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Bill from"), Label("et", "Arvelda alates")] DateOnly? BillFrom,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ContractLineView> Lines,
    [Label("en", "Indexations"), Label("et", "Indekseerimised")] IReadOnlyList<ContractIndexationView> Indexations,
    [Label("en", "Billed periods"), Label("et", "Arveldatud perioodid")] IReadOnlyList<ContractBilledPeriodView> Periods,
    [Label("en", "Billing problem"), Label("et", "Arveldamise probleem")] ContractBillingProblemView? BillingProblem = null);

/// <summary>A row of <see cref="ContractReadNames.ContractList"/>.</summary>
/// <param name="Id">The contract code (the record id).</param>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="CustomerId">The customer's id (filter).</param>
/// <param name="CustomerName">The customer's name.</param>
/// <param name="Interval">The billing interval.</param>
/// <param name="StartDate">The start date.</param>
/// <param name="EndDate">The end date, or null.</param>
/// <param name="Currency">The currency.</param>
[Label("en", "Contracts")]
[Label("et", "Lepingud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContractListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = SalesReadNames.Customer)] string CustomerId,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable, Sortable] string CustomerName,
    [Label("en", "Billing interval"), Label("et", "Arveldusperiood"),
     Option("monthly", "en", "Monthly"), Option("monthly", "et", "Igakuine"),
     Option("quarterly", "en", "Quarterly"), Option("quarterly", "et", "Kord kvartalis"),
     Option("yearly", "en", "Yearly"), Option("yearly", "et", "Kord aastas"), Filter] string Interval,
    [Label("en", "Start date"), Label("et", "Alguskuupäev"), Sortable, RangeFilter] DateOnly StartDate,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency);

/// <summary>
/// The contracts module's read surface (spec C39): the contract record with its lines, indexations and billing ledger and
/// its actions, the "Contracts" list filtered by customer, the contract lookup and the list and form views. Reads only.
/// </summary>
internal static class ContractReads
{
    /// <summary>The most contracts a list reads per company (in-memory sort, ADR 0008 item 3).</summary>
    private const int MaxRows = 5000;

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .RecordRead(RecordReadDefinition.For<ContractView>(ContractReadNames.Contract, ContractStreams.ContractCategory, ReadContractAsync) with
            {
                TitleField = "description",
                History = true,
                Actions =
                [
                    // Edit opens "Change contract" with what it changes (#358): the lines, end date, reference and bill-from as
                    // stored, so saving it unchanged saves nothing. A bill-from sent back as stored is not checked again (ADR
                    // 0061), so a first period closed since does not refuse an Edit that never touched it (CE5, CE7).
                    new RecordAction(
                        "contract.update",
                        new Dictionary<string, string>
                        {
                            ["code"] = "$self",
                            ["description"] = "description",
                            ["lines"] = "lines",
                            ["endDate"] = "endDate",
                            ["reference"] = "reference",
                            ["billFrom"] = "billFrom",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Change", "Muuda")),
                    new RecordAction("contract.index-prices", new Dictionary<string, string> { ["code"] = "$self" }, Labels("Index prices", "Indekseeri hinnad")),
                    new RecordAction("contract.bill-period", new Dictionary<string, string> { ["code"] = "$self", ["billingDate"] = "$today" }, Labels("Bill period", "Arvelda periood")),
                ],
            })
            .Query(QueryDefinition.For<ContractListRow>(ContractReadNames.ContractList, ContractReadNames.Contract, ContractListAsync))
            .Lookup(new LookupDefinition(ContractReadNames.Contract, ContractLookupAsync));
        foreach (var view in ContractViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    private static string Kebab<T>(T value)
        where T : struct, Enum => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    private static Dictionary<string, string> Labels(string en, string et) => new() { ["en"] = en, ["et"] = et };

    private static async Task<RecordSnapshot?> ReadContractAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!ContractRules.IsCode(id))
        {
            return null;
        }

        var stream = ContractStreams.Contract(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: ContractState contract } row)
        {
            return null;
        }

        var billing = (await scope.State.GetStateAsync(scope.Tenant, ContractStreams.Billing(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State as ContractBillingState;
        var customer = (await scope.State.GetStateAsync(scope.Tenant, SalesStreams.Customer(scope.Company, contract.CustomerId), cancellationToken).ConfigureAwait(false))?.State as CustomerState;
        return new RecordSnapshot(stream, row.Version, new ContractView(
            contract.Code,
            contract.Description,
            new RecordRef(contract.CustomerId.ToString("D"), customer?.Name ?? contract.CustomerId.ToString("D")),
            contract.StartDate,
            contract.EndDate,
            Kebab(contract.Interval),
            Kebab(contract.Timing),
            contract.Currency,
            contract.Reference,
            contract.BillFrom,
            [.. contract.Lines.Select(l => new ContractLineView(l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory, l.Dimensions))],
            [.. contract.Indexations.Select(i => new ContractIndexationView(i.EffectiveFrom, i.Percent))],
            [.. (billing?.Periods ?? []).Select(p => new ContractBilledPeriodView(p.PeriodStart, p.PeriodEnd, new RecordRef(p.InvoiceNo, p.InvoiceNo), p.Net, p.CreditMemoNo))],
            billing?.Refusal is { } open
                ? new ContractBillingProblemView(
                    open.PeriodStart,
                    open.PeriodEnd,
                    open.FirstBillingDate,
                    open.LatestBillingDate,
                    [.. open.Errors.Select(e => new ContractBillingErrorView(e.Code, e.Field, e.Rule, e.Args, e.SuggestedCommand))])
                : null));
    }

    private static async Task<IReadOnlyList<ContractState>> AllAsync(ReadScope scope, CancellationToken cancellationToken) =>
        [.. (await scope.AllStatesWithinCapAsync(ContractStreams.ContractCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false)).Select(r => r.State).OfType<ContractState>()];

    private static async Task<QueryPage> ContractListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var customer = request.Filters.GetValueOrDefault("customerId");
        var contracts = (await AllAsync(scope, cancellationToken).ConfigureAwait(false))
            .Where(c => customer is null || (Guid.TryParse(customer, out var id) && c.CustomerId == id))
            .ToArray();
        var names = new Dictionary<Guid, string>();
        foreach (var id in contracts.Select(c => c.CustomerId).Distinct())
        {
            var state = (await scope.State.GetStateAsync(scope.Tenant, SalesStreams.Customer(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State as CustomerState;
            names[id] = state?.Name ?? id.ToString("D");
        }

        var rows = contracts.Select(c => new ContractListRow(
            c.Code, c.Code, c.Description, c.CustomerId.ToString("D"), names[c.CustomerId], Kebab(c.Interval), c.StartDate, c.EndDate, c.Currency));
        // By code (ordinal) unless sorted; ties by code (docs/specs/list-usability-2.md LV30, LV31).
        return ListPaging.Page(scope, rows, request, r => r.Code, new Dictionary<string, Func<ContractListRow, string?>>(StringComparer.Ordinal) { ["code"] = r => r.Code });
    }

    private static async Task<IReadOnlyList<LookupOption>> ContractLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await AllAsync(scope, cancellationToken).ConfigureAwait(false))
                .OrderBy(c => c.Code, StringComparer.Ordinal)
                .Select(c => new LookupOption(c.Code, c.Code, c.Description)),
            text,
            limit);
}

/// <summary>The contracts module's views (spec C39): the "Contracts" list and the contract form, as data served by <c>GET /views</c>.</summary>
internal static class ContractViews
{
    /// <summary>The contract list ("Contracts").</summary>
    internal const string ContractList = """
        {
          "id": "contract.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Lepingud", "en": "Contracts" },
          "query": "contract.list",
          "section": { "id": "projects", "title": { "en": "Projects and services", "et": "Projektid ja teenused" }, "order": 40 },
          "navOrder": 40,
          "create": { "view": "contract.create" },
          "columns": [
            { "field": "code" },
            { "field": "description" },
            { "field": "customerName" },
            { "field": "interval" },
            { "field": "startDate" },
            { "field": "endDate" },
            { "field": "currency" }
          ],
          "filters": [
            { "field": "customerId" },
            { "field": "interval" },
            { "field": "startDate" }
          ]
        }
        """;

    /// <summary>The contract form.</summary>
    internal const string CreateContract = """
        {
          "id": "contract.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus leping", "en": "New contract" },
          "command": "contract.create",
          "sections": [
            {
              "id": "contract",
              "columns": 2,
              "fields": [
                { "field": "code" },
                { "field": "customerId" },
                { "field": "description" },
                { "field": "startDate" },
                { "field": "interval" },
                { "field": "timing" },
                { "field": "endDate" },
                { "field": "currency" },
                { "field": "reference" },
                { "field": "billFrom" }
              ]
            },
            { "id": "lines", "title": { "et": "Read", "en": "Lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>
    /// The contract change form ("Change contract", #358): the create form's sections and titles, with the fields
    /// <c>contract.update</c> takes. Expected version is not shown; the record's Edit action fills it in, with bill from as
    /// stored (checked again only when changed, ADR 0061).
    /// </summary>
    internal const string UpdateContract = """
        {
          "id": "contract.update",
          "version": 1,
          "kind": "form",
          "title": { "et": "Muuda lepingut", "en": "Change contract" },
          "command": "contract.update",
          "sections": [
            {
              "id": "contract",
              "columns": 2,
              "fields": [
                { "field": "code" },
                { "field": "description" },
                { "field": "endDate" },
                { "field": "reference" },
                { "field": "billFrom" }
              ]
            },
            { "id": "lines", "title": { "et": "Read", "en": "Lines" }, "columns": 1, "fields": [{ "field": "lines" }] }
          ]
        }
        """;

    /// <summary>Every view, in navigation order.</summary>
    internal static IReadOnlyList<string> All { get; } = [ContractList, CreateContract, UpdateContract];
}
