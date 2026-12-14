using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant;

/// <summary>A count of live sales orders on one date.</summary>
/// <param name="Date">The order date.</param>
/// <param name="Count">How many live (not cancelled) orders carry it.</param>
public sealed record ActivityOrderDate(DateOnly Date, int Count);

/// <summary>A net in one calendar quarter, in the base currency.</summary>
/// <param name="QuarterStart">The quarter's first day.</param>
/// <param name="Net">Invoices minus credit memos, net of tax.</param>
public sealed record ActivityQuarter(DateOnly QuarterStart, decimal Net);

/// <summary>A product posting group's nets per quarter and its last invoice dates.</summary>
/// <param name="ProductGroup">The group code.</param>
/// <param name="Quarters">The nets per quarter.</param>
/// <param name="InvoiceDates">Its latest distinct invoice posting dates, ascending (at most <see cref="Activity.MaxDates"/>).</param>
public sealed record ActivityGroup(string ProductGroup, IReadOnlyList<ActivityQuarter> Quarters, IReadOnlyList<DateOnly> InvoiceDates);

/// <summary>
/// A row of the activity read model <c>sales-assistant.activity</c> (docs/specs/sales-assistant.md "The activity read
/// model"). One row type for every key: <c>{company}:order:{no}</c> fills the order members,
/// <c>{company}:customer:{id}</c> the customer members, <c>{company}:contact:{id}</c> and
/// <c>{company}:opportunity:{id}</c> the contact members. Holds dates, amounts and codes only.
/// </summary>
/// <param name="CustomerId">Order: its customer.</param>
/// <param name="OrderDate">Order: its date.</param>
/// <param name="Cancelled">Order: true once cancelled.</param>
/// <param name="OrderDates">Customer: the latest distinct dates of its live sales orders, ascending (at most <see cref="Activity.MaxDates"/>).</param>
/// <param name="InvoiceDates">Customer: its latest distinct invoice posting dates, ascending.</param>
/// <param name="Quarters">Customer: its net per calendar quarter.</param>
/// <param name="Groups">Customer: its nets per product posting group and quarter.</param>
/// <param name="Contacts">Contact or opportunity: the latest call, meeting or email instants (UTC), ascending.</param>
/// <param name="Meetings">Contact or opportunity: the latest meeting instants (UTC), ascending.</param>
/// <param name="CreatedAt">Opportunity: the commit instant of its creation.</param>
/// <param name="BaseDecimals">The company's row (<c>{company}:base</c>): the base currency's precision, which turnover rounds to (decision 8).</param>
public sealed record ActivityRow(
    Guid? CustomerId = null,
    DateOnly? OrderDate = null,
    bool Cancelled = false,
    IReadOnlyList<ActivityOrderDate>? OrderDates = null,
    IReadOnlyList<DateOnly>? InvoiceDates = null,
    IReadOnlyList<ActivityQuarter>? Quarters = null,
    IReadOnlyList<ActivityGroup>? Groups = null,
    IReadOnlyList<DateTimeOffset>? Contacts = null,
    IReadOnlyList<DateTimeOffset>? Meetings = null,
    DateTimeOffset? CreatedAt = null,
    int? BaseDecimals = null);

/// <summary>The fold of the activity read model and its keys. Pure: an event in, rows changed.</summary>
public static class Activity
{
    /// <summary>The definition's version.</summary>
    public const int Version = 1;

    /// <summary>The most dates a row keeps of one list; older ones drop out (a rhythm reads 13, a key customer one).</summary>
    public const int MaxDates = 40;

    /// <summary>The base currency's precision when the company's row does not give it.</summary>
    public const int DefaultBaseDecimals = 2;

    /// <summary>The key of the company's row: the base currency's precision.</summary>
    public static string BaseKey(string company) => company + ":base";

    /// <summary>The key of a sales order's row.</summary>
    public static string OrderKey(string company, string no) => company + ":order:" + Uri.EscapeDataString(no);

    /// <summary>The key of a customer's row.</summary>
    public static string CustomerKey(string company, Guid customerId) => company + ":customer:" + customerId.ToString("D");

    /// <summary>The key of a contact's row.</summary>
    public static string ContactKey(string company, Guid contactId) => company + ":contact:" + contactId.ToString("D");

