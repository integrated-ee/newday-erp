using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EU;

/// <summary>
/// Reads the ECB euro foreign exchange reference rates XML (<c>eurofxref-daily.xml</c> and
/// <c>eurofxref-hist-90d.xml</c>) into publications (spec X50–X52): fields only (date, currency codes,
/// decimal rates), base EUR, quoted as units per one euro. Untrusted input: DTDs are prohibited, and a
/// malformed date, currency code (not three uppercase letters) or rate (not a positive invariant decimal)
/// refuses the whole document with <see cref="EcbFeedException"/>.
/// </summary>
public static partial class EcbReferenceRates
{
    /// <summary>The source code of the ECB reference rates.</summary>
    public const string SourceCode = "ECB";

    /// <summary>The ECB's daily feed.</summary>
    public static readonly Uri DailyFeed = new("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml");

    /// <summary>The ECB's feed of the last 90 days.</summary>
    public static readonly Uri NinetyDayFeed = new("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-hist-90d.xml");

    /// <summary>The publications in a feed document, in document order.</summary>
    /// <param name="xml">The document's bytes.</param>
    /// <param name="origin">Where they were read from (recorded as <see cref="RatePublication.Origin"/>).</param>
    /// <exception cref="EcbFeedException">The document is not a well-formed reference rates feed.</exception>
    public static IReadOnlyList<RatePublication> Parse(ReadOnlySpan<byte> xml, string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var bytes = xml.ToArray();
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        XDocument document;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true });
            document = XDocument.Load(reader, LoadOptions.None);
        }
        catch (XmlException e)
        {
            throw new EcbFeedException($"The feed is not well-formed XML (or has a DTD): {e.Message}", e);
        }

        var cubes = document.Descendants().Where(e => e.Name.LocalName == "Cube").ToArray();
        if (cubes.FirstOrDefault(c => c.Attribute("currency") is not null && c.Parent?.Attribute("time") is null) is not null)
        {
            throw new EcbFeedException("A rate is not inside a day (a Cube with a time).");
        }

        var publications = new List<RatePublication>();
        foreach (var day in cubes.Where(c => c.Attribute("time") is not null))
        {
            var time = day.Attribute("time")!.Value;
            if (!DateOnly.TryParseExact(time, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new EcbFeedException($"'{time}' is not a date (yyyy-MM-dd).");
            }

            var rates = new List<ImportedRate>();
            foreach (var cube in day.Elements().Where(e => e.Name.LocalName == "Cube"))
            {
                var currency = cube.Attribute("currency")?.Value;
                var rate = cube.Attribute("rate")?.Value;
                if (currency is null || !CurrencyPattern().IsMatch(currency))
                {
                    throw new EcbFeedException($"'{currency}' on {time} is not a currency code (three uppercase letters).");
                }

                if (rate is null || !RatePattern().IsMatch(rate)
                    || !decimal.TryParse(rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0m)
                {
                    throw new EcbFeedException($"The {currency} rate '{rate}' on {time} is not a positive decimal number.");
                }

                if (rates.Any(r => r.Currency == currency))
                {
                    throw new EcbFeedException($"{currency} is listed twice on {time}.");
                }

                rates.Add(new ImportedRate(currency, value));
            }

            if (rates.Count == 0)
            {
                throw new EcbFeedException($"The day {time} has no rates.");
            }

            publications.Add(new RatePublication(SourceCode, date, "EUR", RateQuotation.UnitsPerBase, rates, hash, origin));
        }

        return publications.Count > 0 ? publications : throw new EcbFeedException("The document has no reference rates.");
    }

    /// <summary>The latest publication dated on or before <paramref name="date"/>, or null.</summary>
    /// <param name="publications">Publications in any order.</param>
    /// <param name="date">The date.</param>
    public static RatePublication? LatestOnOrBefore(IEnumerable<RatePublication> publications, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(publications);
        return publications.Where(p => p.RateDate <= date).MaxBy(p => p.RateDate);
    }

    [GeneratedRegex("^[A-Z]{3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencyPattern();

    [GeneratedRegex("^[0-9]+(\\.[0-9]+)?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex RatePattern();
}

/// <summary>
/// The ECB reference rates as an <see cref="IExchangeRateSource"/> (spec X51, X57): reads the daily feed,
/// and the 90-day feed when the daily publication is newer than the date asked for.
/// </summary>
public sealed class EcbExchangeRateSource : IExchangeRateSource
{
    /// <summary>The largest feed document it reads (the 90-day feed is about 100 KB).</summary>
    public const int MaxDocumentBytes = 4 * 1024 * 1024;

    private readonly Func<HttpClient> _clients;

    /// <summary>Creates the source over one HTTP client.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="dailyFeed">The daily feed URL (default <see cref="EcbReferenceRates.DailyFeed"/>).</param>
    /// <param name="ninetyDayFeed">The 90-day feed URL (default <see cref="EcbReferenceRates.NinetyDayFeed"/>).</param>
    public EcbExchangeRateSource(HttpClient http, Uri? dailyFeed = null, Uri? ninetyDayFeed = null)
        : this(Single(http), dailyFeed, ninetyDayFeed)
    {
    }

    /// <summary>Creates the source over a client factory: a client per fetch (e.g. <c>IHttpClientFactory.CreateClient</c>).</summary>
    /// <param name="clients">Gives the HTTP client of one fetch.</param>
    /// <param name="dailyFeed">The daily feed URL (default <see cref="EcbReferenceRates.DailyFeed"/>).</param>
    /// <param name="ninetyDayFeed">The 90-day feed URL (default <see cref="EcbReferenceRates.NinetyDayFeed"/>).</param>
    public EcbExchangeRateSource(Func<HttpClient> clients, Uri? dailyFeed = null, Uri? ninetyDayFeed = null)
    {
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        DailyFeed = dailyFeed ?? EcbReferenceRates.DailyFeed;
        NinetyDayFeed = ninetyDayFeed ?? EcbReferenceRates.NinetyDayFeed;
    }

    /// <summary>The daily feed it reads.</summary>
    public Uri DailyFeed { get; }

    /// <summary>The 90-day feed it reads for older dates.</summary>
    public Uri NinetyDayFeed { get; }

    /// <inheritdoc />
    public string Code => EcbReferenceRates.SourceCode;

    /// <inheritdoc />
    public async Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default)
    {
        var daily = EcbReferenceRates.LatestOnOrBefore(await ReadAsync(DailyFeed, cancellationToken).ConfigureAwait(false), onOrBefore);
        return daily ?? EcbReferenceRates.LatestOnOrBefore(await ReadAsync(NinetyDayFeed, cancellationToken).ConfigureAwait(false), onOrBefore);
    }

    /// <summary>
    /// The publications after <paramref name="after"/> up to <paramref name="onOrBefore"/>, oldest first (spec X59): the
    /// daily feed when it is enough, the 90-day feed too when a TARGET publishing day between them is missing (or when
    /// nothing is stored yet, which imports the whole 90-day feed).
    /// </summary>
    /// <param name="after">The latest rate date already stored, or null.</param>
    /// <param name="onOrBefore">The latest rate date wanted.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    public async Task<IReadOnlyList<RatePublication>> FetchSinceAsync(DateOnly? after, DateOnly onOrBefore, CancellationToken cancellationToken = default)
    {
        var daily = (await ReadAsync(DailyFeed, cancellationToken).ConfigureAwait(false)).Where(p => p.RateDate <= onOrBefore).ToList();
        var newest = daily.Count == 0 ? (DateOnly?)null : daily.Max(p => p.RateDate);
        var gap = newest is not { } n || after is not { } a || Enumerable.Range(1, Math.Max(0, n.DayNumber - a.DayNumber - 1)).Any(d => TargetCalendar.Publishes(a.AddDays(d)));
        var all = gap
            ? daily.Concat((await ReadAsync(NinetyDayFeed, cancellationToken).ConfigureAwait(false)).Where(p => p.RateDate <= onOrBefore && daily.TrueForAll(x => x.RateDate != p.RateDate)))
            : daily;
        return [.. all.Where(p => after is null || p.RateDate > after).OrderBy(p => p.RateDate)];
    }

    private static Func<HttpClient> Single(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return () => http;
    }

    private async Task<IReadOnlyList<RatePublication>> ReadAsync(Uri feed, CancellationToken cancellationToken)
    {
        using var response = await _clients().GetAsync(feed, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxDocumentBytes)
        {
            throw new EcbFeedException($"The feed {feed} is larger than {MaxDocumentBytes} bytes.");
        }

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxDocumentBytes)
                {
                    throw new EcbFeedException($"The feed {feed} is larger than {MaxDocumentBytes} bytes.");
                }

                buffer.Write(chunk, 0, read);
            }

            return EcbReferenceRates.Parse(buffer.ToArray(), feed.ToString());
        }
    }
}

/// <summary>An ECB feed document could not be read; nothing of it is imported.</summary>
public sealed class EcbFeedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EcbFeedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong with the document.</param>
    public EcbFeedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">What is wrong with the document.</param>
    /// <param name="innerException">The cause.</param>
    public EcbFeedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
