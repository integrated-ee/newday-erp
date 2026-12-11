using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EE.Tests;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md (#699) on the real host with every shipped module, identity and the PostgreSQL
/// kernel (needs Docker; each test its own database): the access check and the 422 (CA7, CA13), tenant-level commands in
/// an archived company's session (CA22), reads (CA27), the company list over REST and MCP (CA28–CA31), the pack update run
/// (CA41) and the roles and the agent (CA62–CA64). Company A is the dev tenant's demo company id; B and C are two more.
/// The pack update worker is off; CA41 drives <see cref="PackUpdateRunner"/> itself.
/// </summary>
public sealed class CompanyArchiveHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid setup.admin customer.write sales.post identity.admin";

    private const string TrialCopy = "Trial copy";

    private static readonly Guid A = Demo;

    private static readonly Guid B = new("0d000000-0000-4000-8000-0000000006b2");

    private static readonly Guid C = new("0d000000-0000-4000-8000-0000000006c3");

    private static readonly Guid AcmeOfA = new("00000000-0000-4000-8000-0000000006a9");

    private static readonly string AId = A.ToString("D");

    private static readonly string Off = FinanceServer.CheckIntervalKey + "=00:00:00";

    private static TenantId Tenant => new(DevTenant.TenantId);

    private async Task<IdentityTestHost> HostAsync(string? database = null, EstonianPackHistoryModule? history = null) =>
        await IdentityTestHost.StartOnDatabaseAsync(
            database ?? await postgres.CreateDatabaseAsync(),
            modules: history is null ? [.. global::NewDay.Server.Distribution.Modules()] : [.. global::NewDay.Server.Distribution.Modules(), history],
            settings: [Off, "Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-archive-" + Guid.NewGuid().ToString("N"))]);

    /// <summary>A host with A ("Alfa OÜ"), B ("Beta AS") and C ("Gamma OÜ"), each on the Estonian pack with 2026 open.</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> ThreeCompaniesAsync()
    {
        var host = await HostAsync();
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, A, CompanyPlan(A, "Alfa OÜ", "11111111"));
            await GivenAsync(kernel, B, CompanyPlan(B, "Beta AS", "22222222"));
            await GivenAsync(kernel, C, CompanyPlan(C, "Gamma OÜ", "33333333"));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostRawAsync(IdentityTestHost host, string token, string command, JsonObject body, string? company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + command) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<TypedError> RefusalAsync(IdentityTestHost host, string token, string command, JsonObject body, string? company, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + command) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        using var response = await host.Client.SendAsync(request, Ct);
        return await ErrorAsync(response, expected);
    }

    /// <summary>
    /// The single error of a command the kernel refuses: 422 with the command result as its body (nothing committed), read
    /// as the other host tests of kernel refusals read it.
    /// </summary>
    private static async Task<TypedError> KernelRefusalAsync(IdentityTestHost host, string token, string command, JsonObject body, string? company)
    {
        var (status, text) = await PostRawAsync(host, token, command, body, company);
        Assert.True(status == HttpStatusCode.UnprocessableEntity, $"POST /commands/{command} must be refused 422; got {(int)status}: {text}");
        var result = JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options)!;
        Assert.False(result.Committed);
        return Assert.Single(result.Errors);
    }

    private static JsonObject Archive(string reason = TrialCopy) => Because(new JsonObject { ["commandId"] = Guid.NewGuid() }, reason);

    private static Task<CommandResult> ArchiveAsync(IdentityTestHost host, string token, Guid company, string reason = TrialCopy) =>
        PostCommandAsync(host, token, "company.archive", Archive(reason), company.ToString("D"));

    private static Task<CommandResult> UnarchiveAsync(IdentityTestHost host, string token, Guid company) =>
        PostCommandAsync(host, token, "company.unarchive", Archive("Back in use"), company.ToString("D"));

    private static JsonObject NewCustomer(Guid customer) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = customer,
        ["name"] = "Saare Kala OÜ",
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
    };

    /// <summary>The rows of a company list as (id, name, archived); archived is null when the member is missing.</summary>
    private static (string? Id, string? Name, bool? Archived)[] Rows(JsonNode? list) =>
        [.. Arr(list).Select(Obj).Select(r => (Str(r["id"]), Str(r["name"]), r["archived"] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : (bool?)null))
            .OrderBy(r => r.Item2, StringComparer.Ordinal)];

    // ---- CA7, CA13, CA22 ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("company.archive")]
    [InlineData("company.unarchive")]
    public async Task CA7_over_REST_without_a_company_the_access_check_answers_400_company_required(string command)
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        var error = await RefusalAsync(host, admin, command, Archive(), company: null, HttpStatusCode.BadRequest);

        Assert.Equal((AccessErrorCodes.CompanyRequired, "companyId"), (error.Code, error.Field));
        Assert.Contains((AId, "Alfa OÜ", (bool?)false), Rows(await OkAsync(host, ReadPaths.Companies, admin)));
    }

    [Fact]
    public async Task CA7_over_MCP_without_a_company_company_archive_is_refused_as_REST_refuses_it()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        await SetAgentCommandsAsync(host, commands => [.. commands, "company.*"]);
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, agent);

        var tool = await CallAsync(mcp, "company_archive", Archive());
        using var rest = new HttpRequestMessage(HttpMethod.Post, "/commands/company.archive") { Content = new StringContent(Archive().ToJsonString(), Encoding.UTF8, "application/json") };
        rest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", agent);
        using var response = await host.Client.SendAsync(rest, Ct);

        var error = await AssertSameRefusalAsync(response, tool, "company_archive without a company");
        Assert.Equal((AccessErrorCodes.CompanyRequired, "companyId"), (Str(error["code"]), Str(error["field"])));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CA13_over_REST_a_command_in_an_archived_company_is_422_company_archived_and_nothing_is_saved()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);
        var customer = Guid.NewGuid();

        var error = await KernelRefusalAsync(host, admin, "customer.create", NewCustomer(customer), AId);

        Assert.Equal((CompanyArchiveErrorCodes.Archived, null, "company-not-archived"), (error.Code, error.Field, error.Rule));
        Assert.Equal("customer.create", error.Args?["command"]);
        Assert.Equal("company.unarchive", error.Suggestion?.Command);
        Assert.DoesNotContain(customer.ToString("D"), Column(await OkAsync(host, "/queries/customer.list", admin, AId), "id"));
    }

    [Fact]
    public async Task CA13_the_same_command_in_B_is_accepted_while_A_is_archived()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);

        var created = await PostCommandAsync(host, admin, "customer.create", NewCustomer(Guid.NewGuid()), B.ToString("D"));

        Assert.True(created.Committed);
    }

    [Fact]
    public async Task CA22_tenant_level_commands_with_the_archived_companys_header_are_accepted()
    {
        var (host, kernel) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var archived = await ArchiveAsync(host, admin, A);
        var newCompany = Guid.NewGuid();

        var created = await PostCommandAsync(host, admin, "company.create", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["companyId"] = newCompany,
            ["name"] = "Delta OÜ",
            ["registrationNo"] = "44444444",
            ["baseCurrency"] = "EUR",
            ["country"] = "XX",
            ["fiscalYearStart"] = "2026-01-01",
            ["baseCurrencyDecimals"] = 2,
        }, AId);
        var invited = await PostCommandAsync(host, admin, "identity.invite-person", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = Guid.NewGuid(),
            ["email"] = "auditor@example.com",
            ["expiresOn"] = "2027-12-31",
            ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant", ["companies"] = new JsonArray(AId) }),
        }, AId);

        Assert.True(created.Committed && invited.Committed);
        Assert.NotNull(await kernel.StateAsync<CompanyState>(FinanceStreams.Company(new CompanyId(newCompany)), Ct));

        // They run with no company of the session (company.create in the company it creates), so neither is A's: not in
        // A's audit and not in A's activity log.
        var (createId, inviteId) = (created.Steps[0].CommandId, invited.Steps[0].CommandId);
        var audits = await kernel.FindAuditAsync(Tenant, [createId, inviteId], Ct);
        Assert.Equal(new CompanyId(newCompany), Assert.Single(audits, a => a.CommandId == createId).Company);
        Assert.Equal(new CompanyId(Guid.Empty), Assert.Single(audits, a => a.CommandId == inviteId).Company);
        var activityOfA = Column(await OkAsync(host, "/queries/activity.list?limit=500", admin, AId), "id");
        Assert.DoesNotContain(createId.ToString("D"), activityOfA);
        Assert.DoesNotContain(inviteId.ToString("D"), activityOfA);
        Assert.Contains(archived.Steps[0].CommandId.ToString("D"), activityOfA);
    }

    // ---- CA27 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CA27_reads_in_an_archived_company_answer_as_before_and_the_activity_log_shows_the_archive_with_its_reason()
    {
        var (host, kernel) = await ThreeCompaniesAsync();
        await using var _host = host;
        await GivenAsync(kernel, A, Customer(AcmeOfA, "Acme OÜ", "10000001"));
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await PostCommandAsync(host, admin, "sales.post-invoice", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["customerId"] = AcmeOfA,
            ["postingDate"] = "2026-11-05",
            ["lines"] = new JsonArray(new JsonObject { ["description"] = "Consulting", ["quantity"] = 3, ["unitPrice"] = 100.00m, ["productGroup"] = "SERVICES", ["taxCategory"] = "STANDARD" }),
        }, AId);
        var invoice = Obj(await OkAsync(host, "/records/sales-invoice/SI-1", admin, AId));
        string[] paths =
        [
            "/queries/customer.list", "/queries/account.list", "/queries/sales.invoice-list", "/queries/journal.list",
            "/records/sales-invoice/SI-1", "/records/customer/" + AcmeOfA.ToString("D"), "/history/" + Str(invoice["stream"]),
        ];
        var before = new List<string>();
        foreach (var path in paths)
        {
            before.Add((await OkAsync(host, path, admin, AId)).ToJsonString());
        }

        var activityBefore = Arr(await OkAsync(host, "/queries/activity.list?limit=500", admin, AId)).Select(r => Str(Obj(r)["id"])).ToArray();
        var archive = await ArchiveAsync(host, admin, A);

        for (var i = 0; i < paths.Length; i++)
        {
            Assert.Equal(before[i], (await OkAsync(host, paths[i], admin, AId)).ToJsonString());
        }

        var activity = Arr(await OkAsync(host, "/queries/activity.list?limit=500", admin, AId)).Select(Obj).ToArray();
        var row = Assert.Single(activity, r => Str(r["id"]) == archive.Steps[0].CommandId.ToString("D"));
        Assert.Equal(("company.archive", TrialCopy), (Str(row["command"]), Str(row["reason"])));
        Assert.All(activityBefore, id => Assert.Contains(activity, r => Str(r["id"]) == id));
    }

    // ---- CA28–CA31 the company list -------------------------------------------------------------------------------------

    [Fact]
    public async Task CA28_the_company_list_leaves_the_archived_company_out_and_says_archived_false_for_the_others()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);

        var rows = Rows(await OkAsync(host, ReadPaths.Companies, admin));

        Assert.Equal([(B.ToString("D"), "Beta AS", false), (C.ToString("D"), "Gamma OÜ", false)], rows);
    }

    [Fact]
    public async Task CA28_before_any_archive_every_company_is_listed_with_archived_false()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        var rows = Rows(await OkAsync(host, ReadPaths.Companies, admin));

        Assert.Equal([(AId, "Alfa OÜ", false), (B.ToString("D"), "Beta AS", false), (C.ToString("D"), "Gamma OÜ", false)], rows);
    }

    [Theory]
    [InlineData("?includeArchived=true")]
    [InlineData("?includeArchived=True")]
    public async Task CA29_with_includeArchived_the_list_has_all_three_and_A_says_archived_true(string query)
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);

        var rows = Rows(await OkAsync(host, ReadPaths.Companies + query, admin));

        Assert.Equal([(AId, "Alfa OÜ", true), (B.ToString("D"), "Beta AS", false), (C.ToString("D"), "Gamma OÜ", false)], rows);
    }

    [Fact]
    public async Task CA29_includeArchived_false_is_the_default_list()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);

        var rows = Rows(await OkAsync(host, ReadPaths.Companies + "?includeArchived=false", admin));

        Assert.Equal([(B.ToString("D"), "Beta AS", false), (C.ToString("D"), "Gamma OÜ", false)], rows);
    }

    [Fact]
    public async Task CA28_CA29_MCP_list_companies_answers_what_the_route_answers_with_and_without_includeArchived()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid customer.write")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, agent);

        var without = await CallAsync(mcp, "list_companies", new JsonObject());
        using (var rest = await GetAsync(host, ReadPaths.Companies, agent))
        {
            await AssertSameAsRestAsync(rest, without, "list_companies");
        }

        var with = await CallAsync(mcp, "list_companies", new JsonObject { ["includeArchived"] = true });
        using (var rest = await GetAsync(host, ReadPaths.Companies + "?includeArchived=true", agent))
        {
            await AssertSameAsRestAsync(rest, with, "list_companies with includeArchived");
        }

        Assert.DoesNotContain(AId, Column(Structured(without)["items"], "id"));
        Assert.Contains((AId, "Alfa OÜ", (bool?)true), Rows(Structured(with)["items"]));
    }

    [Fact]
    public async Task CA30_includeArchived_does_not_widen_which_companies_a_caller_may_see()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await PostCommandAsync(host, admin, "identity.assign-role", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["personId"] = DevTenant.AccountantPersonId,
            ["role"] = "Accountant",
            ["companies"] = new JsonArray(AId, B.ToString("D")),
        });
        await ArchiveAsync(host, admin, A);
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post")).RequireAccessToken();

        var rows = Rows(await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", accountant));

        Assert.Equal([(AId, "Alfa OÜ", true), (B.ToString("D"), "Beta AS", false)], rows);
        Assert.Equal([(B.ToString("D"), "Beta AS", false)], Rows(await OkAsync(host, ReadPaths.Companies, accountant)));
    }

    [Fact]
    public async Task CA31_after_the_unarchive_A_is_listed_again_with_archived_false()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);

        await UnarchiveAsync(host, admin, A);

        Assert.Equal([(AId, "Alfa OÜ", false), (B.ToString("D"), "Beta AS", false), (C.ToString("D"), "Gamma OÜ", false)], Rows(await OkAsync(host, ReadPaths.Companies, admin)));
        Assert.Contains((AId, "Alfa OÜ", (bool?)false), Rows(await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", admin)));
    }

    // ---- CA41 the pack update run ---------------------------------------------------------------------------------------

    [Fact]
    public async Task CA41_the_pack_update_run_brings_B_up_to_date_leaves_archived_A_alone_and_after_the_unarchive_brings_A()
    {
        var history = new EstonianPackHistoryModule();
        await using var host = await HostAsync(history: history);
        var kernel = KernelOf(host);
        history.Version = 11;
        foreach (var (company, name, registration) in new[] { (A, "Alfa OÜ", "11111111"), (B, "Beta AS", "22222222") })
        {
            await GivenAsync(kernel, company,
                new CreateCompany(Guid.NewGuid(), company, name, registration, "EUR", "EE", new DateOnly(2026, 1, 1)),
                new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));
        }

        history.Version = null;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);
        var runner = new PackUpdateRunner(kernel, kernel, kernel.Catalog, TimeProvider.System, new PackUpdateFailures());
        RecordedEvent[] logBefore = [.. await kernel.ReadLogAsync(Ct)];
        var aBefore = KernelJson.Canonical(await AppliedAsync(kernel, A));

        await runner.RunAsync(Tenant, Ct);

        // B: the automatic part applied (steps held for a person keep Version at 11; Auto records the run), as AP50 asserts.
        RecordedEvent[] written = [.. (await kernel.ReadLogAsync(Ct)).Skip(logBefore.Length)];
        var b = await AppliedAsync(kernel, B);
        Assert.Equal(11, b?.Version);
        Assert.NotNull(b?.Auto);
        Assert.True(b.Auto.Version > 11, $"B must get its additions; its automatic update is to {b.Auto.Version}.");
        Assert.Equal((11, false), (b.Auto.FromVersion, b.Auto.Acknowledged));
        Assert.Empty(b.Auto.Refused);
        var applied = Assert.Single(written, e => e.Event is CountryPackAdditionsApplied);
        Assert.Equal(b.Auto.Version, ((CountryPackAdditionsApplied)applied.Event).Version);
        Assert.Equal(new CompanyId(B), Assert.Single(await kernel.FindAuditAsync(Tenant, [applied.CommandId], Ct)).Company);

        // A: no change at all and no refusal record.
        Assert.Equal(aBefore, KernelJson.Canonical(await AppliedAsync(kernel, A)));
        Assert.Null((await AppliedAsync(kernel, A))?.Auto);
        Assert.DoesNotContain(written, e => e.Event is CountryPackAdditionsRefused);
        var ids = written.Select(e => e.CommandId).Distinct().ToArray();
        Assert.DoesNotContain(await kernel.FindAuditAsync(Tenant, ids, Ct), a => a.Company == new CompanyId(A));

        await UnarchiveAsync(host, admin, A);
        await runner.RunAsync(Tenant, Ct);

        var a = await AppliedAsync(kernel, A);
        Assert.Equal((b.Auto.FromVersion, b.Auto.Version), (a?.Auto?.FromVersion, a?.Auto?.Version));
    }

    private static async Task<AppliedSetupPackState?> AppliedAsync(PostgresKernel kernel, Guid company) =>
        (await kernel.GetStateAsync(Tenant, FinanceStreams.SetupPack(new CompanyId(company), EstonianLocalizationModule.PackCode), Ct))?.State as AppliedSetupPackState;

    // ---- CA62–CA64 roles and the agent ----------------------------------------------------------------------------------

    [Fact]
    public async Task CA62_the_administrator_may_archive_and_the_accountant_is_refused_missing_scope()
    {
        var (host, kernel) = await ThreeCompaniesAsync();
        await using var _host = host;
        var accountantToken = await host.SignInWebAsync(DevTenant.Accountant, "openid setup.admin customer.write");
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        // A bookkeeping role cannot carry setup.admin.
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, accountantToken.Scopes);
        var refused = await RefusalAsync(host, accountantToken.RequireAccessToken(), "company.archive", Archive(), AId, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, refused.Code);
        Assert.Contains(AId, Column(await OkAsync(host, ReadPaths.Companies, admin), "id"));

        var archived = await ArchiveAsync(host, admin, A);

        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [archived.Steps[0].CommandId], Ct));
        Assert.Equal(("company.archive", new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), new CompanyId(A)), (audit.CommandName, audit.Actor, audit.Company));
    }

    [Fact]
    public async Task CA62_a_caller_with_the_scope_but_no_role_that_covers_A_is_refused_not_permitted()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await PostCommandAsync(host, admin, "identity.assign-role", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["personId"] = DevTenant.AccountantPersonId,
            ["role"] = "Admin",
            ["companies"] = new JsonArray(B.ToString("D")),
        });
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid setup.admin");
        Assert.Contains(NewDayScopes.SetupAdmin, token.Scopes);

        var refused = await RefusalAsync(host, token.RequireAccessToken(), "company.archive", Archive(), AId, HttpStatusCode.Forbidden);
        var inB = await PostCommandAsync(host, token.RequireAccessToken(), "company.archive", Archive(), B.ToString("D"));

        Assert.Equal(AccessErrorCodes.NotPermitted, refused.Code);
        Assert.True(inB.Committed, "Control: the same caller archives B, which its Admin role covers.");
        Assert.Contains((AId, "Alfa OÜ", (bool?)false), Rows(await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", admin)));
    }

    [Fact]
    public async Task CA63_the_administrators_agent_archives_with_a_reason_and_its_unarchive_is_refused_needs_person()
    {
        var (host, kernel) = await ThreeCompaniesAsync();
        await using var _host = host;
        await SetAgentCommandsAsync(host, commands => [.. commands, "company.*"]);
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();

        var archived = await PostCommandAsync(host, agent, "company.archive", Archive("The agent archives the trial copy"), AId);
        var refused = await KernelRefusalAsync(host, agent, "company.unarchive", Archive("Back in use"), AId);

        Assert.True(archived.Committed && archived.Succeeded);
        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [archived.Steps[0].CommandId], Ct));
        Assert.Equal((ActorKind.Agent, "The agent archives the trial copy"), (audit.Actor.Kind, audit.Provenance.Reason));
        Assert.Equal((CompanyArchiveErrorCodes.UnarchiveNeedsPerson, "person-required"), (refused.Code, refused.Rule));
        Assert.DoesNotContain(AId, Column(await OkAsync(host, ReadPaths.Companies, agent), "id"));
    }

    [Fact]
    public async Task CA64_over_MCP_the_agent_does_not_see_A_and_a_command_naming_A_is_refused_company_archived_with_the_person_next_step()
    {
        var (host, _) = await ThreeCompaniesAsync();
        await using var _host = host;
        await SetAgentCommandsAsync(host, commands => [.. commands, "customer.*"]);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await ArchiveAsync(host, admin, A);
        var agent = (await host.SignInMcpAsync(DevTenant.Admin, "openid customer.write")).RequireAccessToken();

        await using (var mcp = await ConnectAsync(host, agent))
        {
            var listed = Column(Structured(await CallAsync(mcp, "list_companies", new JsonObject()))["items"], "id");
            Assert.DoesNotContain(AId, listed);
            Assert.Contains(B.ToString("D"), listed);
        }

        await using var inA = await ConnectAsync(host, agent, AId);
        var customer = Guid.NewGuid();
        var tool = await CallAsync(inA, "customer_create", Because(NewCustomer(customer), "New customer from the contract"));
        var (status, body) = await PostRawAsync(host, agent, "customer.create", Because(NewCustomer(Guid.NewGuid()), "New customer from the contract"), AId);

        Assert.True(tool.IsError == true, Text(tool));
        var error = Obj(Assert.Single(Arr(Structured(tool)["errors"])));
        Assert.Equal((CompanyArchiveErrorCodes.Archived, "company-not-archived"), (Str(error["code"]), Str(error["rule"])));
        Assert.Equal("company.unarchive", Str(error["suggestion"]?["command"]));
        Assert.Contains("person", Str(error["suggestion"]?["reason"]) ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains(CompanyArchiveErrorCodes.Archived, body, StringComparison.Ordinal);
    }
}
