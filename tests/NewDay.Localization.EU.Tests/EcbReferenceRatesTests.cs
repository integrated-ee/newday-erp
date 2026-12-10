using System.Globalization;
using System.Net;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Localization.EU.Tests.EcbFeeds;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Spec X50–X52 and X58: the ECB reference rates feed is untrusted input read into fields only (date, codes,
/// decimal rates), base EUR, quoted per euro; a malformed document refuses everything. The source reads the
/// daily feed, and the 90-day feed for an older date, through an HTTP client the tests fake locally.
/// </summary>
public sealed class EcbReferenceRatesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static EcbExchangeRateSource Source(FakeEcbHandler handler) => new(new HttpClient(handler), FakeDaily, FakeNinetyDay);

    // --- X50 the daily feed ---------------------------------------------------------------------------------------

    [Fact]
    public void X50_the_daily_feed_is_one_publication_in_euros_with_the_rates_in_document_order()
    {
        var publication = Assert.Single(EcbReferenceRates.Parse(Bytes(DailyNov5), "https://ecb.test/daily"));

        Assert.Equal(("ECB", D("2026-11-05"), "EUR", RateQuotation.UnitsPerBase), (publication.Source, publication.RateDate, publication.BaseCurrency, publication.Quotation));
        Assert.Equal(new[] { ("USD", 1.1590m), ("JPY", 176.12m), ("GBP", 0.8750m) }, publication.Rates.Select(r => (r.Currency, r.Rate)).ToArray());
        Assert.Equal(Hash(DailyNov5), publication.ContentHash);
        Assert.Equal("https://ecb.test/daily", publication.Origin);
    }

    [Fact]
    public void X50_rates_keep_their_published_digits()
    {
        // [SCENARIO] A rate is parsed as an invariant decimal, never through double: 1.1590 stays 1.1590 and a
        // long one keeps every digit.
        var publication = Assert.Single(EcbReferenceRates.Parse(Bytes(Document(Day("2026-11-05", ("HUF", "383.7300"), ("IDR", "18291.47")))), "x"));

        Assert.Equal(new[] { 383.7300m, 18291.47m }, publication.Rates.Select(r => r.Rate).ToArray());
        Assert.Equal("383.7300", publication.Rates[0].Rate.ToString(CultureInfo.InvariantCulture));
    }

    // --- X51 the 90-day feed ----------------------------------------------------------------------------------------

    [Fact]
    public void X51_the_90_day_feed_is_one_publication_per_day_and_the_latest_on_or_before_a_sunday_is_friday()
    {
        var publications = EcbReferenceRates.Parse(Bytes(NinetyDay), "https://ecb.test/90d");

        Assert.Equal(new[] { D("2026-11-09"), D("2026-11-06"), D("2026-11-05"), D("2026-11-04") }, publications.Select(p => p.RateDate).ToArray());
        Assert.All(publications, p => Assert.Equal(Hash(NinetyDay), p.ContentHash));
        Assert.Equal(D("2026-11-06"), EcbReferenceRates.LatestOnOrBefore(publications, D("2026-11-08"))?.RateDate);
        Assert.Equal(D("2026-11-09"), EcbReferenceRates.LatestOnOrBefore(publications.Reverse(), D("2026-11-09"))?.RateDate);
        Assert.Null(EcbReferenceRates.LatestOnOrBefore(publications, D("2026-11-03")));
    }

    // --- X52 malformed documents --------------------------------------------------------------------------------------

    public static TheoryData<string, string> Malformed => new()
    {
        { "a DOCTYPE", """<?xml version="1.0"?><!DOCTYPE lolz [<!ENTITY lol "lol">]><gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref"><Cube><Cube time='2026-11-05'><Cube currency='USD' rate='&lol;'/></Cube></Cube></gesmes:Envelope>""" },
        { "a rate that is not a number", Document(Day("2026-11-05", ("USD", "abc"))) },
        { "a negative rate", Document(Day("2026-11-05", ("USD", "-1"))) },
        { "a zero rate", Document(Day("2026-11-05", ("USD", "0"))) },
        { "a rate with a decimal comma", Document(Day("2026-11-05", ("USD", "1,1590"))) },
        { "a rate in exponent form", Document(Day("2026-11-05", ("USD", "1.159E0"))) },
        { "a lowercase currency", Document(Day("2026-11-05", ("usd", "1.1590"))) },
        { "a currency of four letters", Document(Day("2026-11-05", ("USDX", "1.1590"))) },
        { "a day without a time", Document("<Cube><Cube currency='USD' rate='1.1590'/></Cube>") },
        { "a malformed date", Document(Day("2026-13-05", ("USD", "1.1590"))) },
        { "not XML at all", "<html><body>Service unavailable" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void X52_a_malformed_document_is_refused_as_a_whole(string what, string xml)
    {
        var refused = Assert.Throws<EcbFeedException>(() => EcbReferenceRates.Parse(Bytes(xml), "x"));
        Assert.False(string.IsNullOrWhiteSpace(refused.Message), what);
    }

    [Fact]
    public void X52_one_bad_day_in_the_90_day_feed_refuses_the_whole_feed() =>
        Assert.Throws<EcbFeedException>(() => EcbReferenceRates.Parse(
            Bytes(Document(Day("2026-11-06", ("USD", "1.1600")), Day("2026-11-05", ("USD", "abc")))),
            "x"));

    // --- X58 the source over HTTP, against a local fake --------------------------------------------------------------------

    [Fact]
    public async Task X58_a_date_on_or_after_the_daily_publication_reads_only_the_daily_feed()
    {
        var handler = new FakeEcbHandler().Serve(FakeDaily, DailyNov6).Serve(FakeNinetyDay, NinetyDay);

        var publication = await Source(handler).FetchAsync(D("2026-11-08"), Ct);

        Assert.NotNull(publication);
        Assert.Equal((D("2026-11-06"), "ECB"), (publication.RateDate, publication.Source));
        Assert.Equal(1.1600m, publication.Rates.Single(r => r.Currency == "USD").Rate);
        Assert.Equal(Hash(DailyNov6), publication.ContentHash);
        Assert.Equal(FakeDaily.ToString(), publication.Origin);
        Assert.Equal([FakeDaily], handler.Requests);
    }

    [Fact]
    public async Task X58_an_older_date_reads_the_90_day_feed_too()
    {
        var handler = new FakeEcbHandler().Serve(FakeDaily, DailyNov6).Serve(FakeNinetyDay, NinetyDay);

        var publication = await Source(handler).FetchAsync(D("2026-11-04"), Ct);

        Assert.NotNull(publication);
        Assert.Equal(D("2026-11-04"), publication.RateDate);
        Assert.Equal(1.1580m, publication.Rates.Single(r => r.Currency == "USD").Rate);
        Assert.Equal(Hash(NinetyDay), publication.ContentHash);
        Assert.Equal(FakeNinetyDay.ToString(), publication.Origin);
        Assert.Contains(FakeNinetyDay, handler.Requests);
    }

    [Fact]
    public async Task X58_a_date_older_than_the_90_day_feed_has_no_publication()
    {
        var handler = new FakeEcbHandler().Serve(FakeDaily, DailyNov6).Serve(FakeNinetyDay, NinetyDay);

        Assert.Null(await Source(handler).FetchAsync(D("2026-08-01"), Ct));
    }

    [Fact]
    public async Task X58_an_http_failure_or_a_malformed_feed_throws_from_the_source()
    {
        await Assert.ThrowsAnyAsync<Exception>(() => Source(new FakeEcbHandler().Fail(FakeDaily, HttpStatusCode.ServiceUnavailable)).FetchAsync(D("2026-11-08"), Ct));
        await Assert.ThrowsAsync<EcbFeedException>(() => Source(new FakeEcbHandler().Serve(FakeDaily, "<html>maintenance</html>")).FetchAsync(D("2026-11-08"), Ct));
    }

    [Fact]
    public async Task X58_a_failing_ecb_feed_makes_the_scheduled_import_refused_as_unavailable_not_an_exception()
    {
        // [SCENARIO] X55 with the real source type: the feed answers 503 or garbage; the input turns it into a typed
        // refusal, so the scheduler records a Refused run instead of crashing the worker.
        foreach (var handler in new[] { new FakeEcbHandler().Fail(FakeDaily, HttpStatusCode.ServiceUnavailable), new FakeEcbHandler().Serve(FakeDaily, "not xml") })
        {
            var input = new ExchangeRateImportInput([Source(handler)]);
            var partial = new ImportExchangeRates(Guid.NewGuid(), "ECB", default, null!, null!);

            var result = await input.PrepareAsync(new ScheduledInputRequest(TestContexts.Default, "ecb-rates", 0, new DateTimeOffset(2026, 11, 6, 16, 0, 0, TimeSpan.Zero), D("2026-11-06"), partial), Ct);

            Assert.Null(result.Command);
            Assert.Equal(FinanceErrors.CurrencySourceUnavailable, Assert.Single(result.Errors).Code);
        }
    }

    [Fact]
    public void The_source_code_is_ecb_and_the_default_feeds_are_the_ecbs()
    {
        var source = new EcbExchangeRateSource(new HttpClient(new FakeEcbHandler()));

        Assert.Equal("ECB", source.Code);
        Assert.Equal(new Uri("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"), source.DailyFeed);
        Assert.Equal(new Uri("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-hist-90d.xml"), source.NinetyDayFeed);
    }
}
