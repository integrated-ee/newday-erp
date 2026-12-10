using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// A source of published exchange rates, e.g. a central bank's daily reference rates (spec §5).
/// Fetching is I/O, so a source is used only outside handlers: by <see cref="ExchangeRateImportInput"/>
/// when the scheduler runs <c>currency.import-rates</c>. The rates enter the books only through that
/// command. Country-neutral: localization modules ship the real sources; <see cref="FixedExchangeRateSource"/>
/// is the local default.
/// </summary>
public interface IExchangeRateSource
{
    /// <summary>The source code a schedule's arguments name to use it, e.g. the code a localization gives a central bank's feed.</summary>
    string Code { get; }

    /// <summary>
    /// The source code recorded on the rates it delivers (<see cref="RatePublication.Source"/>); <see cref="Code"/> unless the
    /// source stands in for another, e.g. fixed local rates answering a central bank's code are recorded as <c>fixed</c>.
    /// </summary>
    string RecordedAs => Code;

    /// <summary>The latest publication dated on or before <paramref name="onOrBefore"/>, or null when there is none.</summary>
    /// <param name="onOrBefore">The latest rate date wanted (the occurrence's local date).</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every publication dated after <paramref name="after"/> (every one the source still offers when null) and on or before
    /// <paramref name="onOrBefore"/>, oldest first: what a scheduled import backfills (spec X59). By default only the latest.
    /// </summary>
    /// <param name="after">The latest rate date already stored, or null when none is.</param>
    /// <param name="onOrBefore">The latest rate date wanted.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    async Task<IReadOnlyList<RatePublication>> FetchSinceAsync(DateOnly? after, DateOnly onOrBefore, CancellationToken cancellationToken = default) =>
        await FetchAsync(onOrBefore, cancellationToken).ConfigureAwait(false) is { } latest && (after is null || latest.RateDate > after)
            ? [latest]
            : [];
}

/// <summary>One publication of a rate source: fields only, never free text from the feed (design rule 7).</summary>
/// <param name="Source">The source code.</param>
/// <param name="RateDate">The publication's date.</param>
/// <param name="BaseCurrency">The base currency the rates are quoted against.</param>
/// <param name="Quotation">How the rates are quoted.</param>
/// <param name="Rates">The rates, in the feed's order.</param>
/// <param name="ContentHash">The hash of the bytes the publication was read from, <c>sha256:</c> and lowercase hex.</param>
/// <param name="Origin">Where it was read from: the feed URL, or <c>fixed</c> for <see cref="FixedExchangeRateSource"/>.</param>
public sealed record RatePublication(
    string Source,
    DateOnly RateDate,
    string BaseCurrency,
    RateQuotation Quotation,
    IReadOnlyList<ImportedRate> Rates,
    string ContentHash,
    string Origin);

/// <summary>
/// A source with fixed rates and no network (spec X53): it publishes the same rates on every weekday,
/// so a fetch returns them dated the latest Monday-to-Friday on or before the date. The local default
/// when no real feed is configured, and the source of tests.
/// </summary>
public sealed class FixedExchangeRateSource : IExchangeRateSource
{
    /// <summary>Creates the source.</summary>
    /// <param name="code">The source code it records.</param>
    /// <param name="baseCurrency">The base currency.</param>
    /// <param name="rates">The rates it publishes.</param>
    /// <param name="quotation">How <paramref name="rates"/> are quoted.</param>
    /// <param name="recordedAs">The source code recorded on its rates; <paramref name="code"/> when null (spec X57: fixed rates that answer a real source's code are recorded as <see cref="FixedOrigin"/>).</param>
    public FixedExchangeRateSource(string code, string baseCurrency, IReadOnlyList<ImportedRate> rates, RateQuotation quotation = RateQuotation.UnitsPerBase, string? recordedAs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseCurrency);
        ArgumentNullException.ThrowIfNull(rates);
        Code = code;
        RecordedAs = recordedAs ?? code;
        _baseCurrency = baseCurrency;
        _rates = [.. rates];
        _quotation = quotation;
    }

    private readonly string _baseCurrency;
    private readonly IReadOnlyList<ImportedRate> _rates;
    private readonly RateQuotation _quotation;

    /// <summary>The fixed rates the server uses locally (units per one EUR): USD 1.1600, GBP 0.8700, SEK 11.2000, NOK 11.7000, CHF 0.9400, JPY 177.00.</summary>
    public static IReadOnlyList<ImportedRate> LocalRates { get; } =
    [
        new("USD", 1.1600m),
        new("GBP", 0.8700m),
        new("SEK", 11.2000m),
        new("NOK", 11.7000m),
        new("CHF", 0.9400m),
        new("JPY", 177.00m),
    ];

    /// <inheritdoc />
    public string Code { get; }

    /// <inheritdoc />
    public string RecordedAs { get; }

    /// <inheritdoc />
    public Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default)
    {
        var date = onOrBefore;
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(-1);
        }

        // The "document" is the publication's own fields, so one day's publication always has the same hash.
        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"{RecordedAs}|{date:yyyy-MM-dd}|{_baseCurrency}|{_quotation}");
        foreach (var rate in _rates)
        {
            text.Append(CultureInfo.InvariantCulture, $"|{rate.Currency}={rate.Rate}");
        }

        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        return Task.FromResult<RatePublication?>(new RatePublication(RecordedAs, date, _baseCurrency, _quotation, _rates, hash, FixedOrigin));
    }

    /// <summary>The origin a fixed publication names.</summary>
    public const string FixedOrigin = "fixed";
}

