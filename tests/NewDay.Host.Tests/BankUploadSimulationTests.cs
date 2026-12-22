using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/bank-web.md BW60 strengthened (review of #370): a simulated upload of a two-statement file writes nothing
/// at all — no event, no audit record, no command or plan log row, no record version, no journal entry, no number drawn
/// and no stored file — and each statement is simulated on its own against the committed state. Needs Docker.
/// </summary>
public sealed class BankUploadSimulationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin payment.post customer.write sales.post vendor.write purchase.post";

    private static string Statement(string id, string iban, string opening, string closing, string entries) =>
        $"""
          <Stmt>
            <Id>{id}</Id>
            <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
            <Acct><Id><IBAN>{iban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
            <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{opening}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
            <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{closing}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
            {entries}
          </Stmt>
        """;

    private static string Entry(string amount, string direction, string reference) =>
        $"""<Ntry><Amt Ccy="EUR">{amount}</Amt><CdtDbtInd>{direction}</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>{reference}</AcctSvcrRef></Ntry>""";

    /// <summary>
    /// Three statements of LHV in one file: the second would be refused (it does not balance); the third repeats the first's
    /// bank reference S1, so simulated after the first it would be a duplicate, simulated on its own (against the committed
    /// state) it is not (spec bank-web BW60a, m7 of the VAT re-review).
    /// </summary>
    private static readonly string Camt =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-SIM-1</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
        """
        + Statement("LHV-SIM-1", "EE367700771000000001", "100.00", "97.50", Entry("2.50", "DBIT", "S1"))
        + Statement("LHV-SIM-2", "EE367700771000000001", "97.50", "90.00", Entry("2.50", "DBIT", "S2"))
        + Statement("LHV-SIM-3", "EE367700771000000001", "97.50", "95.00", Entry("2.50", "DBIT", "S1"))
        + """
          </BkToCstmrStmt>
        </Document>
        """;

    private static async Task<long> CountAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct) ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<long[]> WrittenAsync(string database) =>
    [
        await CountAsync(database, "SELECT count(*) FROM event"),
        await CountAsync(database, "SELECT count(*) FROM audit_record"),
        await CountAsync(database, "SELECT count(*) FROM command_log"),
        await CountAsync(database, "SELECT count(*) FROM plan_log"),
        await CountAsync(database, "SELECT count(*) FROM record_version"),
        await CountAsync(database, "SELECT count(*) FROM journal_entry"),
        await CountAsync(database, "SELECT coalesce(sum(last_sequence), 0) FROM number_series"),
    ];

    [Fact]
    public async Task A_simulated_upload_of_two_statements_writes_nothing_and_previews_each_on_its_own()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"],
            [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", "EE367700771000000001", EstonianAccounts.Bank, null, "LHVBEE22"));
        var request = IdentityTestHost.WebRequest(Scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        var bytes = Encoding.UTF8.GetBytes(Camt);

        // The number series index writes in Demo after it was created, on a slow runner seconds later (#956): it has run before
        // the first count, so the counts can only differ by what the simulated upload writes.
        await NumberSeriesIndexWait.IndexedAsync(kernel, new TenantId(DevTenant.TenantId), Demo);
        var before = await WrittenAsync(database);

        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/bank/statements?simulate=true") { Content = content };
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        upload.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await client.SendAsync(upload, Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var statements = JsonNode.Parse(body)!["statements"]!.AsArray().Select(s => s!.AsObject()).ToArray();

        // Each statement on its own: the first would import (a preview), the second is refused for itself only.
        Assert.Empty(statements[0]["errors"]!.AsArray());
        Assert.NotNull(statements[0]["preview"]);
        Assert.Contains(statements[1]["errors"]!.AsArray(), e => (string?)e!["code"] == BankErrors.StatementUnbalanced);
        Assert.Null(statements[1]["preview"]);

        // The third repeats S1: it does not see the first statement's simulation, so its line is no duplicate.
        Assert.Equal(3, statements.Length);
        Assert.Empty(statements[2]["errors"]!.AsArray());
        var third = Assert.Single(statements[2]["preview"]!["lines"]!.AsArray())!.AsObject();
        Assert.Equal("S1", (string?)third["bankReference"]);
        Assert.Null(third["duplicateOf"]);

        // Nothing written: event log, audit, command and plan logs, record versions, journal, number sequences, no file.
        Assert.Equal(before, await WrittenAsync(database));
        var blobs = app.Services.GetService<IBlobStore>();
        Assert.True(blobs is not null, "The host registers a blob store, so the check that nothing was stored is not skipped.");
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.False(await blobs.ExistsAsync(ContentStore.KeyOf(new TenantId(DevTenant.TenantId), new CompanyId(Demo), sha), Ct), "The simulated upload stored the file.");
    }
}
