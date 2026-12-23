using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Tests;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Platform;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment B (#503) on the real host with identity, the PostgreSQL
/// kernel and the blob store (needs Docker): <c>POST /documents/logo</c>, <c>GET /documents/logo</c>,
/// <c>documents.clear-company-logo</c> and an agent's preview. The files are made in <see cref="LogoFiles"/>.
/// </summary>
public sealed class CompanyLogoHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Route = "/documents/logo";

    private const string Scopes = "openid setup.admin customer.write sales.post documents.admin documents.write";

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly Guid CompanyB = new("0d000000-0000-4000-8000-0000000000b7");

    private static byte[] P1 => LogoFiles.P1;

    private static byte[] P2 => LogoFiles.P2;

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>A renderer that keeps the HTML it got; each PDF is its number.</summary>
    private sealed class KeepingPdf : IPdfRenderer
    {
        public ConcurrentQueue<string> Pages { get; } = new();

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default)
        {
            Pages.Enqueue(html.Html);
            return Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7\n" + Sha(Encoding.UTF8.GetBytes(html.Html))), "test 1.0"));
        }
    }

    private sealed record Started(IdentityTestHost Host, PostgresKernel Kernel, string Database, string Person, KeepingPdf Pdf) : IAsyncDisposable
    {
        public ContentStore Content => Host.App.Services.GetRequiredService<ContentStore>();

        public IBlobStore Blobs => Host.App.Services.GetRequiredService<IBlobStore>();

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>The demo company with the customer Acme, with the modules needed or every shipped one; the dev admin signed in on the web with every scope used here.</summary>
    private async Task<Started> StartAsync(bool shipped = false)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pdf = new KeepingPdf();
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            database,
            modules: shipped ? [.. global::NewDay.Server.Distribution.Modules()] : [new PolicyModule(), .. DocumentsHost.Modules()],
            settings: ["Documents:PollInterval=00:00:00.200", "Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-logo-host-" + Guid.NewGuid().ToString("N"))],
            services: s => s.AddSingleton<IPdfRenderer>(pdf));
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"));
            return new Started(host, kernel, database, (await host.SignInWebAsync(DevTenant.Admin, Scopes)).RequireAccessToken(), pdf);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    // --- Calls and readers ----------------------------------------------------------------------------------------------------------

    private static async Task<HttpResponseMessage> SendAsync(Started s, HttpMethod method, string path, string? token = null, HttpContent? content = null, Guid? company = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? s.Person);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, (company ?? Demo).ToString("D"));
        return await s.Host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> UploadAsync(
        Started s, byte[]? file, string query = "", string? token = null, Guid? company = null, string fileName = "logo.png", string declared = "image/png", string? reason = Reason)
    {
        using var content = new MultipartFormDataContent();
        if (reason is not null)
        {
            content.Add(new StringContent(reason), "reason");
        }

        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue(declared);
            content.Add(part, "file", fileName);
        }

        return await SendAsync(s, HttpMethod.Post, Route + query, token, content, company);
    }

    private static async Task<JsonObject> BodyAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body)!.AsObject();
    }

    private static async Task<JsonObject> UploadedAsync(Started s, byte[] file, bool changed, string query = "", Guid? company = null)
    {
        using var response = await UploadAsync(s, file, query, company: company);
        var body = await BodyAsync(response);
        Assert.Equal((Sha(file), changed), ((string?)body["sha256"], (bool?)body["changed"]));
        return body;
    }

    private static async Task RefusedUploadAsync(Started s, byte[]? file, HttpStatusCode status, string code, string? field, string what)
    {
        using var response = await UploadAsync(s, file);
        var error = await ErrorAsync(response, status);
        Assert.True((error.Code, error.Field) == (code, field), $"{what}: expected {code} ({field}), got {error.Code} ({error.Field})");
        if (file is { Length: > 0 })
        {
            Assert.False(await StoredAsync(s, file), $"{what}: the refused file is in the store.");
        }
    }

    private static Task<bool> StoredAsync(Started s, byte[] file, Guid? company = null) =>
        s.Content.ExistsAsync(new TenantId(DevTenant.TenantId), new CompanyId(company ?? Demo), Sha(file), Ct);

    private static BlobKey KeyOf(byte[] file) => ContentStore.KeyOf(new TenantId(DevTenant.TenantId), new CompanyId(Demo), Sha(file));

    private static Task RemoveBytesAsync(Started s, byte[] file) => s.Blobs.DeleteAsync(KeyOf(file), Ct);

    private static async Task ReplaceBytesAsync(Started s, byte[] file, byte[] with)
    {
        await RemoveBytesAsync(s, file);
        using var stream = new MemoryStream(with);
        await s.Blobs.PutAsync(KeyOf(file), stream, Ct);
    }

    /// <summary>The logo's hash in each saved version of the record, in order; null where it was cleared.</summary>
    private static async Task<string?[]> VersionsAsync(Started s, Guid? company = null)
    {
        await using var connection = new NpgsqlConnection(s.Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT state::text FROM record_version WHERE category = 'documents.company-logo' AND key = @key ORDER BY version", connection);
        command.Parameters.AddWithValue("key", (company ?? Demo).ToString("D"));
        await using var rows = await command.ExecuteReaderAsync(Ct);
        var versions = new List<string?>();
        while (await rows.ReadAsync(Ct))
        {
            versions.Add((string?)JsonNode.Parse(rows.GetString(0))!["logo"]?["sha256"]);
        }

        return [.. versions];
    }

    private static readonly string[] Tables = ["event", "audit_record", "command_log", "plan_log", "record_version", "journal_entry"];

    private static async Task<string> WrittenAsync(Started s)
    {
        await using var connection = new NpgsqlConnection(s.Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT concat_ws(',', " + string.Join(", ", Tables.Select(t => $"(SELECT count(*) FROM {t})")) + ")", connection);
        return Convert.ToString(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture)!;
    }

    private static async Task<HttpResponseMessage> CommandAsync(Started s, string name, JsonObject? body = null, string? token = null, string suffix = "")
    {
        body ??= new JsonObject { ["commandId"] = Guid.NewGuid() };
        using var content = new StringContent(Because(body).ToJsonString(), Encoding.UTF8, "application/json");
        return await SendAsync(s, HttpMethod.Post, "/commands/" + name + suffix, token, content);
    }

    private static async Task ClearAsync(Started s)
    {
        using var response = await CommandAsync(s, "documents.clear-company-logo");
        await BodyAsync(response);
    }

    private static async Task<DocumentIssued> PostInvoiceAsync(Started s)
    {
        var result = await s.Kernel.ExecuteAsync(Seed(Demo), CommandPlan.Of(new NewDay.Modules.Sales.PostSalesInvoice(Guid.NewGuid(), Acme, Nov5, [Line(1m, 10.00m)])), Ct);
        Assert.True(result.Committed && result.Succeeded, KernelJson.Canonical(result.Errors));
        return Assert.Single(result.Events.Select(e => e.Event).OfType<DocumentIssued>());
    }

    private static async Task<JsonObject> StatusAsync(Started s, string invoiceNo, string wanted)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            using var response = await SendAsync(s, HttpMethod.Get, "/documents/sales-invoice/" + invoiceNo);
            var status = await BodyAsync(response);
            if ((string?)status["status"] == wanted)
            {
                return status;
            }

            Assert.True(DateTimeOffset.UtcNow < deadline, $"{invoiceNo} must become {wanted}; it is {status.ToJsonString()}");
            await Task.Delay(200, Ct);
        }
    }

    private static async Task<HttpResponseMessage> PreviewAsync(Started s, string format, string? token = null)
    {
        using var content = new StringContent($$"""{"format":"{{format}}","renderTime":"2026-11-05T10:00:00Z"}""", Encoding.UTF8, "application/json");
        return await SendAsync(s, HttpMethod.Post, "/documents/sales-invoice/SI-1/preview", token, content);
    }

    /// <summary>An agent acting for the admin, with every command on its list and the scope <c>documents.admin</c>.</summary>
    private static async Task<string> AgentAsync(Started s)
    {
        await SetAgentCommandsAsync(s.Host, _ => [CommandPattern.All]);
        var signIn = await s.Host.SignInMcpAsync(DevTenant.Admin, "openid documents.admin documents.write sales.post");
        Assert.Contains(NewDayScopes.DocumentsAdmin, signIn.Scopes);
        return signIn.RequireAccessToken();
    }

    // --- CL1 to CL6e: storing and setting ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL1_CL3_CL4_CL6_CL6e_uploads_store_the_file_and_make_a_version_only_when_the_logo_changes()
    {
        // [SCENARIO] CL1, CL3, CL4, CL6, CL6e: every request is a new intent; a late retry sets its logo once more.
        await using var s = await StartAsync();

        var first = await UploadedAsync(s, P1, changed: true);
        Assert.Equal(
            (P1.Length, "image/png", 400, 120),
            ((int?)first["length"], (string?)first["mediaType"], (int?)first["width"], (int?)first["height"]));
        Assert.Null(first["approvalId"]);
        Assert.Equal(P1, await s.Content.ReadAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), Sha(P1), Ct));
        Assert.Equal([Sha(P1)], await VersionsAsync(s));

        await UploadedAsync(s, P1, changed: false);
        Assert.Equal([Sha(P1)], await VersionsAsync(s));

        await UploadedAsync(s, P2, changed: true);
        await UploadedAsync(s, P1, changed: true);
        Assert.Equal([Sha(P1), Sha(P2), Sha(P1)], await VersionsAsync(s));
        Assert.True(await StoredAsync(s, P1) && await StoredAsync(s, P2));

        // CL5, over REST: simulate shows the clear and writes nothing; the second clear saves nothing.
        var before = await WrittenAsync(s);
        using (var simulated = await CommandAsync(s, "documents.clear-company-logo", suffix: "/simulate"))
        {
            await BodyAsync(simulated);
        }

        Assert.Equal(before, await WrittenAsync(s));
        await ClearAsync(s);
        await ClearAsync(s);
        Assert.Equal([Sha(P1), Sha(P2), Sha(P1), null], await VersionsAsync(s));
    }

    [Fact]
    public async Task CL1_the_change_log_names_the_caller_and_the_reason_of_the_upload()
    {
        await using var s = await StartAsync();

        using (var response = await UploadAsync(s, P1, reason: "New brand from November"))
        {
            await BodyAsync(response);
        }

        await using var connection = new NpgsqlConnection(s.Database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT command_id FROM record_version WHERE category = 'documents.company-logo' AND key = @key", connection);
        command.Parameters.AddWithValue("key", DemoId);
        var id = Assert.IsType<Guid>(await command.ExecuteScalarAsync(Ct));
        var audit = Assert.Single(await s.Kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [id], Ct));
        Assert.Equal(("documents.set-company-logo", ActorKind.Person, "New brand from November"), (audit.CommandName, audit.Actor.Kind, audit.Provenance.Reason));
        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), audit.Actor.Id);
    }

    [Fact]
    public async Task CL2_the_bytes_decide_the_type_not_the_name_or_the_declared_type()
    {
        // [SCENARIO] CL2, and decision 11: a camera's place and thumbnail are kept byte for byte.
        await using var s = await StartAsync();
        var file = TestJpeg.With(TestJpeg.Exif());

        using (var response = await UploadAsync(s, file, fileName: "../logo.png", declared: "image/svg+xml"))
        {
            var body = await BodyAsync(response);
            Assert.Equal((Sha(file), "image/jpeg", 64, 24), ((string?)body["sha256"], (string?)body["mediaType"], (int?)body["width"], (int?)body["height"]));
        }

        using var read = await SendAsync(s, HttpMethod.Get, Route);
        Assert.Equal((HttpStatusCode.OK, "image/jpeg"), (read.StatusCode, read.Content.Headers.ContentType?.MediaType));
        Assert.Equal(file, await read.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task CL6c_uploading_the_current_logo_again_puts_missing_bytes_back_and_render_again_works()
    {
        // [SCENARIO] CL6c, CL29 on the host.
        await using var s = await StartAsync();
        await UploadedAsync(s, P1, changed: true);
        await RemoveBytesAsync(s, P1);
        await PostInvoiceAsync(s);
        var failed = await StatusAsync(s, "SI-1", "failed");
        Assert.Contains("document.logo-unavailable", failed.ToJsonString(), StringComparison.Ordinal);
        using (var preview = await PreviewAsync(s, "html"))
        {
            Assert.Equal("document.logo-unavailable", (await ErrorAsync(preview, HttpStatusCode.UnprocessableEntity)).Code);
        }

        Assert.Empty(s.Pdf.Pages);

        await UploadedAsync(s, P1, changed: false);

        Assert.Equal([Sha(P1)], await VersionsAsync(s));
        Assert.True(await StoredAsync(s, P1));
        using (var again = await CommandAsync(s, "documents.request-render", new JsonObject { ["commandId"] = Guid.NewGuid(), ["documentType"] = "sales-invoice", ["documentNo"] = "SI-1" }))
        {
            await BodyAsync(again);
        }

        await StatusAsync(s, "SI-1", "rendered");
        Assert.Contains(Convert.ToBase64String(P1), WebUtility.HtmlDecode(Assert.Single(s.Pdf.Pages)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CL6d_CL19a_damaged_or_missing_stored_bytes_are_said_and_run_no_command()
    {
        // [SCENARIO] CL6d, CL19a
        await using var s = await StartAsync();
        await UploadedAsync(s, P1, changed: true);
        var agent = await AgentAsync(s);

        async Task ReadIsDamagedAsync()
        {
            using var person = await SendAsync(s, HttpMethod.Get, Route);
            Assert.Equal("company-logo.content-damaged", (await ErrorAsync(person, HttpStatusCode.InternalServerError)).Code);
            using var machine = await SendAsync(s, HttpMethod.Get, Route, agent);
            Assert.Equal("read.untrusted-content", (await ErrorAsync(machine, HttpStatusCode.Forbidden)).Code);
        }

        await RemoveBytesAsync(s, P1);
        await ReadIsDamagedAsync();
        await ReplaceBytesAsync(s, P1, P2);
        await ReadIsDamagedAsync();

        // Another logo is in use, so a command would change the record.
        await UploadedAsync(s, P2, changed: true);
        var before = await WrittenAsync(s);
        foreach (var query in new[] { "", "?simulate=true" })
        {
            using var response = await UploadAsync(s, P1, query);
            var error = await ErrorAsync(response, HttpStatusCode.InternalServerError);
            Assert.Equal(("company-logo.content-damaged", "file"), (error.Code, error.Field));
        }

        Assert.Equal(before, await WrittenAsync(s));
    }

    // --- CL7, CL8: simulate ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL7_a_simulated_upload_answers_as_the_real_one_and_writes_nothing()
    {
        // [SCENARIO] CL7: first with no logo, then with one.
        await using var s = await StartAsync();
        foreach (var file in new[] { P1, LogoFiles.J1 })
        {
            var before = (await WrittenAsync(s), await StoredAsync(s, file));

            var simulated = await UploadedAsync(s, file, changed: true, "?simulate=true");

            Assert.Equal(before, (await WrittenAsync(s), await StoredAsync(s, file)));
            Assert.False(before.Item2);
            var committed = await UploadedAsync(s, file, changed: true, "?simulate=false");
            Assert.Equal(committed.ToJsonString(), simulated.ToJsonString());
            await UploadedAsync(s, file, changed: false, "?simulate=true");
        }
    }

    [Fact]
    public async Task CL8_simulate_is_true_or_false()
    {
        // [SCENARIO] CL8: a typed error, and never a real upload.
        await using var s = await StartAsync();

        using var response = await UploadAsync(s, P1, "?simulate=yes");

        var error = await ErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal(("contract.invalid-payload", "simulate"), (error.Code, error.Field));
        Assert.False(await StoredAsync(s, P1));
        Assert.Empty(await VersionsAsync(s));
    }

    // --- CL9 to CL14: refused files --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL9_to_CL14_every_refused_file_has_its_answer_and_nothing_is_stored()
    {
        // [SCENARIO] CL9, CL10, CL11, CL12, CL13, CL14. All sent as logo.png, image/png.
        await using var s = await StartAsync();
        var before = await WrittenAsync(s);
        foreach (var (what, file) in LogoFiles.OtherKinds)
        {
            await RefusedUploadAsync(s, file, HttpStatusCode.UnsupportedMediaType, "company-logo.type-not-allowed", "file", what);
        }

        foreach (var (what, file) in LogoFiles.Unreadable)
        {
            await RefusedUploadAsync(s, file, HttpStatusCode.UnprocessableEntity, "company-logo.unreadable", "file", what);
        }

        foreach (var (width, height) in new[] { (2_001, 1), (0, 10) })
        {
            var file = TestPng.File(TestPng.Header(width, height), TestPng.Data(TestPng.Pixels(width, height)), TestPng.End());
            await RefusedUploadAsync(s, file, HttpStatusCode.UnprocessableEntity, "company-logo.dimensions-invalid", "file", $"{width} x {height}");
        }

        await RefusedUploadAsync(s, TestJpeg.Create(components: 4), HttpStatusCode.UnsupportedMediaType, "company-logo.type-not-allowed", "file", "CMYK");
        await RefusedUploadAsync(s, TestPng.OfLength(262_145), HttpStatusCode.RequestEntityTooLarge, "company-logo.too-large", "file", "one byte too many");
        await RefusedUploadAsync(s, new byte[1_000_000], HttpStatusCode.RequestEntityTooLarge, "company-logo.too-large", "file", "1 MB");
        await RefusedUploadAsync(s, [], HttpStatusCode.BadRequest, "company-logo.empty", "file", "an empty file");
        await RefusedUploadAsync(s, null, HttpStatusCode.BadRequest, "company-logo.no-file", "file", "no file");
        Assert.Equal(before, await WrittenAsync(s));

        // Accepted at the limits.
        await UploadedAsync(s, TestPng.OfLength(262_144), changed: true);
        await UploadedAsync(s, TestPng.Create(2_000, 1), changed: true);
    }

    // --- CL15 to CL16: who -----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL15_a_person_without_documents_admin_is_refused_for_both()
    {
        // [SCENARIO] CL15
        await using var s = await StartAsync();
        await UploadedAsync(s, P2, changed: true);
        var token = (await s.Host.SignInWebAsync(DevTenant.Admin, "openid sales.post documents.write")).RequireAccessToken();

        using var upload = await UploadAsync(s, P1, token: token);
        using var clear = await CommandAsync(s, "documents.clear-company-logo", token: token);

        Assert.Equal("auth.missing-scope", (await ErrorAsync(upload, HttpStatusCode.Forbidden)).Code);
        Assert.Equal("auth.missing-scope", (await ErrorAsync(clear, HttpStatusCode.Forbidden)).Code);
        Assert.False(await StoredAsync(s, P1));
        Assert.Equal([Sha(P2)], await VersionsAsync(s));
    }

    [Fact]
    public async Task CL15a_an_agent_acting_for_an_admin_is_refused_before_its_file_is_read()
    {
        // [SCENARIO] CL15a; decision 5 step 1: a broken file gives the same answer as a good one.
        await using var s = await StartAsync();
        await UploadedAsync(s, P2, changed: true);
        var agent = await AgentAsync(s);

        foreach (var (file, query) in new[] { (P1, ""), (P1, "?simulate=true"), (LogoFiles.Svg, ""), (new byte[300_000], "") })
        {
            using var upload = await UploadAsync(s, file, query, agent);
            var error = await ErrorAsync(upload, HttpStatusCode.Forbidden);
            Assert.Equal(("company-logo.needs-person", "person-required"), (error.Code, error.Rule));
            Assert.False(await StoredAsync(s, file));
        }

        using var clear = await CommandAsync(s, "documents.clear-company-logo", token: agent);
        Assert.Contains("company-logo.needs-person", await clear.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal([Sha(P2)], await VersionsAsync(s));
    }

    [Fact]
    public async Task CL15a_a_service_client_can_neither_upload_nor_clear()
    {
        // [SCENARIO] CL15a, a plugin over REST. Which refusal comes first depends on the scopes a service client may hold.
        await using var s = await StartAsync();
        await UploadedAsync(s, P2, changed: true);
        var token = (await OAuthFlow.ClientCredentialsAsync(s.Host.Client, "sales.post")).RequireAccessToken();

        using var upload = await UploadAsync(s, P1, token: token);
        using var clear = await CommandAsync(s, "documents.clear-company-logo", token: token);

        Assert.Contains((await ErrorAsync(upload, HttpStatusCode.Forbidden)).Code, new[] { "company-logo.needs-person", "auth.missing-scope", "auth.not-permitted" });
        Assert.False(clear.IsSuccessStatusCode);
        Assert.False(await StoredAsync(s, P1));
        Assert.Equal([Sha(P2)], await VersionsAsync(s));
    }

    [Fact]
    public async Task CL15c_an_agent_has_no_logo_tool_for_the_routes()
    {
        // [SCENARIO] CL15c. documents.clear-company-logo stays a listed command (its call is refused).
        await using var s = await StartAsync();
        await using var mcp = await ConnectAsync(s.Host, await AgentAsync(s), DemoId);

        var tools = (await ToolNamesAsync(mcp)).Where(t => t.Contains("logo", StringComparison.Ordinal)).ToArray();

        Assert.Equal(["documents_clear_company_logo"], tools);
    }

    [Fact]
    public async Task CL15d_in_an_archived_company_the_upload_is_refused_by_the_command()
    {
        // [SCENARIO] CL15d
        await using var s = await StartAsync();
        var archived = await s.Kernel.ExecuteAsync(
            Seed(Demo) with { Actor = new Actor("test-user", ActorKind.Person), Provenance = new Provenance("Trial copy") }, CommandPlan.Of(new ArchiveCompany(Guid.NewGuid())), Ct);
        Assert.True(archived.Committed, KernelJson.Canonical(archived.Errors));

        using var response = await UploadAsync(s, P1);

        Assert.Equal("company.archived", (await ErrorAsync(response, HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Empty(await VersionsAsync(s));
        Assert.True(await StoredAsync(s, P1));
    }

    [Fact]
    public async Task CL15e_an_upload_that_needs_approval_changes_nothing_until_another_admin_approves_it()
    {
        // [SCENARIO] CL15e. The approver goes over REST, as a person in the web app does.
        await using var s = await StartAsync();
        var policy = await s.Kernel.ExecuteAsync(
            Seed(Demo) with { Actor = new Actor("test-owner", ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance("Two pairs of eyes") },
            CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("logo-approval", ActorKind.Person, "documents.set-company-logo", AutonomyLevel.ApprovalRequired)])),
            Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));

        var before = await WrittenAsync(s);
        using (var simulated = await UploadAsync(s, P1, "?simulate=true"))
        {
            var body = await BodyAsync(simulated);
            Assert.False((bool?)body["changed"]);
            Assert.NotNull(body["approvalId"]);
        }

        Assert.Equal((before, false), (await WrittenAsync(s), await StoredAsync(s, P1)));

        Guid approval;
        using (var response = await UploadAsync(s, P1))
        {
            var body = await BodyAsync(response, HttpStatusCode.Accepted);
            Assert.Equal((Sha(P1), false), ((string?)body["sha256"], (bool?)body["changed"]));
            approval = body["approvalId"]!.GetValue<Guid>();
        }

        Assert.Empty(await VersionsAsync(s));
        Assert.True(await StoredAsync(s, P1));
        Assert.Null((await PostInvoiceAsync(s)).Logo);

        await MakeApproverAdminAsync(s);

        // The approver may approve only what they may do themselves: the upload needs documents.admin.
        using (var without = await ApproveAsync(s, approval, await ApproverAsync(s, "openid approval.decide documents.write")))
        {
            var error = await ErrorAsync(without, HttpStatusCode.Forbidden);
            Assert.Equal(("auth.missing-scope", NewDayScopes.DocumentsAdmin), (error.Code, error.Rule));
        }

        // Checked when approving, not at sign-in: this token has every scope, but its person has lost the role meanwhile.
        var token = await ApproverAsync(s, ApproverScopes);
        await GivenAsync(s.Kernel, Guid.Empty, new RemoveRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        using (var demoted = await ApproveAsync(s, approval, token))
        {
            Assert.Equal("auth.not-permitted", (await ErrorAsync(demoted, HttpStatusCode.Forbidden)).Code);
        }

        Assert.Empty(await VersionsAsync(s));
        await MakeApproverAdminAsync(s);
        using (var approved = await ApproveAsync(s, approval, await ApproverAsync(s, ApproverScopes)))
        {
            await BodyAsync(approved);
        }

        Assert.Equal([Sha(P1)], await VersionsAsync(s));
        Assert.Equal(Sha(P1), (await PostInvoiceAsync(s)).Logo?.Sha256);
    }

    private const string ApproverScopes = "openid approval.decide documents.admin documents.write";

    /// <summary>Gives the dev accountant, the second person, the role Admin besides their own.</summary>
    private static Task MakeApproverAdminAsync(Started s) =>
        GivenAsync(s.Kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));

    private static async Task<string> ApproverAsync(Started s, string scopes) => (await s.Host.SignInWebAsync(DevTenant.Accountant, scopes)).RequireAccessToken();

    private static Task<HttpResponseMessage> ApproveAsync(Started s, Guid approval, string token) =>
        CommandAsync(s, "approval.approve", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval }, token);

    /// <summary>Proposes the plan as a person for whom <paramref name="needsApproval"/> waits; the approval.</summary>
    private static async Task<Guid> ProposedAsync(Started s, string needsApproval, params Command[] commands)
    {
        var person = Seed(Demo) with { Actor = new Actor("test-owner", ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance(Reason) };
        var policy = await s.Kernel.ExecuteAsync(person, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("wait", ActorKind.Person, needsApproval, AutonomyLevel.ApprovalRequired)])), Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));
        var proposed = await s.Kernel.ExecuteAsync(person, new CommandPlan(Guid.NewGuid(), commands), Ct);
        Assert.False(proposed.Committed);
        return proposed.Policy?.ApprovalId ?? throw new InvalidOperationException("Test setup: the plan must wait for approval; got " + KernelJson.Canonical(proposed.Errors));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task E2_no_person_approves_another_internal_command_alone_or_in_one_plan_with_the_logo(bool withLogo)
    {
        // Erratum E2: the exception is documents.set-company-logo and nothing else, whatever the approver holds.
        await using var s = await StartAsync();
        var other = new RecordDocumentRenderFailure(Guid.NewGuid(), "sales-credit-memo", "SC-1", null, "test.forged", "forged");

        // The credit memo is posted in the same plan, so the render worker cannot make its PDF first. The plan does not hold an
        // invoice: ScopedTestModules has a type of its own named sales.post-invoice, and once that is loaded the kernel rightly
        // stores no command of that name.
        await PostInvoiceAsync(s);
        var post = new NewDay.Modules.Sales.PostSalesCreditMemo(Guid.NewGuid(), "SI-1", Nov5, Reason: "Wrong amount");
        Command[] plan = withLogo ? [new SetCompanyLogo(Guid.NewGuid(), Sha(P1), P1.Length, "image/png", 400, 120), post, other] : [post, other];
        var approval = await ProposedAsync(s, "documents.record-render-failure", plan);
        await MakeApproverAdminAsync(s);

        using var response = await ApproveAsync(s, approval, await ApproverAsync(s, ApproverScopes + " setup.admin identity.admin sales.post customer.write"));

        var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(("auth.internal-command", "internal-command"), (error.Code, error.Rule));
        Assert.Contains("documents.record-render-failure", error.Message, StringComparison.Ordinal);
        Assert.Empty(await VersionsAsync(s));
        Assert.Empty(await s.Kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [other.CommandId], Ct));
    }

    [Fact]
    public async Task CL16_CL6a_nobody_sends_the_internal_command_or_restores_a_version()
    {
        // [SCENARIO] CL16, CL6a, on every shipped module: none may offer the kernel's restore.
        await using var s = await StartAsync(shipped: true);
        await UploadedAsync(s, P1, changed: true);
        await UploadedAsync(s, P2, changed: true);

        foreach (var suffix in new[] { "", "/simulate" })
        {
            var body = new JsonObject { ["commandId"] = Guid.NewGuid(), ["sha256"] = Sha(P1), ["length"] = P1.Length, ["mediaType"] = "image/png", ["width"] = 400, ["height"] = 120 };
            using var set = await CommandAsync(s, "documents.set-company-logo", body, suffix: suffix);
            Assert.Equal("auth.internal-command", (await ErrorAsync(set, HttpStatusCode.Forbidden)).Code);
        }

        using var restore = await CommandAsync(
            s, "record.restore-version", new JsonObject { ["commandId"] = Guid.NewGuid(), ["record"] = DocumentStreams.CompanyLogo(new CompanyId(Demo)).ToString(), ["version"] = 1 });
        Assert.Equal("contract.unknown-command", (await ErrorAsync(restore, HttpStatusCode.NotFound)).Code);
        Assert.Equal([Sha(P1), Sha(P2)], await VersionsAsync(s));
    }

    // --- CL18, CL19: reading ------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL18_CL19_the_logo_is_read_by_persons_of_its_company_only()
    {
        // [SCENARIO] CL18, CL19
        await using var s = await StartAsync();
        await GivenAsync(s.Kernel, CompanyB, CompanyPlan(CompanyB, "Beta OÜ", "87654321"));
        await UploadedAsync(s, P1, changed: true);

        using (var member = await SendAsync(s, HttpMethod.Get, Route, (await s.Host.SignInWebAsync(DevTenant.Accountant, "openid sales.post")).RequireAccessToken()))
        {
            Assert.Equal(P1, await member.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal((HttpStatusCode.OK, "image/png"), (member.StatusCode, member.Content.Headers.ContentType?.MediaType));
            Assert.Equal("attachment", member.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Equal("sandbox; default-src 'none'", string.Join(";", member.Headers.GetValues("Content-Security-Policy")));
            Assert.Equal("nosniff", Assert.Single(member.Headers.GetValues("X-Content-Type-Options")));
        }

        using (var agent = await SendAsync(s, HttpMethod.Get, Route, await AgentAsync(s)))
        {
            Assert.Equal("read.untrusted-content", (await ErrorAsync(agent, HttpStatusCode.Forbidden)).Code);
        }

        using (var other = await SendAsync(s, HttpMethod.Get, Route, company: CompanyB))
        {
            Assert.Equal("company-logo.not-set", (await ErrorAsync(other, HttpStatusCode.NotFound)).Code);
        }

        Assert.False(await StoredAsync(s, P1, CompanyB));
        Assert.Empty(await VersionsAsync(s, CompanyB));
        await UploadedAsync(s, P2, changed: true, company: CompanyB);
        Assert.False(await StoredAsync(s, P2));
        await ClearAsync(s);
        using var cleared = await SendAsync(s, HttpMethod.Get, Route);
        Assert.Equal("company-logo.not-set", (await ErrorAsync(cleared, HttpStatusCode.NotFound)).Code);
        Assert.Equal([Sha(P2)], await VersionsAsync(s, CompanyB));
    }

    // --- CL39 to CL43: the picture of a waiting approval (#920) -----------------------------------------------------------------------------------------

    private static string WaitingRoute(Guid approval) => $"{Route}/approvals/{approval:D}";

    private static Task<HttpResponseMessage> GetWaitingAsync(Started s, Guid approval, string token, Guid? company = null) =>
        SendAsync(s, HttpMethod.Get, WaitingRoute(approval), token, company: company);

    /// <summary>Uploads <paramref name="file"/> under a rule that a second person approves logos; the approval that waits.</summary>
    private static async Task<Guid> WaitingUploadAsync(Started s, byte[] file)
    {
        var policy = await s.Kernel.ExecuteAsync(
            Seed(Demo) with { Actor = new Actor("test-owner", ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance("Two pairs of eyes") },
            CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("logo-approval", ActorKind.Person, "documents.set-company-logo", AutonomyLevel.ApprovalRequired)])),
            Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));
        using var response = await UploadAsync(s, file);
        return (await BodyAsync(response, HttpStatusCode.Accepted))["approvalId"]!.GetValue<Guid>();
    }

    private static async Task<string> AdminApproverAsync(Started s)
    {
        await MakeApproverAdminAsync(s);
        return await ApproverAsync(s, ApproverScopes);
    }

    [Fact]
    public async Task CL39_the_approver_reads_the_picture_that_waits_not_the_logo_in_use()
    {
        // [SCENARIO] CL39: P1 is in use, P2 waits.
        await using var s = await StartAsync();
        await UploadedAsync(s, P1, changed: true);
        var approval = await WaitingUploadAsync(s, P2);
        var approver = await AdminApproverAsync(s);

        using var current = await SendAsync(s, HttpMethod.Get, Route, approver);
        using var waiting = await GetWaitingAsync(s, approval, approver);

        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        Assert.Equal(P2, await waiting.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(P1, await current.Content.ReadAsByteArrayAsync(Ct));

        // The same headers as the logo in use has: a download that a browser neither sniffs nor runs.
        Assert.Equal("image/png", waiting.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", waiting.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("sandbox; default-src 'none'", string.Join(";", waiting.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", Assert.Single(waiting.Headers.GetValues("X-Content-Type-Options")));
        string[] Security(HttpResponseMessage r) =>
        [
            .. r.Headers.Concat(r.Content.Headers).Where(h => h.Key is not ("Date" or "Content-Length" or "ETag"))
                .Select(h => $"{h.Key}: {string.Join(",", h.Value)}").Where(h => !h.Contains("trace", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal),
        ];
        Assert.Equal(Security(current), Security(waiting));
        Assert.Equal([Sha(P1)], await VersionsAsync(s));
    }

    [Fact]
    public async Task CL40_only_a_person_who_may_upload_the_logo_now_reads_it()
    {
        // [SCENARIO] CL40: the scope, the role at this moment, and never an agent, with whatever rights.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P1);
        var approver = await AdminApproverAsync(s);

        using (var noScope = await GetWaitingAsync(s, approval, await ApproverAsync(s, "openid approval.decide documents.write sales.post")))
        {
            var error = await ErrorAsync(noScope, HttpStatusCode.Forbidden);
            Assert.Equal(("auth.missing-scope", NewDayScopes.DocumentsAdmin), (error.Code, error.Rule));
        }

        using (var agent = await GetWaitingAsync(s, approval, await AgentAsync(s)))
        {
            Assert.Equal("read.untrusted-content", (await ErrorAsync(agent, HttpStatusCode.Forbidden)).Code);
        }

        using (var control = await GetWaitingAsync(s, approval, approver))
        {
            Assert.Equal(P1, await control.Content.ReadAsByteArrayAsync(Ct));
        }

        await GivenAsync(s.Kernel, Guid.Empty, new RemoveRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        using var demoted = await GetWaitingAsync(s, approval, approver);
        Assert.Equal("auth.not-permitted", (await ErrorAsync(demoted, HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task CL40_the_person_who_uploaded_the_picture_reads_it_too()
    {
        // The spec's section on #920: who may see it is who may approve it (E2), "except that the person who uploaded it may
        // see it too". UploadAsync uploads as s.Person.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P2);

        using var own = await GetWaitingAsync(s, approval, s.Person);

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(P2, await own.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task A_plan_that_sets_the_logo_twice_shows_the_picture_it_leaves()
    {
        // Not a scenario of the spec; the implementation's choice (#920): approving runs the steps in order, so what the
        // approver must see is the last picture, the one the logo ends with.
        await using var s = await StartAsync();
        var (tenant, company) = (new TenantId(DevTenant.TenantId), new CompanyId(Demo));
        await s.Content.PutAsync(tenant, company, P1, Ct);
        await s.Content.PutAsync(tenant, company, P2, Ct);
        var approval = await ProposedAsync(
            s,
            "documents.set-company-logo",
            new SetCompanyLogo(Guid.NewGuid(), Sha(P1), P1.Length, "image/png", 400, 120),
            new SetCompanyLogo(Guid.NewGuid(), Sha(P2), P2.Length, "image/png", 300, 100));

        using var waiting = await GetWaitingAsync(s, approval, await AdminApproverAsync(s));

        Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        Assert.Equal(P2, await waiting.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task CL41_an_approval_that_is_unknown_of_another_company_or_without_a_logo_is_not_found()
    {
        // [SCENARIO] CL41: three times the same answer, so it does not say what else waits, or where.
        await using var s = await StartAsync();
        await GivenAsync(s.Kernel, CompanyB, CompanyPlan(CompanyB, "Beta OÜ", "87654321"));
        var logo = await WaitingUploadAsync(s, P1);
        var approver = await AdminApproverAsync(s);
        var other = await ProposedAsync(s, "customer.update", new NewDay.Modules.Sales.UpdateCustomer(Guid.NewGuid(), Acme, Name: "Acme Grupp OÜ"));

        var answers = new List<string>();
        foreach (var (approval, company) in new[] { (Guid.NewGuid(), Demo), (logo, CompanyB), (other, Demo) })
        {
            using var response = await GetWaitingAsync(s, approval, approver, company);
            var error = await ErrorAsync(response, HttpStatusCode.NotFound);
            Assert.Equal(("approval.not-found", "approvalId"), (error.Code, error.Field));
            answers.Add((await response.Content.ReadAsStringAsync(Ct)).Replace(approval.ToString("D"), "(id)", StringComparison.OrdinalIgnoreCase));
        }

        Assert.Single(answers.Distinct(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CL42_the_picture_is_gone_once_the_approval_is_answered(bool approve)
    {
        // [SCENARIO] CL42: the bytes are still in the store, but no longer shown as what waits.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P1);
        var approver = await AdminApproverAsync(s);
        using (var before = await GetWaitingAsync(s, approval, approver))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        }

        using (var answered = approve
            ? await ApproveAsync(s, approval, approver)
            : await CommandAsync(s, "approval.reject", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval, ["reason"] = "incorrect" }, approver))
        {
            await BodyAsync(answered);
        }

        using var gone = await GetWaitingAsync(s, approval, approver);

        var error = await ErrorAsync(gone, HttpStatusCode.NotFound);
        Assert.Equal(("approval.not-pending", "approvalId", approve ? "approved" : "rejected"), (error.Code, error.Field, error.Args?["status"]?.ToString()));
        Assert.True(await StoredAsync(s, P1));
        string?[] versions = approve ? [Sha(P1)] : [];
        Assert.Equal(versions, await VersionsAsync(s));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CL43_a_waiting_picture_whose_bytes_are_missing_or_changed_is_said_to_be_damaged(bool changed)
    {
        // [SCENARIO] CL43: a person must never approve one picture and see another.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P1);
        var approver = await AdminApproverAsync(s);
        await (changed ? ReplaceBytesAsync(s, P1, P2) : RemoveBytesAsync(s, P1));

        using var response = await GetWaitingAsync(s, approval, approver);

        Assert.Equal("company-logo.content-damaged", (await ErrorAsync(response, HttpStatusCode.InternalServerError)).Code);
        using var agent = await GetWaitingAsync(s, approval, await AgentAsync(s));
        Assert.Equal("read.untrusted-content", (await ErrorAsync(agent, HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task CL39a_a_waiting_jpeg_is_shown_as_it_was_uploaded()
    {
        // [SCENARIO] CL39a (review of #1011): the other type a logo may have, byte for byte with a camera's place and thumbnail
        // (decision 11).
        await using var s = await StartAsync();
        var file = TestJpeg.With(TestJpeg.Exif());
        var approval = await WaitingUploadAsync(s, file);

        using var waiting = await GetWaitingAsync(s, approval, await AdminApproverAsync(s));

        Assert.Equal(
            (HttpStatusCode.OK, "image/jpeg", "logo.jpg"),
            (waiting.StatusCode, waiting.Content.Headers.ContentType?.MediaType, waiting.Content.Headers.ContentDisposition?.FileName?.Trim('"')));
        Assert.Equal(file, await waiting.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task CL41b_a_waiting_picture_is_read_with_the_check_of_the_other_reads_of_its_approval()
    {
        // [SCENARIO] CL41b (review of #1011): the route uses the same check as the other reads of an approval. To an approver who
        // may not read this one it is not there, with the answer an unknown approval gets; to one who may, it is the picture.
        await using var s = await StartAsync();
        await s.Content.PutAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), P1, Ct);
        var approval = await ProposedAsync(
            s,
            "documents.set-company-logo",
            new SetCompanyLogo(Guid.NewGuid(), Sha(P1), P1.Length, "image/png", 400, 120),
            new InvitePerson(Guid.NewGuid(), Guid.NewGuid(), "invited.person@example.com", DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), [new RoleGrant("Accountant")], "Invited Person"));
        var approver = await AdminApproverAsync(s);
        var admin = await s.Host.SignInWebAsync(DevTenant.Accountant, ApproverScopes + " " + NewDayScopes.IdentityAdmin);
        Assert.Contains(NewDayScopes.IdentityAdmin, admin.Scopes);

        Assert.Equal(await NotFoundAsync(s, Guid.NewGuid(), approver), await NotFoundAsync(s, approval, approver));

        using var shown = await GetWaitingAsync(s, approval, admin.RequireAccessToken());
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        Assert.Equal(P1, await shown.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task CL41a_the_same_company_in_another_tenant_has_no_such_approval()
    {
        // [SCENARIO] CL41a (review of #1011). In development and tests every tenant shares one kernel database, whose reads do not
        // filter by tenant (#266), and here the other tenant holds the same picture for a company of the same id: only the tenant
        // tells them apart.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P1);
        await s.Content.PutAsync(new TenantId(OtherTenant), new CompanyId(Demo), P1, Ct);
        var outsider = await OutsiderAsync(s);

        Assert.Equal(await NotFoundAsync(s, Guid.NewGuid(), outsider), await NotFoundAsync(s, approval, outsider));

        using var own = await GetWaitingAsync(s, approval, await AdminApproverAsync(s));
        Assert.Equal(P1, await own.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task CL43a_a_waiting_picture_whose_stored_command_no_longer_reads_is_said_to_be_damaged()
    {
        // [SCENARIO] CL43a (review of #1011): the stored command names the picture; when it no longer reads as one, no other
        // picture is shown.
        await using var s = await StartAsync();
        var approval = await WaitingUploadAsync(s, P1);
        var approver = await AdminApproverAsync(s);
        var stream = Approvals.Stream(new CompanyId(Demo), approval);
        await using (var connection = new NpgsqlConnection(s.Database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "UPDATE stream SET state = jsonb_set(state, '{steps,0,input,length}', '\"many\"'::jsonb, false) "
                + "WHERE category = @category AND key = @key AND state #> '{steps,0,input,length}' IS NOT NULL",
                connection);
            command.Parameters.AddWithValue("category", stream.Category);
            command.Parameters.AddWithValue("key", stream.Key);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        using var response = await GetWaitingAsync(s, approval, approver);

        Assert.Equal("company-logo.content-damaged", (await ErrorAsync(response, HttpStatusCode.InternalServerError)).Code);
    }

    [Fact]
    public async Task CL47_every_file_the_documents_routes_hand_out_is_kept_in_no_cache()
    {
        // [SCENARIO] CL47 (review of #1011): what was read with the caller's rights of this moment, such as a picture that waits,
        // is not read again from a cache once the approval is answered or the rights are gone.
        await using var s = await StartAsync();
        await UploadedAsync(s, P1, changed: true);
        await PostInvoiceAsync(s);
        var status = await StatusAsync(s, "SI-1", "rendered");
        var approval = await WaitingUploadAsync(s, P2);
        var approver = await AdminApproverAsync(s);

        using var current = await SendAsync(s, HttpMethod.Get, Route);
        using var waiting = await GetWaitingAsync(s, approval, approver);
        using var preview = await PreviewAsync(s, "html");
        using var content = await SendAsync(s, HttpMethod.Get, $"/attachments/{(string?)status["attachmentId"]}/content");

        foreach (var (what, response) in new[] { ("logo", current), ("waiting logo", waiting), ("preview", preview), ("attachment", content) })
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{what}: HTTP {(int)response.StatusCode}");
            Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true }, $"{what}: Cache-Control is '{response.Headers.CacheControl}'");
        }
    }

    private static readonly Guid OtherTenant = new("0d000000-0000-4000-8000-0000000920f2");

    private const string Outsider = "outsider@dev";

    /// <summary>The answer for an approval that is not there, with its id taken out.</summary>
    private static async Task<string> NotFoundAsync(Started s, Guid approval, string token)
    {
        using var response = await GetWaitingAsync(s, approval, token);
        var error = await ErrorAsync(response, HttpStatusCode.NotFound);
        Assert.Equal(("approval.not-found", "approvalId"), (error.Code, error.Field));
        return (await response.Content.ReadAsStringAsync(Ct)).Replace(approval.ToString("D"), "(id)", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A person of another tenant only, with every role there, signed in on the web with the approver's scopes.</summary>
    private static async Task<string> OutsiderAsync(Started s)
    {
        await s.Host.UpdateIdentityAsync(db =>
        {
            var person = Guid.NewGuid();
            var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);
            db.Tenants.Add(new TenantRecord { Id = OtherTenant, Slug = "other", Name = "Other tenant" });
            db.Persons.Add(new PersonRecord { Id = person, Issuer = DevTenant.DevIssuer, Subject = Outsider, Email = Outsider, DisplayName = "Outsider" });
            db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, Name = "Everything", Commands = ["*"] });
            db.Roles.Add(new RoleRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, Name = "Admin", PermissionSets = ["Everything"] });
            db.RoleAssignments.Add(new RoleAssignmentRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, PrincipalId = person, Role = "Admin", ValidFrom = since });
            db.Memberships.Add(new MembershipRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, PersonId = person, Status = MembershipStatus.Active, ValidFrom = since, GrantedBy = "test" });
            return Task.CompletedTask;
        });
        var signIn = await s.Host.SignInWebAsync(Outsider, ApproverScopes);
        Assert.Contains(NewDayScopes.DocumentsAdmin, signIn.Scopes);
        return signIn.RequireAccessToken();
    }

    // --- CL33a: an agent's preview --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CL33a_an_agents_html_preview_has_no_image_but_its_pdf_has()
    {
        // [SCENARIO] CL33a
        await using var s = await StartAsync();
        await UploadedAsync(s, P1, changed: true);
        Assert.Equal(Sha(P1), (await PostInvoiceAsync(s)).Logo?.Sha256);
        await StatusAsync(s, "SI-1", "rendered");
        var agent = await AgentAsync(s);
        s.Pdf.Pages.Clear();

        async Task<string> HtmlAsync(string token)
        {
            using var response = await PreviewAsync(s, "html", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync(Ct);
        }

        var (person, machine) = (await HtmlAsync(s.Person), await HtmlAsync(agent));
        Assert.Contains(Convert.ToBase64String(P1), WebUtility.HtmlDecode(person), StringComparison.Ordinal);
        Assert.DoesNotContain("<img", machine, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("data:image", machine, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Regex.Replace(person, "<img\\b[^>]*>", ""), machine);
        using (var pdf = await PreviewAsync(s, "pdf", agent))
        {
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        }

        Assert.Contains(Convert.ToBase64String(P1), WebUtility.HtmlDecode(Assert.Single(s.Pdf.Pages)), StringComparison.Ordinal);

        // With the bytes gone, the agent's HTML does not notice: the store is not read (decision 12).
        await RemoveBytesAsync(s, P1);
        Assert.Equal(machine, await HtmlAsync(agent));
    }

    // --- Invariant ----------------------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Property_every_logo_a_version_names_is_in_the_store_also_after_uploads_at_the_same_time()
    {
        // [INVARIANT] Good, broken, simulated and an agent's uploads together, in rounds; each version names a stored file, and
        // there are as many versions as answers that said "changed".
        await using var s = await StartAsync();
        var agent = await AgentAsync(s);
        var broken = LogoFiles.Unreadable["png: one byte too little"];
        var fromAgent = TestPng.Create(17, 9);
        var simulatedOnly = TestPng.Create(19, 7);
        var changes = 0;
        for (var round = 0; round < 4; round++)
        {
            var answers = await Task.WhenAll(
                UploadAsync(s, P1),
                UploadAsync(s, P2),
                UploadAsync(s, LogoFiles.J1),
                UploadAsync(s, broken),
                UploadAsync(s, simulatedOnly, "?simulate=true"),
                UploadAsync(s, fromAgent, token: agent));
            for (var i = 0; i < answers.Length; i++)
            {
                using var answer = answers[i];
                var body = JsonNode.Parse(await answer.Content.ReadAsStringAsync(Ct))!;
                Assert.Equal(i == 3 ? HttpStatusCode.UnprocessableEntity : i == 5 ? HttpStatusCode.Forbidden : HttpStatusCode.OK, answer.StatusCode);
                changes += i < 3 && (bool)body["changed"]! ? 1 : 0;
            }
        }

        var versions = await VersionsAsync(s);
        Assert.Equal(changes, versions.Length);
        Assert.Equal(3, versions.Distinct().Count());
        foreach (var file in new[] { P1, P2, LogoFiles.J1 })
        {
            Assert.Contains(Sha(file), versions);
            Assert.True(await StoredAsync(s, file));
        }

        Assert.False(await StoredAsync(s, broken) || await StoredAsync(s, fromAgent) || await StoredAsync(s, simulatedOnly));
    }
}
