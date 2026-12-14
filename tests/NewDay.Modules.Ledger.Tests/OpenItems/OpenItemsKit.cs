using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Givens and oracles of spec month-end §6 (#301, reading only the items still open): the §6 givens (§4's SI-1 and PI-1
/// with USD at 0.92 from 1 Oct and 0.95 from 30 Nov), the "SI-0" company that first posts without a calendar, the row
/// ids and the bucket function written from the spec (decision 22) so they do not depend on the implementation, the rows
/// as the spec defines them computed from the open items and the event log (decision 21), and the release-before
/// revaluation as an oracle (§4's rule over every invoice and credit memo).
/// </summary>
public static class OpenItemsKit
{
    public const string OpenCategory = "ledger.open-items";
    public const string ActivityCategory = "ledger.item-activity";
    public const string Gbp = "GBP";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A context with no company: <c>company.create</c> there opens no fiscal year, so the company has no calendar.</summary>
    public static readonly CommandContext TenantLevel = TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    public static readonly DateOnly Oct31 = Oct(31);
    public static readonly DateOnly Sep30 = new(2026, 9, 30);

    public static DateOnly Dec2025(int day) => new(2025, 12, day);

    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    // --- decision 22: the bucket, written from the spec ----------------------------------------------------------------

    /// <summary>FNV-1a, 32 bit, over the UTF-8 bytes of the raw number.</summary>
    public static uint Fnv1a(string documentNo)
    {
        var h = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(documentNo))
        {
            h ^= b;
            h = unchecked(h * 16777619u);
        }

        return h;
    }

    public static int BucketOf(string documentNo)
    {
        var h = Fnv1a(documentNo);
        return (int)((h ^ (h >> 16)) & 15u);
    }

    public static string CompanyKey(CompanyId company) => company.Value.ToString("D");

    public static StreamId OpenRow(int bucket, CompanyId? company = null) =>
        StreamId.For(OpenCategory, CompanyKey(company ?? Company) + ":" + bucket.ToString("D2", Inv));

    public static StreamId ActivityRow(int bucket, DateOnly month, CompanyId? company = null) =>
        StreamId.For(ActivityCategory, CompanyKey(company ?? Company) + ":" + bucket.ToString("D2", Inv) + ":" + month.ToString("yyyy-MM", Inv));

    public static LedgerItemEntry E(string no, string currency, DateOnly posted) => new(no, currency, posted);

    public static LedgerItemMonth M(string currency, DateOnly month, DateOnly earliest) => new(currency, MonthOf(month), earliest);

    // --- commands ----------------------------------------------------------------------------------------------------

    /// <summary>A sales invoice to C whose total is exactly <paramref name="total"/> (exempt), in USD unless given.</summary>
    public static PostSalesInvoice SaleOf(decimal total, DateOnly postingDate, string? currency = Usd, Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, postingDate, [new SalesLine("Consulting", 1m, total, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)], Currency: currency);

    /// <summary>A standalone sales credit memo to C of exactly <paramref name="amount"/> (exempt), in USD unless given.</summary>
    public static PostStandaloneSalesCreditMemo StandaloneMemo(decimal amount, DateOnly postingDate, string? currency = Usd, Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, postingDate, "EXT-" + Guid.NewGuid().ToString("N")[..8], [new SalesLine("Discount", 1m, amount, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)], Currency: currency);

    /// <summary>A payment made to V in <paramref name="currency"/>, applied to <paramref name="applyTo"/> when given.</summary>
    public static RecordMadePayment Pay(decimal amount, DateOnly postingDate, string? applyTo = null, decimal? applyAmount = null, string? currency = Usd, Guid? commandId = null) =>
        new(commandId ?? Id(), VendorV, postingDate, Bank, amount, currency, null, applyTo is null ? null : [new PaymentApplication(applyTo, applyAmount)]);

    /// <summary>The write-off setup of fx-payments-write-off: tolerance 1.00 unless given, gains 3100, losses 4900.</summary>
    public static SetPaymentSetup WriteOffSetup(decimal tolerance = 1.00m) =>
        new(Id(), WriteOffTolerance: tolerance, WriteOffGainsAccount: "3100", WriteOffLossesAccount: EstonianAccounts.Rounding);

    /// <summary>§6 givens before the documents: parties, USD at 0.92 from 1 Oct and 0.95 from 30 Nov.</summary>
    public static Command[] Section6Setup() =>
        [NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Oct(1), 0.92m), UsdRate(Nov30, 0.95m)];

    /// <summary>§6 givens: SI-1 124.00 USD and PI-1 1000.00 USD posted 5 Nov at 0.92; USD 0.92 from 1 Oct, 0.95 from 30 Nov.</summary>
    public static InMemoryKernel Section6Kernel(params Command[] more) =>
        NewKernel([.. Section6Setup(), SalesInvoice(), PurchaseInvoice(1000.00m), .. more]);

    /// <summary>The single number a committed command drew in a series (e.g. "SI").</summary>
    public static string NumberOf(ExecutionResult result, string series) =>
        Assert.Single(result.Numbers, n => n.Series == series).Value;

    /// <summary>
    /// The "SI-0" company of §6: no calendar at first; USD 0.90 from 1 Dec 2025; SI-0 to C, 200.00 USD posted 15 Dec 2025
    /// (180.00); <paramref name="si0Paid"/> USD received 20 Dec 2025 and applied to it; then fiscal year 2026 opens; then
    /// §6's USD rates, SI-1 and PI-1. SI-0 is the company's first sales invoice, so its number is SI-1 and §4's SI-1 is SI-2
    /// (spec question 1 in the report): the numbers come back as <c>Si0</c>, <c>Si1</c> and <c>Pi1</c>.
    /// </summary>
    public static (InMemoryKernel Kernel, string Si0, string Si1, string Pi1) Si0Kernel(decimal si0Paid = 80.00m)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        var created = kernel.Execute(TenantLevel, CommandPlan.Of(NewCompany()));
        Assert.True(created.Committed && created.Succeeded, Json(created.Errors));
        foreach (var command in new Command[] { ApplyPack(), NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Dec2025(1), 0.90m) })
        {
            _ = Run(kernel, command);
        }

        Assert.Empty(kernel.State<PeriodCalendar>(Periods.Calendar(Company))?.Periods ?? []);
        var si0 = NumberOf(Run(kernel, SaleOf(200.00m, Dec2025(15))), SalesNumberSeries.Invoice);
        if (si0Paid > 0m)
        {
            _ = Run(kernel, Receive(si0Paid, Dec2025(20), si0));
        }

        _ = Run(kernel, new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));
        _ = Run(kernel, UsdRate(Oct(1), 0.92m));
        _ = Run(kernel, UsdRate(Nov30, 0.95m));
        var si1 = NumberOf(Run(kernel, SalesInvoice()), SalesNumberSeries.Invoice);
        var pi1 = NumberOf(Run(kernel, PurchaseInvoice(1000.00m)), Purchasing.PurchaseNumberSeries.Invoice);
        return (kernel, si0, si1, pi1);
    }

    // --- reading the rows ----------------------------------------------------------------------------------------------

    public static IReadOnlyList<LedgerItemEntry> OpenEntries(InMemoryKernel kernel, int bucket) =>
        kernel.State<LedgerOpenItems>(OpenRow(bucket))?.Entries ?? [];

    public static IReadOnlyList<LedgerItemMonth> MonthsOf(InMemoryKernel kernel, int bucket) =>
        kernel.State<LedgerOpenItems>(OpenRow(bucket))?.Months ?? [];

    public static IReadOnlyList<LedgerItemEntry> ActivityOf(InMemoryKernel kernel, int bucket, DateOnly month) =>
        kernel.State<LedgerItemActivity>(ActivityRow(bucket, month))?.Entries ?? [];

    /// <summary>Every row of both categories with its version and state (JSON), by stream id: for "nothing changed" and replay checks.</summary>
    public static SortedDictionary<string, string> RowSnapshot(IEnumerable<KeyValuePair<StreamId, StreamSnapshot>> streams) =>
        new(
            streams.Where(s => s.Key.Category is OpenCategory or ActivityCategory && s.Value.State is not null)
                .ToDictionary(s => s.Key.ToString(), s => s.Value.Version.ToString(Inv) + " " + Json(s.Value.State), StringComparer.Ordinal),
            StringComparer.Ordinal);

    public static SortedDictionary<string, string> RowSnapshot(InMemoryKernel kernel) => RowSnapshot(kernel.Streams());

    /// <summary>The rows' contents, leaving out rows with nothing listed (a row of only payment events, or absent).</summary>
    public static SortedDictionary<string, string> RowContent(IEnumerable<KeyValuePair<StreamId, object?>> rows)
    {
        var content = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (stream, state) in rows)
        {
            switch (state)
            {
                case LedgerOpenItems open when open.Entries.Count > 0 || open.Months.Count > 0:
                    content[stream.ToString()] = Json(open);
                    break;
                case LedgerItemActivity activity when activity.Entries.Count > 0:
                    content[stream.ToString()] = Json(activity);
                    break;
                case null or LedgerOpenItems or LedgerItemActivity:
                    break;
                default:
                    throw new InvalidOperationException($"{stream} holds a {state.GetType().Name}, not the row shape of decision 21.");
            }
        }

        return content;
    }

    public static SortedDictionary<string, string> ActualRowContent(InMemoryKernel kernel, CompanyId? company = null) =>
        RowContent(kernel.Streams()
            .Where(s => s.Key.Category is OpenCategory or ActivityCategory && s.Key.Key.StartsWith(CompanyKey(company ?? Company) + ":", StringComparison.Ordinal))
            .Select(s => KeyValuePair.Create(s.Key, s.Value.State)));

    /// <summary>The open items of a company (payments' streams).</summary>
    public static OpenItemState[] Items(InMemoryKernel kernel, CompanyId? company = null) =>
        [.. kernel.Streams()
            .Where(s => s.Key.Category == PaymentStreams.OpenItemCategory && s.Key.Key.StartsWith(CompanyKey(company ?? Company) + ":", StringComparison.Ordinal))
            .Select(s => s.Value.State)
            .OfType<OpenItemState>()];

    /// <summary>The dates of an item's events that the rows fold (opened, settled, unsettled, reversed), from the event log.</summary>
    public static ILookup<string, DateOnly> ItemEventDates(IEnumerable<RecordedEvent> log) =>
        log.Where(e => e.Stream.Category == PaymentStreams.OpenItemCategory)
            .Select(e => e.Event switch
            {
                OpenItemOpened o => new KeyValuePair<string, DateOnly>?(KeyValuePair.Create(o.DocumentNo, o.PostingDate)),
                OpenItemSettled s => KeyValuePair.Create(s.DocumentNo, s.PostingDate),
                OpenItemUnsettled u => KeyValuePair.Create(u.DocumentNo, u.PostingDate),
                OpenItemReversed r => KeyValuePair.Create(r.DocumentNo, r.PostingDate),
                _ => null,
            })
            .OfType<KeyValuePair<string, DateOnly>>()
            .ToLookup(x => x.Key, x => x.Value, StringComparer.Ordinal);

    /// <summary>
    /// The rows decision 21 defines, computed from the items and the log: open rows list the invoices and credit memos not
    /// reversed with a remaining amount other than 0, months are the (currency, month) of their events with the earliest
    /// posting date, activity rows list each item once per month it had an event. Payments never.
    /// </summary>
    public static SortedDictionary<string, string> ExpectedRowContent(InMemoryKernel kernel, CompanyId? company = null)
    {
        var dates = ItemEventDates(kernel.Log);
        var items = Items(kernel, company).Where(i => i.Item.Role != OpenItemRole.Payment).ToArray();
        var rows = new List<KeyValuePair<StreamId, object?>>();
        foreach (var bucket in items.GroupBy(i => BucketOf(i.Item.DocumentNo)))
        {
            var entries = bucket.Where(i => i.ReversedOn is null && i.Remaining != 0m)
                .Select(i => E(i.Item.DocumentNo, i.Item.Currency, i.Item.PostingDate))
                .OrderBy(e => e.DocumentNo, StringComparer.Ordinal)
                .ToArray();
            var events = bucket.SelectMany(i => dates[i.Item.DocumentNo].Select(d => (Item: i.Item, Month: MonthOf(d)))).ToArray();
            var months = events
                .GroupBy(x => (x.Item.Currency, x.Month))
                .Select(g => new LedgerItemMonth(g.Key.Currency, g.Key.Month, g.Min(x => x.Item.PostingDate)))
                .OrderBy(m => m.Currency, StringComparer.Ordinal).ThenBy(m => m.Month)
                .ToArray();
            rows.Add(KeyValuePair.Create(OpenRow(bucket.Key, company), (object?)new LedgerOpenItems(entries, months)));
            foreach (var month in events.GroupBy(x => x.Month))
            {
                var listed = month.Select(x => x.Item).DistinctBy(i => i.DocumentNo, StringComparer.Ordinal)
                    .Select(i => E(i.DocumentNo, i.Currency, i.PostingDate))
                    .OrderBy(e => e.DocumentNo, StringComparer.Ordinal)
                    .ToArray();
                rows.Add(KeyValuePair.Create(ActivityRow(bucket.Key, month.Key, company), (object?)new LedgerItemActivity(listed)));
            }
        }

        return RowContent(rows);
    }

    // --- the release-before revaluation, as an oracle --------------------------------------------------------------------

    /// <summary>What §4's rule gives for <paramref name="date"/>: the items with a difference, in line order, and the currencies without a usable rate (with the lookup's error code), in ordinal order.</summary>
    public sealed record OracleRun(IReadOnlyList<RevaluedItem> Items, IReadOnlyList<(string Currency, string Code)> Unusable)
    {
        public decimal Gains => Items.Where(i => i.Difference > 0m).Sum(i => i.Difference);

        public decimal Losses => -Items.Where(i => i.Difference < 0m).Sum(i => i.Difference);
    }

    /// <summary>An item's amounts open on <paramref name="date"/>: minus the settlements dated on or before it that were not unapplied on or before it.</summary>
    public static (decimal Remaining, decimal RemainingAccounting) OpenOn(OpenItemState item, DateOnly date)
    {
        var holding = item.Settlements.Where(s => s.PostingDate <= date && (s.UnappliedOn is null || s.UnappliedOn > date)).ToArray();
        return (item.Item.Amount - holding.Sum(s => s.Amount), item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting));
    }

    /// <summary>
    /// The release-before algorithm, reading every invoice and credit memo of the company whatever its date: open on the
    /// date by §4's rule (posted on or before it, not reversed on or before it, amount minus the settlements that hold on
    /// it), in a currency other than EUR, at the rate <see cref="ExchangeRates.Lookup"/> gives on the date, rounded half
    /// away from zero per item.
    /// </summary>
    public static OracleRun Oracle(InMemoryKernel kernel, DateOnly date, CompanyId? company = null)
    {
        var candidates = Items(kernel, company)
            .Where(i => i.Item.Role != OpenItemRole.Payment && i.Item.Currency != Eur && i.Item.PostingDate <= date && !(i.ReversedOn <= date))
            .Select(i => (Item: i, Open: OpenOn(i, date)))
            .Where(x => x.Open.Remaining != 0m)
            .ToArray();
        var items = new List<RevaluedItem>();
        var unusable = new List<(string, string)>();
        foreach (var currency in candidates.Select(c => c.Item.Item.Currency).Distinct().OrderBy(c => c, StringComparer.Ordinal))
        {
            var lookup = kernel.ReadCommittedAsync(TestContexts.Default, reads => ExchangeRates.Lookup(company ?? Company, currency, date, null, reads)).GetAwaiter().GetResult();
            if (!lookup.Found)
            {
                unusable.Add((currency, lookup.Error!.Code));
                continue;
            }

            foreach (var (item, open) in candidates.Where(c => c.Item.Item.Currency == currency).OrderBy(c => c.Item.Item.DocumentNo, StringComparer.Ordinal))
            {
                var revalued = decimal.Round(open.Remaining * lookup.Rate, 2, MidpointRounding.AwayFromZero);
                var difference = revalued - open.RemainingAccounting;
                if (difference != 0m)
                {
                    items.Add(new RevaluedItem(item.Item.DocumentNo, item.Item.Party, item.Item.Account, currency, open.Remaining, open.RemainingAccounting, lookup.Rate, revalued, difference));
                }
            }
        }

        return new OracleRun(items, unusable);
    }

    /// <summary>Fails unless the outcome of <c>revaluation.post</c> on <paramref name="date"/> (simulated or executed) is what the oracle says.</summary>
    public static void AssertAgreesWithOracle(ExecutionResult result, OracleRun oracle, DateOnly date, string because)
    {
        if (oracle.Unusable.Count > 0)
        {
            Assert.False(result.Succeeded, $"{because}: {date} must be refused for {Json(oracle.Unusable)}, but it posted {Json(result.Events)}");
            Assert.Equal(oracle.Unusable.Select(u => u.Code).ToArray(), result.Errors.Select(e => e.Code).ToArray());
            return;
        }

        if (oracle.Items.Count == 0)
        {
            Assert.Equal([LedgerErrors.NothingToRevalue], result.Errors.Select(e => e.Code).ToArray());
            return;
        }

        Assert.True(result.Succeeded, $"{because}: {date} must revalue {Json(oracle.Items)}, but got {Json(result.Errors)}");
        var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<RevaluationPosted>());
        Assert.Equal(Json(oracle.Items), Json(posted.Items));
        Assert.Equal((oracle.Gains, oracle.Losses), (posted.Gains, posted.Losses));
    }

    /// <summary>The distinct streams of a result's read set, as text.</summary>
    public static string[] ReadStreams(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    public static RevaluedItem[] OrderedAsLines(params RevaluedItem[] items) =>
        [.. items.OrderBy(i => i.Currency, StringComparer.Ordinal).ThenBy(i => i.DocumentNo, StringComparer.Ordinal)];
}