    /// <summary>The key of an opportunity's row.</summary>
    public static string OpportunityKey(string company, Guid opportunityId) => company + ":opportunity:" + opportunityId.ToString("D");

    /// <summary>The first day of the calendar quarter of <paramref name="date"/>.</summary>
    public static DateOnly QuarterOf(DateOnly date) => new(date.Year, ((date.Month - 1) / 3 * 3) + 1, 1);

    /// <summary>
    /// A line's net in the base currency: <c>Amount × ExchangeRate</c>, rounded half away from zero to the base currency's
    /// precision, as the posting rounds revenue lines (decision 8).
    /// </summary>
    public static decimal Base(decimal amount, decimal rate, int decimals) =>
        rate == 1m ? amount : Math.Round(amount * rate, decimals, MidpointRounding.AwayFromZero);

    /// <summary>Folds one committed event into the rows.</summary>
    public static void Apply(RecordedEvent recorded, IReadModelRows<ActivityRow> rows)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(rows);
        if (recorded.Event is CompanyCreated created && recorded.Stream.Category == FinanceStreams.CompanyCategory)
        {
            // The base currency is set when the company is created and never changes.
            rows.Put(BaseKey(created.CompanyId.ToString("D")), new ActivityRow(BaseDecimals: created.BaseCurrencyDecimals));
            return;
        }