/// <summary>
/// The publication calendars of rate sources, as data (spec §4): the chained slot
/// <c>finance.exchange-rate-calendar</c> answers, for a source code and a date range, the weekdays the
/// source publishes on and its closing days in that range, or null when the source has no calendar
/// (then every rate is taken as given). Localization modules fill it; the core names no source.
/// </summary>
public static class ExchangeRateCalendars
{
    /// <summary>The slot; null until a provider knows the source.</summary>
    public static readonly ProviderSlot<RateCalendarRequest, RateCalendar?> Slot =
        ProviderSlot.Chained<RateCalendarRequest, RateCalendar?>("finance.exchange-rate-calendar", _ => null);
}

/// <summary>A question to <see cref="ExchangeRateCalendars.Slot"/>.</summary>
/// <param name="Source">The source code.</param>
/// <param name="From">The first day of the range.</param>
/// <param name="To">The last day of the range.</param>
public sealed record RateCalendarRequest(string Source, DateOnly From, DateOnly To);

/// <summary>When a source publishes, over the requested range.</summary>
/// <param name="PublishingDays">The weekdays it publishes on.</param>
/// <param name="ClosingDays">The days in the range it does not publish on although they are publishing weekdays.</param>
public sealed record RateCalendar(IReadOnlyList<DayOfWeek> PublishingDays, IReadOnlyList<DateOnly> ClosingDays)
{
    /// <summary>True when the source publishes on <paramref name="date"/>.</summary>
    /// <param name="date">A date in the requested range.</param>
    public bool Publishes(DateOnly date) => PublishingDays.Contains(date.DayOfWeek) && !ClosingDays.Contains(date);
}

/// <summary>
/// The scheduler's <see cref="IScheduledInput"/> of <c>currency.import-rates</c> (spec X21, X54–X55):
/// fetches the latest publication on or before the occurrence's local date from the source the step's
/// arguments name, and fills in the rate date, base currency, quotation and rates. Adds the provenance
/// source <c>exchange-rates</c> <c>{source}:{rate date}</c> with the publication's content hash. Refuses
/// <see cref="FinanceErrors.CurrencySourceUnknown"/> (field <c>steps[i].arguments.source</c>) when no
/// source has the code, and <see cref="FinanceErrors.CurrencySourceUnavailable"/> when the fetch fails or
/// finds no publication.
/// </summary>
public sealed class ExchangeRateImportInput : IScheduledInput
{
    /// <summary>The provenance source kind of a fetched publication.</summary>
    public const string SourceKind = "exchange-rates";

    /// <summary>Creates the input.</summary>
    /// <param name="sources">The registered sources, by their codes.</param>
    public ExchangeRateImportInput(IEnumerable<IExchangeRateSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        foreach (var source in sources)
        {
            ArgumentNullException.ThrowIfNull(source);
            _sources.TryAdd(source.Code, source);
        }
    }

    private readonly Dictionary<string, IExchangeRateSource> _sources = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Command => ContractNameAttribute.Of(typeof(ImportExchangeRates))!;

