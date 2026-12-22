using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 3, on the real host with the PostgreSQL kernel (needs Docker): the
/// upload routes are where text from outside reaches a provenance. The sender's file name becomes a source's label: on a
/// bank statement upload a U+0000 in it is kept as U+FFFD (<see cref="ProvenanceText.WithoutNul"/>), on an inbox upload
/// the name is cleaned of control characters as the item's file name (spec IN42), so neither ends in a 500 from the
/// constructor or the commit. The multipart reason follows the rules of <c>provenance.reason</c>: a U+0000 in it is
/// <c>provenance.invalid-reason</c> (<c>plain-text</c>) at the field <c>reason</c>, before anything is stored.
/// </summary>
public sealed class ProvenanceNulUploadHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin inbox.write payment.post";

    private const string Iban = "EE367700771000000001";

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nstream\nInvoice 201\nendstream\n%%EOF\n");

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static CompanyId Company => new(Demo);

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
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-nul-host-" + Guid.NewGuid().ToString("N"))}"],
            [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new DocumentsModule(), new InboxModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", Iban, EstonianAccounts.Bank, null, "LHVBEE22"));
            var browser = new TestBrowser(client);
            var request = IdentityTestHost.WebRequest(Scopes);
            var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
            var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
            return new Started(app, client, token, kernel);
        }
        catch
        {
            client.Dispose();
            await app.DisposeAsync();
            throw;
        }
    }

    /// <summary>Posts one file; the name goes as <c>filename*</c> (RFC 5987), which can carry a percent-encoded U+0000.</summary>
    private static async Task<HttpResponseMessage> UploadAsync(Started host, string path, byte[] file, string mediaType, string fileName, string? reason = null)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"file\"", FileNameStar = fileName };
        content.Add(part);
        if (reason is not null)
        {
            content.Add(new StringContent(reason), ProvenanceEnvelope.UploadReasonField);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<IReadOnlyList<ActivityEntry>> ActivityAsync(Started host, string command) =>
        (await host.Kernel.FindActivityAsync(Tenant, Company, new ActivityQuery { CommandName = command }, 50, null, Ct)).Entries;

    private static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
    }

    private static async Task<TypedError> ErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400, got {(int)response.StatusCode}: {body}");
        var errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options) ?? throw new InvalidOperationException(body);
        return Assert.Single(errors.Errors);
    }

    [Fact]
    public async Task A_NUL_in_a_bank_statement_file_name_is_kept_as_U_FFFD_in_the_import_label()
    {
        // [SCENARIO] #201 decision 3: the bank upload's label is the sender's file name, cut to 200 characters; a NUL in
        // it is shown as U+FFFD, so the import commits instead of failing in the constructor or at the commit.
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, "/bank/statements", Encoding.UTF8.GetBytes(Camt("LHV-NUL-1")), "application/xml", "state\0ment\0.xml");

        await AssertStatusAsync(response, HttpStatusCode.OK);
        var audit = Assert.Single(await ActivityAsync(host, "bank-statement.import")).Audit;
        var file = Assert.Single(audit.Provenance.Sources, s => s.Kind == "file");
        Assert.Equal("state\uFFFDment\uFFFD.xml", file.Label);
    }

    [Fact]
    public async Task A_NUL_in_a_bank_statement_upload_reason_is_invalid_reason_and_nothing_is_imported()
    {
        // [SCENARIO] #201 decision 3 / provenance section 7: the multipart reason is checked like provenance.reason.
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, "/bank/statements", Encoding.UTF8.GetBytes(Camt("LHV-NUL-2")), "application/xml", "statement.xml", "From the bank\0 portal");

        var error = await ErrorAsync(response);
        Assert.Equal((ProvenanceErrorCodes.InvalidReason, ProvenanceEnvelope.UploadReasonField, "plain-text"), (error.Code, error.Field, error.Rule));
        Assert.Empty(await ActivityAsync(host, "bank-statement.import"));
    }

    [Fact]
    public async Task A_NUL_in_an_inbox_upload_file_name_is_cleaned_out_of_the_item_and_the_label()
    {
        // [SCENARIO] #201 decision 3 with spec IN42: the inbox cleans a sender's file name of control characters, U+0000
        // included, before the item and its provenance are built; the label is the cleaned name.
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, "/files", Pdf, "application/pdf", "in\0voice\0.pdf");

        await AssertStatusAsync(response, HttpStatusCode.Created);
        var audit = Assert.Single(await ActivityAsync(host, "inbox.receive")).Audit;
        var file = Assert.Single(audit.Provenance.Sources, s => s.Kind == "file");
        Assert.Equal("invoice.pdf", file.Label);
    }

    [Fact]
    public async Task A_NUL_in_an_inbox_upload_reason_is_invalid_reason_and_nothing_is_received()
    {
        // [SCENARIO] #201 decision 3 / provenance section 7, the inbox's upload.
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, "/files", Pdf, "application/pdf", "invoice.pdf", "\0");

        var error = await ErrorAsync(response);
        Assert.Equal((ProvenanceErrorCodes.InvalidReason, ProvenanceEnvelope.UploadReasonField, "plain-text"), (error.Code, error.Field, error.Rule));
        Assert.Empty(await ActivityAsync(host, "inbox.receive"));
    }

    /// <summary>A valid <c>pd1:</c> value: PD6's first pinned vector (PersonalDataCipherTests).</summary>
    private const string SealedPd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value: vector (a) of spec docs/specs/provenance-shared-key.md, PSK1.</summary>
    private const string SealedPd2 = "pd2:dm:3fm4GjgCCqZvq2EwS6Jle4L5HT1kRTmQHc4laNKDlmSWnU26OLYcokLvJ5-u3n5KxRNCPkfM3SfyvSLSBqe_1A:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ";

    [Fact]
    public async Task PSK27_a_bank_statement_upload_reason_that_has_a_sealed_form_is_invalid_reason_and_nothing_is_imported()
    {
        // [SCENARIO] PSK27 (spec provenance-shared-key, decision 3): the multipart reason is a typed reason; a sealed form is
        // not plain text, so a copied ciphertext is never stored as an upload's reason for the server to open.
        await using var host = await StartAsync();

        using var pd1 = await UploadAsync(host, "/bank/statements", Encoding.UTF8.GetBytes(Camt("LHV-PSK27-1")), "application/xml", "statement.xml", SealedPd1);
        using var pd2 = await UploadAsync(host, "/bank/statements", Encoding.UTF8.GetBytes(Camt("LHV-PSK27-2")), "application/xml", "statement.xml", SealedPd2);

        foreach (var response in new[] { pd1, pd2 })
        {
            var error = await ErrorAsync(response);
            Assert.Equal((ProvenanceErrorCodes.InvalidReason, ProvenanceEnvelope.UploadReasonField, "plain-text"), (error.Code, error.Field, error.Rule));
        }

        Assert.Empty(await ActivityAsync(host, "bank-statement.import"));
    }

    [Fact]
    public async Task PSK27_an_inbox_upload_reason_that_has_a_sealed_form_is_invalid_reason_and_nothing_is_received()
    {
        // [SCENARIO] PSK27, the inbox's upload.
        await using var host = await StartAsync();

        using var pd1 = await UploadAsync(host, "/files", Pdf, "application/pdf", "invoice.pdf", SealedPd1);
        using var pd2 = await UploadAsync(host, "/files", Pdf, "application/pdf", "invoice.pdf", "  " + SealedPd2 + "  ");

        foreach (var response in new[] { pd1, pd2 })
        {
            var error = await ErrorAsync(response);
            Assert.Equal((ProvenanceErrorCodes.InvalidReason, ProvenanceEnvelope.UploadReasonField, "plain-text"), (error.Code, error.Field, error.Rule));
        }

        Assert.Empty(await ActivityAsync(host, "inbox.receive"));
    }

    [Fact]
    public async Task PSK27_an_upload_reason_that_only_starts_like_the_new_form_is_imported_and_read_as_written()
    {
        // [SCENARIO] PSK27: "pd2: see the note" is accepted; the kernel stores it as plain text, not as [erased].
        await using var host = await StartAsync();

        using var response = await UploadAsync(host, "/bank/statements", Encoding.UTF8.GetBytes(Camt("LHV-PSK27-3")), "application/xml", "statement.xml", "pd2: see the note");

        await AssertStatusAsync(response, HttpStatusCode.OK);
        var audit = Assert.Single(await ActivityAsync(host, "bank-statement.import")).Audit;
        Assert.Equal("pd2: see the note", audit.Provenance.Reason);
    }

    /// <summary>A camt.053 statement of the seeded LHV account with one entry.</summary>
    private static string Camt(string statementId) =>
        $$"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-{{statementId}}</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>{{statementId}}</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>{{Iban}}</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>{{statementId}}-F1</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;
}
