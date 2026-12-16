using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpUploadKit;

namespace NewDay.Host.Tests;

/// <summary>
/// The #787 erratum of docs/specs/slice-3/bank.md (decision 28) on the real host with identity and the PostgreSQL kernel
/// (needs Docker): B126, an agent's <c>bank_statement_import</c> of BIG gets the cap's refusal with the splitting rule and
/// its <c>upload_bank_statement</c> imports BIG in ten parts; B127, two uploads of BIG at once commit each part exactly once.
/// The uploads hold the process's upload slots and the MCP large-request gate's, so the class runs with
/// <see cref="UploadSlotsGroup"/>.
/// </summary>
[Collection(nameof(UploadSlotsGroup))]
public sealed class BankLineCapHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string PersonScopes = "openid setup.admin payment.post";

    private const string AgentScopes = "openid payment.post";

    private const string Lhv = "LHV";

    private const string LhvIban = "EE367700771000000001";

    private const string BigId = "LHV-BIG-1";

    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static CompanyId Company => new(Demo);

    private static string PartId(int j) => string.Create(CultureInfo.InvariantCulture, $"{BigId}~{j}");

    private static string[] PartIds => [.. Enumerable.Range(1, 10).Select(PartId)];

    /// <summary>BIG's line i: booked 1 Nov + (i mod 30) days, +1.00 for even i and −0.50 for odd i, bank reference R{i}.</summary>
    private static (DateOnly Date, decimal Amount, string Reference) Line(int i) =>
        (Nov1.AddDays(i % 30), i % 2 == 0 ? 1.00m : -0.50m, string.Create(CultureInfo.InvariantCulture, $"R{i}"));

    /// <summary>BIG as a camt.053.001.02 file: LHV, 1–30 Nov, opening 0.00, closing 1,250.00, 5,000 lines.</summary>
    private static byte[] BigFile()
    {
        var xml = new StringBuilder();
        xml.Append(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>MSG-787-BIG</MsgId><CreDtTm>2026-12-01T06:00:00</CreDtTm></GrpHdr>
                <Stmt>
                  <Id>{BigId}</Id>
                  <FrToDt><FrDtTm>2026-11-01T00:00:00</FrDtTm><ToDtTm>2026-11-30T23:59:59</ToDtTm></FrToDt>
                  <Acct><Id><IBAN>{LhvIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
                  <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">0.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-01</Dt></Dt></Bal>
                  <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">1250.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-30</Dt></Dt></Bal>

            """);
        for (var i = 1; i <= 5000; i++)
        {
            var (date, amount, reference) = Line(i);
            xml.Append(CultureInfo.InvariantCulture, $"""      <Ntry><Amt Ccy="EUR">{Math.Abs(amount):0.00}</Amt><CdtDbtInd>{(amount < 0 ? "DBIT" : "CRDT")}</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>{date:yyyy-MM-dd}</Dt></BookgDt><AcctSvcrRef>{reference}</AcctSvcrRef></Ntry>""");
            xml.Append('\n');
        }

        xml.Append("    </Stmt>\n  </BkToCstmrStmt>\n</Document>\n");
        return Encoding.UTF8.GetBytes(xml.ToString());
    }

    private sealed record World(IdentityTestHost Host, PostgresKernel Kernel, string Database, string P, string G) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private async Task<World> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            database,
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: ["Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-787-host-" + Guid.NewGuid().ToString("N"))]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), Lhv, "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));
            var p = (await host.SignInWebAsync(DevTenant.Admin, PersonScopes)).RequireAccessToken();
            var g = (await host.SignInMcpAsync(DevTenant.Admin, AgentScopes)).RequireAccessToken();
            return new World(host, kernel, database, p, g);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<long[]> EntryEventsAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*), count(DISTINCT key) FROM event WHERE contract_name = 'bank.entry-imported'", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return [reader.GetInt64(0), reader.GetInt64(1)];
    }

    private static async Task<JsonArray> StatementsAsync(World world) =>
        Arr(await OkAsync(world.Host, "/queries/bank-statement.list", world.P, DemoId));

    private static async Task<JsonObject> LhvRowAsync(World world) =>
        Find(await OkAsync(world.Host, "/queries/bank-account.list", world.P, DemoId), "code", Lhv);

    // ---- B126 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B126_an_agents_bank_statement_import_of_BIG_gets_the_cap_and_its_upload_of_BIGs_file_imports_ten_parts()
    {
        // [SCENARIO] B126
        await using var world = await StartAsync();
        await using var mcp = await ConnectAsync(world.Host.App, world.G, DemoId);
        var lines = new JsonArray();
        for (var i = 1; i <= 5000; i++)
        {
            var (date, amount, reference) = Line(i);
            lines.Add(new JsonObject { ["bookingDate"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["amount"] = amount, ["bankReference"] = reference });
        }

        var import = await CallAsync(mcp, "bank_statement_import", Because(new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["bankAccount"] = Lhv,
            ["iban"] = LhvIban,
            ["statementId"] = BigId,
            ["fromDate"] = "2026-11-01",
            ["toDate"] = "2026-11-30",
            ["currency"] = "EUR",
            ["openingBalance"] = 0m,
            ["closingBalance"] = 1250.00m,
            ["lines"] = lines,
        }));

        var error = SingleError(import, "bank_statement_import of BIG");
        Assert.Equal((BankErrors.StatementTooManyLines, "lines", "document-max-lines"), Triple(error));
        Assert.Equal("500", Str(error["args"]?["max"]));
        Assert.Equal("bank-statement.import", Str(error["suggestion"]?["command"]));
        Assert.StartsWith("Import it in parts of at most 500 lines", Str(error["suggestion"]?["reason"]), StringComparison.Ordinal);
        Assert.Contains("POST /bank/statements", Str(error["suggestion"]?["reason"]), StringComparison.Ordinal);
        Assert.Empty(await StatementsAsync(world));

        var file = BigFile();
        var upload = Answered(await CallAsync(mcp, "upload_bank_statement", new JsonObject { ["fileName"] = "big.xml", ["content"] = Convert.ToBase64String(file), ["reason"] = "November statement" }), "upload_bank_statement of BIG");

        var results = Arr(upload["statements"]).Select(Obj).ToArray();
        Assert.Equal(PartIds, results.Select(r => Str(r["statementId"])));
        Assert.All(results, r => Assert.Equal((Lhv, (bool?)true), (Str(r["bankAccount"]), (bool?)r["committed"])));
        Assert.All(results, r => Assert.Empty(Arr(r["errors"])));
        Assert.Equal(10, (await StatementsAsync(world)).Count);
        Assert.Equal(new long[] { 5000, 5000 }, await EntryEventsAsync(world.Database));
        var row = await LhvRowAsync(world);
        Assert.Equal(("2026-11-30", 1250.00m), (Str(row["statementDate"]), Dec(row["statementBalance"])));
    }

    // ---- B127 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B127_two_uploads_of_BIG_at_once_commit_each_part_exactly_once_and_uploading_again_completes_it()
    {
        // [SCENARIO] B127
        await using var world = await StartAsync();
        var file = BigFile();

        async Task<JsonObject[]> UploadAsync()
        {
            using var response = await RestUploadAsync(world.Host.Client, "/bank/statements", world.P, file, "big.xml", "application/xml");
            return [.. Arr((await BodyAsync(response, HttpStatusCode.OK, "an upload of BIG"))["statements"]).Select(Obj)];
        }

        var both = await Task.WhenAll(UploadAsync(), UploadAsync());

        foreach (var results in both)
        {
            Assert.InRange(results.Length, 1, 10);
            Assert.Equal(PartIds.Take(results.Length), results.Select(r => Str(r["statementId"])));

            // Every result but the last is committed or refused as a duplicate (the other upload committed it); a response
            // with fewer than ten results ends with the part whose run failed (e.g. a KernelConflictException after the
            // kernel's retries), which the test accepts.
            var settled = results.Length == 10 ? results : results[..^1];
            Assert.All(settled, r => Assert.True(
                (bool?)r["committed"] == true || Arr(r["errors"]).Select(Obj).Any(e => Str(e["code"]) == BankErrors.StatementDuplicate),
                r.ToJsonString()));
            if (results.Length < 10)
            {
                Assert.False((bool?)results[^1]["committed"]);
                Assert.NotEmpty(Arr(results[^1]["errors"]));
            }
        }

        // Each part is committed by at most one of them, and where both answered for it, the other's is the duplicate with
        // the same content hash.
        for (var j = 0; j < 10; j++)
        {
            var answers = both.Where(r => r.Length > j).Select(r => r[j]).ToArray();
            Assert.True(answers.Count(a => (bool?)a["committed"] == true) <= 1, $"Part {j + 1} committed twice.");
            var committed = answers.SingleOrDefault(a => (bool?)a["committed"] == true);
            foreach (var other in answers.Where(a => (bool?)a["committed"] != true && Arr(a["errors"]).Select(Obj).Any(e => Str(e["code"]) == BankErrors.StatementDuplicate)))
            {
                Assert.NotNull(committed);
                Assert.Equal(Str(committed!["contentHash"]), Str(other["contentHash"]));
            }
        }

        // When one of them went through to the end, every part was committed by exactly one of them.
        if (both.Any(r => r.Length == 10))
        {
            for (var j = 0; j < 10; j++)
            {
                Assert.Equal(1, both.Count(r => r.Length > j && (bool?)r[j]["committed"] == true));
            }
        }

        // Uploading the file again completes it: every part is in the books once.
        var again = await UploadAsync();

        Assert.Equal(PartIds, again.Select(r => Str(r["statementId"])));
        Assert.All(again, r => Assert.True(
            (bool?)r["committed"] == true || Arr(r["errors"]).Select(Obj).Any(e => Str(e["code"]) == BankErrors.StatementDuplicate),
            r.ToJsonString()));
        foreach (var id in PartIds)
        {
            var state = Assert.IsType<BankStatementState>((await world.Kernel.GetStateAsync(Tenant, BankStreams.Statement(Company, Lhv, id), Ct))?.State);
            Assert.Equal((500, false), (state.Statement.LineCount, state.Voided));
        }

        Assert.Equal(new long[] { 5000, 5000 }, await EntryEventsAsync(world.Database));
        var row = await LhvRowAsync(world);
        Assert.Equal(("2026-11-30", 1250.00m), (Str(row["statementDate"]), Dec(row["statementBalance"])));
    }
}
