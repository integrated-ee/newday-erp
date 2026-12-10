using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.Localization.EU.Tests;

/// <summary>ECB reference rate documents in the published format, for tests only. No test reads the real ECB.</summary>
public static class EcbFeeds
{
    /// <summary>The fake daily feed URL the tests give the source.</summary>
    public static readonly Uri FakeDaily = new("https://ecb.test/stats/eurofxref/eurofxref-daily.xml");

    /// <summary>The fake 90-day feed URL.</summary>
    public static readonly Uri FakeNinetyDay = new("https://ecb.test/stats/eurofxref/eurofxref-hist-90d.xml");

    /// <summary>One day's cube: the rates in the order given.</summary>
    public static string Day(string date, params (string Currency, string Rate)[] rates) =>
        $"<Cube time='{date}'>" + string.Concat(rates.Select(r => $"<Cube currency='{r.Currency}' rate='{r.Rate}'/>")) + "</Cube>";

    /// <summary>A whole document around the given day cubes.</summary>
    public static string Document(params string[] days) =>
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
          <gesmes:subject>Reference rates</gesmes:subject>
          <gesmes:Sender><gesmes:name>European Central Bank</gesmes:name></gesmes:Sender>
          <Cube>
        """ + string.Concat(days) + """
          </Cube>
        </gesmes:Envelope>
        """;

    /// <summary>The daily feed of Thursday 5 Nov 2026 of spec X50.</summary>
    public static string DailyNov5 { get; } = Document(Day("2026-11-05", ("USD", "1.1590"), ("JPY", "176.12"), ("GBP", "0.8750")));

    /// <summary>The daily feed of Friday 6 Nov 2026.</summary>
    public static string DailyNov6 { get; } = Document(Day("2026-11-06", ("USD", "1.1600"), ("JPY", "176.50"), ("GBP", "0.8760")));

    /// <summary>A 90-day feed, newest first as the ECB publishes it: 9, 6, 5 and 4 Nov 2026.</summary>
    public static string NinetyDay { get; } = Document(
        Day("2026-11-09", ("USD", "1.1610"), ("GBP", "0.8770")),
        Day("2026-11-06", ("USD", "1.1600"), ("GBP", "0.8760")),
        Day("2026-11-05", ("USD", "1.1590"), ("GBP", "0.8750")),
        Day("2026-11-04", ("USD", "1.1580"), ("GBP", "0.8740")));

    /// <summary>UTF-8 bytes of a document.</summary>
    public static byte[] Bytes(string xml) => Encoding.UTF8.GetBytes(xml);

    /// <summary>The content hash spec §5 records: <c>sha256:</c> and the lowercase hex SHA-256 of the bytes.</summary>
    public static string Hash(string xml) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Bytes(xml)));
}

/// <summary>A local HTTP fake: answers the configured URLs, records every request, and fails the test on any other host.</summary>
public sealed class FakeEcbHandler : HttpMessageHandler
{
    private readonly Dictionary<Uri, Func<HttpResponseMessage>> _answers = [];
    private readonly List<Uri> _requests = [];

    /// <summary>Every URL asked for, in order.</summary>
    public IReadOnlyList<Uri> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Answers <paramref name="url"/> with a 200 and the document.</summary>
    public FakeEcbHandler Serve(Uri url, string xml)
    {
        _answers[url] = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(EcbFeeds.Bytes(xml)) };
        return this;
    }

    /// <summary>Answers <paramref name="url"/> with a status code and no document.</summary>
    public FakeEcbHandler Fail(Uri url, HttpStatusCode status)
    {
        _answers[url] = () => new HttpResponseMessage(status);
        return this;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!;
        lock (_requests)
        {
            _requests.Add(url);
        }

        Assert.Equal("ecb.test", url.Host);
        return Task.FromResult(_answers.TryGetValue(url, out var answer) ? answer() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