        var colon = recorded.Stream.Key.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return;
        }

        var company = recorded.Stream.Key[..colon];
        var category = recorded.Stream.Category;
        switch (recorded.Event)
        {
            case SalesOrderCreated e when category == OrderStreams.SalesOrderCategory:
                SetOrder(rows, company, e.No, e.CustomerId, e.OrderDate);
                break;
            case SalesOrderChanged e when category == OrderStreams.SalesOrderCategory:
                SetOrder(rows, company, e.OrderNo, e.CustomerId, e.OrderDate);
                break;
            case SalesOrderCancelled e when category == OrderStreams.SalesOrderCategory:
                CancelOrder(rows, company, e.OrderNo);
                break;
            case SalesInvoicePosted e when category == SalesStreams.InvoiceCategory:
                Turnover(rows, company, e.CustomerId, e.PostingDate, e.ExchangeRate, e.Lines, sign: 1m, invoice: true);
                break;
            case SalesCreditMemoPosted e when category == SalesStreams.CreditMemoCategory:
                Turnover(rows, company, e.CustomerId, e.PostingDate, e.ExchangeRate, e.Lines, sign: -1m, invoice: false);
                break;
            case SalesCreditMemoReversed e when category == SalesStreams.CreditMemoCategory:
                Turnover(rows, company, e.CustomerId, e.PostingDate, e.ExchangeRate, e.Lines, sign: 1m, invoice: false);
                break;
            case InteractionLogged e when category == CrmStreams.InteractionCategory:
                Interaction(rows, company, e);
                break;
            case OpportunityCreated e when category == CrmStreams.OpportunityCategory:
                var key = OpportunityKey(company, e.OpportunityId);
                rows.Put(key, (rows.Get(key) ?? new ActivityRow()) with { CreatedAt = recorded.CommittedAt.ToUniversalTime() });
                break;
        }
    }

    private static void SetOrder(IReadModelRows<ActivityRow> rows, string company, string no, Guid customerId, DateOnly date)
    {
        var key = OrderKey(company, no);
        var order = rows.Get(key);
        if (order is { Cancelled: true })
        {
            return;
        }

        if (order is { CustomerId: { } before, OrderDate: { } beforeDate })
        {
            if (before == customerId && beforeDate == date)
            {
                return;
            }

            CountOrder(rows, company, before, beforeDate, -1);
        }

        rows.Put(key, new ActivityRow(CustomerId: customerId, OrderDate: date));
        CountOrder(rows, company, customerId, date, 1);
    }

    private static void CancelOrder(IReadModelRows<ActivityRow> rows, string company, string no)
    {
        var key = OrderKey(company, no);
        if (rows.Get(key) is not { Cancelled: false, CustomerId: { } customer, OrderDate: { } date } order)
        {
            return;
        }

        rows.Put(key, order with { Cancelled = true });
        CountOrder(rows, company, customer, date, -1);
    }

    private static void CountOrder(IReadModelRows<ActivityRow> rows, string company, Guid customerId, DateOnly date, int delta)
    {
        var key = CustomerKey(company, customerId);
        var row = rows.Get(key) ?? new ActivityRow();
        var dates = (row.OrderDates ?? []).ToDictionary(d => d.Date, d => d.Count);
        dates[date] = dates.GetValueOrDefault(date) + delta;
        // The latest MaxDates distinct dates: a rhythm reads 13; older dates drop out for good.
        var list = dates.Where(d => d.Value > 0).OrderBy(d => d.Key).TakeLast(MaxDates).Select(d => new ActivityOrderDate(d.Key, d.Value)).ToArray();
        rows.Put(key, row with { OrderDates = list });
    }

    private static void Turnover(IReadModelRows<ActivityRow> rows, string company, Guid customerId, DateOnly postingDate, decimal rate, IReadOnlyList<PostedSalesLine> lines, decimal sign, bool invoice)
    {
        var key = CustomerKey(company, customerId);
        var row = rows.Get(key) ?? new ActivityRow();
        var quarter = QuarterOf(postingDate);
        var decimals = rows.Get(BaseKey(company))?.BaseDecimals ?? DefaultBaseDecimals;
        var lineNets = (lines ?? []).Select(l => (Group: l.ProductGroup ?? "", Net: sign * Base(l.Amount, rate, decimals))).ToArray();
        var quarters = Add(row.Quarters, quarter, lineNets.Sum(l => l.Net));

        var groups = (row.Groups ?? []).ToDictionary(g => g.ProductGroup, StringComparer.Ordinal);
        foreach (var byGroup in lineNets.Where(l => l.Group.Length > 0).GroupBy(l => l.Group, StringComparer.Ordinal))
        {
            var group = groups.GetValueOrDefault(byGroup.Key) ?? new ActivityGroup(byGroup.Key, [], []);
            groups[byGroup.Key] = group with
            {
                Quarters = Add(group.Quarters, quarter, byGroup.Sum(l => l.Net)),
                InvoiceDates = invoice ? AddDate(group.InvoiceDates, postingDate) : group.InvoiceDates,
            };
        }

        rows.Put(key, row with
        {
            Quarters = quarters,
            Groups = [.. groups.Values.OrderBy(g => g.ProductGroup, StringComparer.Ordinal)],
            InvoiceDates = invoice ? AddDate(row.InvoiceDates, postingDate) : row.InvoiceDates,
        });
    }

    private static ActivityQuarter[] Add(IReadOnlyList<ActivityQuarter>? quarters, DateOnly quarter, decimal net)
    {
        var map = (quarters ?? []).ToDictionary(q => q.QuarterStart, q => q.Net);
        map[quarter] = map.GetValueOrDefault(quarter) + net;
        return [.. map.OrderBy(q => q.Key).Select(q => new ActivityQuarter(q.Key, q.Value))];
    }

    private static DateOnly[] AddDate(IReadOnlyList<DateOnly>? dates, DateOnly date) =>
        [.. (dates ?? []).Append(date).Distinct().Order().TakeLast(MaxDates)];

    private static DateTimeOffset[] AddInstant(IReadOnlyList<DateTimeOffset>? instants, DateTimeOffset at) =>
        [.. (instants ?? []).Append(at).Distinct().Order().TakeLast(MaxDates)];

    private static void Interaction(IReadModelRows<ActivityRow> rows, string company, InteractionLogged e)
    {
        if (e.OccurredAt is not { } occurred || e.Kind is not (InteractionKind.Call or InteractionKind.Meeting or InteractionKind.Email))
        {
            return;
        }

        var at = occurred.ToUniversalTime();
        void Touch(string key)
        {
            var row = rows.Get(key) ?? new ActivityRow();
            rows.Put(key, row with
            {
                Contacts = AddInstant(row.Contacts, at),
                Meetings = e.Kind == InteractionKind.Meeting ? AddInstant(row.Meetings, at) : row.Meetings,
            });
        }

        if (e.ContactId is { } contact)
        {
            Touch(ContactKey(company, contact));
        }

        if (e.OpportunityId is { } opportunity)
        {
            Touch(OpportunityKey(company, opportunity));
        }
    }
}