    /// <inheritdoc />
    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var field = string.Create(CultureInfo.InvariantCulture, $"steps[{request.Step}].arguments");
        if (request.Command is not ImportExchangeRates partial)
        {
            return Refuse(new TypedError(ScheduleErrorCodes.InvalidArguments, $"The step is not {Command}.", field));
        }

        if (partial.Source is null || !_sources.TryGetValue(partial.Source, out var source))
        {
            return Refuse(new TypedError(
                FinanceErrors.CurrencySourceUnknown,
                $"No exchange rate source has the code '{partial.Source}'.",
                field + ".source",
                "source-registered"));
        }

        // Reading the stored rows is the database, not the source: if it fails, the occurrence stays due (an exception)
        // rather than being recorded Refused as if the source were down.
        var stored = await StoredThroughAsync(request, source.RecordedAs, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<RatePublication> publications;
        try
        {
            publications = stored is { } backfill
                ? await source.FetchSinceAsync(backfill.Latest, request.OccurrenceDate, cancellationToken).ConfigureAwait(false)
                : [];
            if (publications.Count == 0 && await source.FetchAsync(request.OccurrenceDate, cancellationToken).ConfigureAwait(false) is { } latest)
            {
                // Nothing new (a holiday, a retry): the latest publication again, which changes nothing.
                publications = [latest];
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The run record is kept for good and shown on screens: a fixed text, never the exception's message (which
            // may carry feed content or internal details).
            return Unavailable(source.Code, "the feed did not answer or was not a rates document");
        }

        if (publications.Count == 0)
        {
            return Unavailable(source.Code, FormattableString.Invariant($"it has no publication on or before {request.OccurrenceDate:yyyy-MM-dd}"));
        }

        // The latest publication follows the import rules (it replaces a manual rate of its date, X33); the backfilled
        // older ones only fill dates a currency has no rate for, never overwriting a rate set by hand (decision 27).
        var ordered = publications.OrderBy(p => p.RateDate).ToArray();
        var commands = ordered
            .Select((p, i) => partial with
            {
                Source = p.Source,
                RateDate = p.RateDate,
                BaseCurrency = p.BaseCurrency,
                Quotation = p.Quotation,
                Rates = [.. p.Rates],
                FillMissingOnly = i < ordered.Length - 1,
            })
            .ToArray();
        var references = publications
            .OrderBy(p => p.RateDate)
            .Select(p => new SourceReference(SourceKind, FormattableString.Invariant($"{p.Source}:{p.RateDate:yyyy-MM-dd}"), p.ContentHash, p.Origin))
            .ToArray();
        return new ScheduledInputResult(commands[^1], [], references, commands[..^1]);

        ScheduledInputResult Unavailable(string code, string why) => Refuse(new TypedError(
            FinanceErrors.CurrencySourceUnavailable,
            $"The exchange rate source {code} could not be read: {why}.",
            field + ".source",
            "source-available"));
    }

    private static ScheduledInputResult Refuse(TypedError error) => new(null, [error]);

    /// <summary>
    /// What the company already has from the source, to backfill after it (spec X59): null without state or without
    /// currencies (then only the latest publication); otherwise the latest stored rate date from the source, or null
    /// within the result when it has none yet (then everything the source still offers).
    /// </summary>
    private static async Task<(DateOnly? Latest, bool Any)?> StoredThroughAsync(ScheduledInputRequest request, string recordedAs, CancellationToken cancellationToken)
    {
        if (request.State is not { } state)
        {
            return null;
        }

        var prefix = request.Context.Company.Value.ToString("D") + ":";
        var currencies = new List<CurrencyState>();
        string? after = null;
        while (true)
        {
            var page = await state.ListStatesAsync(request.Context.Tenant, FinanceStreams.CurrencyCategory, prefix, after, 200, cancellationToken).ConfigureAwait(false);
            currencies.AddRange(page.Select(r => r.State).OfType<CurrencyState>());
            if (page.Count < 200)
            {
                break;
            }

            after = page[^1].Stream.Key;
        }

        if (currencies.Count == 0)
        {
            return null;
        }

        var dates = currencies.SelectMany(c => c.Rates).Where(r => string.Equals(r.Source, recordedAs, StringComparison.Ordinal)).Select(r => r.ValidFrom).ToArray();
        return (dates.Length == 0 ? null : dates.Max(), true);
    }
}
