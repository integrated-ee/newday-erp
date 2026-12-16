using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The givens of the #787 erratum of docs/specs/slice-3/bank.md (B110–B128): statement BIG of LHV (5,000 lines, line i
/// booked 1 Nov + (i mod 30) days, +1.00 for even i and −0.50 for odd i, bank reference <c>R{i}</c>), the parts the
/// spec's splitting rule gives (a test oracle written from the rules, independent of <see cref="BankStatementParts"/>),
/// camt.053 files of statements, and reads of the bank account's statement balance.
/// </summary>
public static class BankPartsTestData
{
    /// <summary>BIG's statement id.</summary>
    public const string BigId = "LHV-BIG-1";

    /// <summary>BIG's lines.</summary>
    public const int BigLines = 5000;

    /// <summary>C of the spec: the cap, as a literal so a wrong constant is caught.</summary>
    public const int Cap = 500;

    public static string Inv(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>The id of part <paramref name="j"/> of <paramref name="statementId"/>: <c>{statement id}~{j}</c>.</summary>
    public static string PartId(string statementId, int j) => Inv($"{statementId}~{j}");

    /// <summary>Line <paramref name="i"/> of BIG (from 1); <paramref name="prefix"/> names its bank reference.</summary>
    public static BankStatementLine BigLine(int i, string prefix = "R") =>
        new(Nov1.AddDays(i % 30), i % 2 == 0 ? 1.00m : -0.50m, null, Inv($"{prefix}{i}"));

    /// <summary>
    /// BIG (or a statement built like it): 1–30 Nov, opening 0.00, <paramref name="lines"/> lines, closing the sum of the
    /// unchanged lines (1,250.00 for 5,000) unless <paramref name="closing"/> is given; <paramref name="change"/> changes
    /// line i after it is built (the closing stays the unchanged one, as the spec's variants of BIG say).
    /// </summary>
    public static BankStatementData Big(string id = BigId, int lines = BigLines, Func<int, BankStatementLine, BankStatementLine>? change = null, decimal? closing = null, string prefix = "R")
    {
        var plain = Enumerable.Range(1, lines).Select(i => BigLine(i, prefix)).ToArray();
        var changed = change is null ? plain : [.. plain.Select((l, index) => change(index + 1, l))];
        return new BankStatementData(LhvIban, id, Nov1, Nov30, Eur, 0m, closing ?? plain.Sum(l => l.Amount), changed);
    }

    /// <summary>A statement of LHV from the given lines: opening <paramref name="opening"/>, closing opening + lines.</summary>
    public static BankStatementData Data(string id, DateOnly from, DateOnly to, decimal opening, IReadOnlyList<BankStatementLine> lines) =>
        new(LhvIban, id, from, to, Eur, opening, opening + lines.Sum(l => l.Amount), lines);

    /// <summary>
    /// The parts the spec's rule gives (bank.md "The split helper"): one part, the statement itself, at most 500 lines;
    /// otherwise k = ⌈n / 500⌉ parts, part j with lines 500(j − 1) + 1 to min(500j, n), id <c>{id}~{j}</c>, the file's IBAN
    /// and currency, opening the previous part's closing (the file's for part 1), closing its opening plus its lines, from
    /// date the file's for part 1 and otherwise its earliest booking date, to date the file's for part k and otherwise its
    /// latest booking date.
    /// </summary>
    public static IReadOnlyList<BankStatementData> ExpectedParts(BankStatementData statement)
    {
        if (statement.Lines.Count <= Cap)
        {
            return [statement];
        }

        var k = (statement.Lines.Count + Cap - 1) / Cap;
        var parts = new List<BankStatementData>(k);
        var opening = statement.OpeningBalance;
        for (var j = 1; j <= k; j++)
        {
            var lines = statement.Lines.Skip(Cap * (j - 1)).Take(Cap).ToArray();
            var closing = opening + lines.Sum(l => l.Amount);
            var from = j == 1 ? statement.FromDate : lines.Min(l => l.BookingDate);
            var to = j == k ? statement.ToDate : lines.Max(l => l.BookingDate);
            parts.Add(new BankStatementData(statement.Iban, PartId(statement.StatementId, j), from, to, statement.Currency, opening, closing, lines));
            opening = closing;
        }

        return parts;
    }

    /// <summary><c>bank-statement.import</c> of <paramref name="statement"/> for LHV (unless given).</summary>
    public static ImportBankStatement Import(BankStatementData statement, string bankAccount = Lhv, Guid? commandId = null) =>
        new(commandId ?? Id(), bankAccount, statement.Iban, statement.StatementId, statement.FromDate, statement.ToDate, statement.Currency, statement.OpeningBalance, statement.ClosingBalance, statement.Lines);

    /// <summary>A statement as text, to compare records that hold lists.</summary>
    public static string Same(BankStatementData statement) => Json(statement);

    public static string Same(IEnumerable<BankStatementData> statements) => Json(statements.ToArray());

    /// <summary>True when <paramref name="text"/> names <paramref name="id"/> as a whole (<c>X~1</c> is not named by <c>X~10</c>).</summary>
    public static bool Names(string? text, string id) => text is not null && Regex.IsMatch(text, Regex.Escape(id) + "(?![0-9])");

    // --- camt.053 ---------------------------------------------------------------------------------------------------

    private static string Amount(decimal amount) => Math.Abs(amount).ToString("0.00##", CultureInfo.InvariantCulture);

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A camt.053.001.02 file of <paramref name="statements"/> in order. Lines carry a booking date, an amount and a bank
    /// reference only (what BIG's lines have).
    /// </summary>
    public static byte[] Camt(params BankStatementData[] statements)
    {
        var xml = new StringBuilder();
        xml.Append("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>MSG-787</MsgId><CreDtTm>2026-12-16T06:00:00</CreDtTm></GrpHdr>

            """);
        foreach (var s in statements)
        {
            xml.Append(CultureInfo.InvariantCulture, $"""
                    <Stmt>
                      <Id>{s.StatementId}</Id>
                      <FrToDt><FrDtTm>{Day(s.FromDate)}T00:00:00</FrDtTm><ToDtTm>{Day(s.ToDate)}T23:59:59</ToDtTm></FrToDt>
                      <Acct><Id><IBAN>{s.Iban}</IBAN></Id><Ccy>{s.Currency}</Ccy></Acct>
                      <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="{s.Currency}">{Amount(s.OpeningBalance)}</Amt><CdtDbtInd>{(s.OpeningBalance < 0 ? "DBIT" : "CRDT")}</CdtDbtInd><Dt><Dt>{Day(s.FromDate)}</Dt></Dt></Bal>
                      <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="{s.Currency}">{Amount(s.ClosingBalance)}</Amt><CdtDbtInd>{(s.ClosingBalance < 0 ? "DBIT" : "CRDT")}</CdtDbtInd><Dt><Dt>{Day(s.ToDate)}</Dt></Dt></Bal>

                """);
            foreach (var l in s.Lines)
            {
                Assert.True(l.ValueDate is null && l.EndToEndId is null && l.CounterpartyName is null && l.CounterpartyIban is null && l.Reference is null && l.RemittanceText is null, "Camt writes a booking date, an amount and a bank reference only.");
                xml.Append(CultureInfo.InvariantCulture, $"""      <Ntry><Amt Ccy="{s.Currency}">{Amount(l.Amount)}</Amt><CdtDbtInd>{(l.Amount < 0 ? "DBIT" : "CRDT")}</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>{Day(l.BookingDate)}</Dt></BookgDt><AcctSvcrRef>{l.BankReference}</AcctSvcrRef></Ntry>""");
                xml.Append('\n');
            }

            xml.Append("    </Stmt>\n");
        }

        xml.Append("  </BkToCstmrStmt>\n</Document>\n");
        var bytes = Encoding.UTF8.GetBytes(xml.ToString());

        // The file reads back as exactly these statements, so the route sees what the test means.
        var read = new Camt053Format().Read(bytes);
        Assert.True(read.Succeeded, Json(read.Error));
        Assert.Equal(Same(statements), Same(read.Statements));
        return bytes;
    }

    /// <summary><c>sha256:</c> and the lowercase hex SHA-256 of <paramref name="bytes"/>: a file's content hash.</summary>
    public static string FileHash(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    // --- state ------------------------------------------------------------------------------------------------------

    public static BankStatementState? StatementOf(InMemoryKernel kernel, string statementId) =>
        kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, statementId));

    public static BankEntryImported[] EntriesImported(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<BankEntryImported>()];

    /// <summary>Every entry of LHV as it stands now, one per entry id.</summary>
    public static BankEntryState[] EntryStates(InMemoryKernel kernel) =>
        [.. EntriesImported(kernel).Select(e => e.EntryId).Distinct().Select(id => Entry(kernel, id))];

    /// <summary>
    /// LHV's statement balance by every read that shows it (bank.md "The bank account's statement balance"): the
    /// <c>bank-account.list</c> row, the bank account record and the home key figures' latest statement on
    /// <paramref name="asOf"/>.
    /// </summary>
    public static async Task<(DateOnly? ListDate, decimal? List, DateOnly? RecordDate, decimal? Record, string? FiguresStatement, decimal? Figures)> StatementBalanceAsync(InMemoryKernel kernel, DateOnly asOf)
    {
        var row = Assert.Single(await BankReads.AllAsync<BankAccountListRow>(kernel, BankReadNames.AccountList), r => r.Code == Lhv);
        var view = Assert.IsType<BankAccountView>((await BankReads.ReadAsync(kernel, BankReadNames.Account, Lhv))?.Values);
        var latest = await BankAccountFigures.LatestStatementAsync(BankWebTestData.Scope(kernel), Lhv, asOf, Ct);
        return (row.StatementDate, row.StatementBalance, view.StatementDate, view.StatementBalance, latest?.StatementId, latest?.ClosingBalance);
    }

    /// <summary>Asserts LHV's statement balance is <paramref name="balance"/> on <paramref name="date"/>, from <paramref name="statementId"/>, by every read.</summary>
    public static async Task AssertStatementBalanceAsync(InMemoryKernel kernel, DateOnly date, decimal balance, string statementId)
    {
        var read = await StatementBalanceAsync(kernel, date);
        Assert.Equal(((DateOnly?)date, (decimal?)balance), (read.ListDate, read.List));
        Assert.Equal(((DateOnly?)date, (decimal?)balance), (read.RecordDate, read.Record));
        Assert.Equal((statementId, (decimal?)balance), (read.FiguresStatement, read.Figures));
    }
}

/// <summary>
/// The real host (<c>NewDayHost</c>, its routes and their handlers) on an in-memory kernel with the bank givens (company,
/// pack, LHV), P signed in on the web (a person over REST, no reason needed), the blob store in a temporary folder, and
/// optionally the upload's internal test seam between parts (<see cref="IStatementUploadPartHook"/>). It counts the
/// requests in flight, so a test can wait until an aborted upload has stopped on the server.
/// </summary>
internal sealed class BankUploadHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _blobRoot;
    private int _inFlight;

    private BankUploadHost(WebApplication app, InMemoryKernel kernel, string blobRoot)
    {
        _app = app;
        Kernel = kernel;
        _blobRoot = blobRoot;
    }

    public InMemoryKernel Kernel { get; }

    /// <summary>The test client; made once the host has started.</summary>
    public HttpClient Client => _client ??= _app.GetTestClient();

    private HttpClient? _client;

    /// <param name="given">More givens on the kernel before the host starts (e.g. <see cref="InMemoryKernel.Seed"/>).</param>
    /// <param name="hook">The test seam between parts, or null.</param>
    /// <param name="wrap">Wraps the kernel the host runs commands on (e.g. <see cref="ThrowingKernel"/>), or null.</param>
    public static async Task<BankUploadHost> StartAsync(Action<InMemoryKernel>? given = null, IStatementUploadPartHook? hook = null, Func<InMemoryKernel, IKernel>? wrap = null)
    {
        var modules = AllModules();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        Given(kernel, P, NewCompany(), ApplyPack(), NewLhv());
        given?.Invoke(kernel);
        var blobRoot = Path.Combine(Path.GetTempPath(), "newday-787-" + Guid.NewGuid().ToString("N"));
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", "--Storage:BlobRoot=" + blobRoot], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(wrap is null ? kernel : wrap(kernel));
        builder.Services.AddSingleton<ICallerContext>(new PersonCaller());
        if (hook is not null)
        {
            builder.Services.AddSingleton(hook);
        }

        var app = builder.Build();
        BankUploadHost? host = null;
        app.Use(async (context, next) =>
        {
            Interlocked.Increment(ref host!._inFlight);
            try
            {
                await next(context);
            }
            finally
            {
                Interlocked.Decrement(ref host!._inFlight);
            }
        });
        app.MapNewDay();
        host = new BankUploadHost(app, kernel, blobRoot);
        await app.StartAsync(Ct);
        return host;
    }

    /// <summary>Waits (at most 60 s) until no request is in flight on the server: an aborted upload has stopped.</summary>
    public async Task IdleAsync()
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (Volatile.Read(ref _inFlight) > 0)
        {
            Assert.True(DateTime.UtcNow < until, "A request was still running on the server after 60 s.");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary><c>POST /bank/statements</c> (with <c>?simulate=true</c> when asked) of <paramref name="file"/>.</summary>
    public async Task<HttpResponseMessage> PostAsync(byte[] file, bool simulate = false, CancellationToken? cancellationToken = null)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");
        return await Client.PostAsync(simulate ? "/bank/statements?simulate=true" : "/bank/statements", content, cancellationToken ?? Ct);
    }

    /// <summary>An upload that must answer 200; its body.</summary>
    public async Task<JsonObject> UploadAsync(byte[] file, bool simulate = false)
    {
        using var response = await PostAsync(file, simulate);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST /bank/statements must answer 200; got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>A GET that must answer 200; its body.</summary>
    public async Task<JsonNode> GetAsync(string path)
    {
        using var response = await Client.GetAsync(path, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>A command over <c>POST /commands/{name}</c>; its body.</summary>
    public async Task<JsonObject> CommandAsync(string name, JsonObject body)
    {
        using var response = await Client.PostAsync("/commands/" + name, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"POST /commands/{name} answered {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!.AsObject();
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        await _app.DisposeAsync();
        try
        {
            if (Directory.Exists(_blobRoot))
            {
                Directory.Delete(_blobRoot, recursive: true);
            }
        }
        catch (IOException)
        {
            // A temporary folder; the OS cleans it up.
        }
    }

    /// <summary>P on the web app: a person over REST, signed in a minute ago, with no reason of its own.</summary>
    private sealed class PersonCaller : ICallerContext
    {
        public ValueTask<Caller?> ResolveAsync(HttpContext http, ApiSurface surface, CancellationToken cancellationToken) =>
            ValueTask.FromResult<Caller?>(new Caller(TestContexts.WithoutReason(P), new HashSet<string>(StringComparer.Ordinal)) { Surface = surface });
    }
}

/// <summary>The upload's result for one statement or part, read from the response.</summary>
public sealed record UploadResult(string? StatementId, string? Iban, string? BankAccount, Guid? CommandId, bool? Committed, IReadOnlyList<JsonObject> Errors, string? ContentHash, JsonObject? Preview)
{
    public static UploadResult Of(JsonNode? node)
    {
        var o = node!.AsObject();
        var commandId = (string?)o["commandId"];
        return new UploadResult(
            (string?)o["statementId"],
            (string?)o["iban"],
            (string?)o["bankAccount"],
            commandId is null ? null : Guid.Parse(commandId),
            (bool?)o["committed"],
            [.. (o["errors"]?.AsArray() ?? []).Select(e => e!.AsObject())],
            (string?)o["contentHash"],
            o["preview"] as JsonObject);
    }

    public static UploadResult[] All(JsonObject response) => [.. response["statements"]!.AsArray().Select(Of)];

    /// <summary>(code, field) of each error.</summary>
    public (string? Code, string? Field)[] Codes => [.. Errors.Select(e => ((string?)e["code"], (string?)e["field"]))];

    /// <summary>The error with <paramref name="code"/>; fails unless there is exactly one.</summary>
    public JsonObject Error(string code) => Assert.Single(Errors, e => (string?)e["code"] == code);
}
