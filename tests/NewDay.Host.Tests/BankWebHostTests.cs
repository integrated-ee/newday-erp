using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md BW80: the three new bank commands take the accountant's payment scope. No Docker.
/// </summary>
public sealed class BankWebScopeTests
{
    [Theory]
    [InlineData("bank-entry.post-to-account")]
    [InlineData("bank-entry.reverse-posting")]
    [InlineData("bank-entry.reject-proposal")]
    public void BW80_the_new_bank_entry_commands_need_payment_post(string contractName) =>
        Assert.Equal(NewDayScopes.PaymentPost, ScopeCatalog.Default.ScopeFor(contractName));
}

/// <summary>
/// Spec docs/specs/bank-web.md §6 (BW60–BW63) and BW41/BW42 on the real host with identity and the PostgreSQL kernel (needs
/// Docker): <c>POST /bank/statements?simulate=true</c> previews what the upload would import and writes nothing; a wrong
/// <c>simulate</c> value is refused; the entry list refuses a status that is not an option and an amount that is not a
/// number, as list-usability LU5/LU6 do for dates.
/// </summary>
public sealed class BankWebHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin payment.post customer.write sales.post vendor.write purchase.post";

    private const string LhvIban = "EE367700771000000001";

    private const string Camt =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-UP-1</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>LHV-UP-1</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>F1</AcctSvcrRef>
                <NtryDtls><TxDtls><RmtInf><Ustrd>Teenustasu</Ustrd></RmtInf></TxDtls></NtryDtls>
              </Ntry>
            </Stmt>
            <Stmt>
              <Id>UNKNOWN-1</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE231010220000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">0.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">0.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    private sealed record Started(WebApplication App, HttpClient Client, string Token, PostgresKernel Kernel) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Started> StartAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"],
            [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"));
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(Scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        return new Started(app, client, token, kernel);
    }

    private static async Task<HttpResponseMessage> UploadAsync(Started host, byte[] file, string query = "")
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bank/statements" + query) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> GetAsync(Started host, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<BankStatementState?> StatementAsync(Started host) =>
        (BankStatementState?)(await host.Kernel.GetStateAsync(new TenantId(DevTenant.TenantId), BankStreams.Statement(new CompanyId(Demo), "LHV", "LHV-UP-1"), Ct))?.State;

    [Fact]
    public async Task BW60_a_simulated_upload_previews_the_import_and_writes_nothing()
    {
        // [SCENARIO] BW60
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, Encoding.UTF8.GetBytes(Camt), "?simulate=true");

        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!.AsObject();
        Assert.True((bool?)json["simulated"], body);
        Assert.Equal("camt.053", (string?)json["format"]);
        var statements = json["statements"]!.AsArray().Select(s => s!.AsObject()).ToArray();

        var lhv = statements[0];
        Assert.Equal(("LHV-UP-1", "LHV", false), ((string?)lhv["statementId"], (string?)lhv["bankAccount"], (bool?)lhv["committed"]));
        Assert.Empty(lhv["errors"]!.AsArray());
        var preview = lhv["preview"]!.AsObject();
        Assert.Equal(("2026-11-05", "2026-11-05", "EUR", 100.00m, 97.50m), ((string?)preview["fromDate"], (string?)preview["toDate"], (string?)preview["currency"], (decimal?)preview["openingBalance"], (decimal?)preview["closingBalance"]));
        var line = Assert.Single(preview["lines"]!.AsArray())!.AsObject();
        Assert.Equal((1, "2026-11-05", -2.50m, "F1", "Teenustasu"), ((int?)line["line"], (string?)line["bookingDate"], (decimal?)line["amount"], (string?)line["bankReference"], (string?)line["remittanceText"]));
        Assert.Null(line["proposal"]);

        var unknown = statements[1];
        Assert.Contains(unknown["errors"]!.AsArray(), e => (string?)e!["code"] == BankErrors.AccountNotFound && (string?)e["field"] == "iban");
        Assert.Null(unknown["preview"]);

        // Nothing was written: no statement, and the real upload afterwards imports it.
        Assert.Null(await StatementAsync(host));
        using var real = await UploadAsync(host, Encoding.UTF8.GetBytes(Camt));
        var realJson = JsonNode.Parse(await real.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.True((bool?)realJson["statements"]![0]!["committed"]);
        Assert.True(realJson["simulated"] is null || !(bool)realJson["simulated"]!);
        Assert.Null(realJson["statements"]![0]!["preview"]);
        Assert.NotNull(await StatementAsync(host));
    }

    [Fact]
    public async Task BW62_simulating_a_statement_already_imported_reports_the_duplicate_without_a_preview()
    {
        // [SCENARIO] BW62
        await using var host = await StartAsync();
        using (await UploadAsync(host, Encoding.UTF8.GetBytes(Camt)))
        {
        }

        using var again = await UploadAsync(host, Encoding.UTF8.GetBytes(Camt), "?simulate=true");

        var json = JsonNode.Parse(await again.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.True((bool?)json["simulated"], "The answer says it is a simulation.");
        var lhv = json["statements"]![0]!.AsObject();
        Assert.Contains(lhv["errors"]!.AsArray(), e => (string?)e!["code"] == BankErrors.StatementDuplicate && (string?)e["field"] == "statementId");
        Assert.Null(lhv["preview"]);
    }

    [Fact]
    public async Task BW63_a_simulate_value_other_than_true_or_false_is_refused_and_imports_nothing()
    {
        // [SCENARIO] BW63
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, Encoding.UTF8.GetBytes(Camt), "?simulate=yes");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains(BankFileErrors.InvalidParameter, body, StringComparison.Ordinal);
        Assert.Contains("\"simulate\"", body, StringComparison.Ordinal);
        Assert.Null(await StatementAsync(host));
    }

    [Fact]
    public async Task BW41_BW42_the_entry_list_refuses_a_status_that_is_no_option_and_an_amount_that_is_no_number()
    {
        // [SCENARIO] BW41, BW42 on REST
        await using var host = await StartAsync();
        using (await UploadAsync(host, Encoding.UTF8.GetBytes(Camt)))
        {
        }

        using var ok = await GetAsync(host, "/queries/bank-entry.list?amountFrom=-10&amountTo=0&bookingDateFrom=2026-11-01");
        var okBody = await ok.Content.ReadAsStringAsync(Ct);
        Assert.True(ok.StatusCode == HttpStatusCode.OK, okBody);
        var row = Assert.Single(JsonNode.Parse(okBody)!.AsArray())!.AsObject();
        Assert.Equal((-2.50m, "unmatched"), ((decimal?)row["amount"], (string?)row["status"]));

        foreach (var (query, field) in new[] { ("status=paid", "status"), ("amountFrom=abc", "amountFrom"), ("amountTo=1,5", "amountTo") })
        {
            using var bad = await GetAsync(host, "/queries/bank-entry.list?" + query);
            var body = await bad.Content.ReadAsStringAsync(Ct);
            Assert.True(bad.StatusCode == HttpStatusCode.BadRequest, $"{query}: {bad.StatusCode} {body}");
            Assert.Contains("query.invalid-filter", body, StringComparison.Ordinal);
            Assert.Contains($"\"{field}\"", body, StringComparison.Ordinal);
        }
    }
}
