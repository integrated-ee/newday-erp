using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// #119 item 4 end to end with real tokens: identity's read policy lets a caller read the books and record
/// histories (<c>POST /explain</c>, <c>GET /history/…</c>) only in a company its principal has a grant for.
/// Commands were already checked per company; reads were not, so changing <c>X-Company-Id</c> opened another
/// company's ledger. In the dev tenant the accountant has a role in the demo company only and the admin a
/// tenant-wide role. Needs Docker.
/// </summary>
public sealed class ExplainReadAccessTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantScopes = "openid customer.write sales.post";
    private const string EveryScope = "openid customer.write sales.post setup.admin identity.admin";
    private const string AgentScopes = "openid customer.write sales.post";

    /// <summary>A record no test writes: its history is empty but the stream id is valid.</summary>
    private const string SomeHistory = "/history/customer/C-1";

    private static readonly string DemoCompany = DevTenant.DemoCompanyId.ToString("D");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member_of_the_company_reads_its_balance()
    {
        // [SCENARIO] The control for every refusal below: the accountant has a role in the demo company, so
        // explaining a balance there is allowed. The books are empty, so the answer is a zero balance (200) -
        // what matters is that it is answered, not refused.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var response = await PostExplainAsync(host, token, DemoCompany);

        await ExpectOkAsync(response);
    }

    [Fact]
    public async Task A_member_whose_roles_name_one_company_reads_there_without_a_header()
    {
        // [SCENARIO] As for commands, a principal limited to exactly one company needs no X-Company-Id: there is
        // only one company it could mean, and it has a grant there.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var response = await PostExplainAsync(host, token, company: null);

        await ExpectOkAsync(response);
    }

    [Fact]
    public async Task The_same_member_naming_another_company_is_refused_not_permitted()
    {
        // [SCENARIO] The security gap of #119: the header chooses among the caller's companies, it must not open
        // another one. The accountant has no role in company B, so explaining there is 403 auth.not-permitted -
        // the same answer a command there gets.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var response = await PostExplainAsync(host, token, Guid.NewGuid().ToString("D"));

        Assert.Equal(AccessErrorCodes.NotPermitted, await SingleErrorAsync(response, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task The_history_of_a_record_in_another_company_is_refused_not_permitted()
    {
        // [SCENARIO] A record's history exposes every value it held and who changed it - as sensitive as the
        // ledger. Naming company B on the history route is refused exactly like explain.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var response = await GetHistoryAsync(host, token, Guid.NewGuid().ToString("D"));

        Assert.Equal(AccessErrorCodes.NotPermitted, await SingleErrorAsync(response, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task A_member_reads_a_history_in_its_own_company()
    {
        // [SCENARIO] Control for the history refusal: in the demo company the accountant may read a record's
        // history; a record without events is 200 with no changes.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var response = await GetHistoryAsync(host, token, DemoCompany);

        await ExpectOkAsync(response);
    }

    [Fact]
    public async Task A_caller_with_several_companies_and_no_header_must_name_the_company()
    {
        // [SCENARIO] The admin's role is tenant-wide, so no single company can be assumed. Picking one would show
        // books the person did not choose; the request is incomplete, 400 auth.company-required.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Admin, EveryScope)).RequireAccessToken();

        using (var explain = await PostExplainAsync(host, token, company: null))
        {
            Assert.Equal(AccessErrorCodes.CompanyRequired, await SingleErrorAsync(explain, HttpStatusCode.BadRequest));
        }

        using var history = await GetHistoryAsync(host, token, company: null);
        Assert.Equal(AccessErrorCodes.CompanyRequired, await SingleErrorAsync(history, HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task A_grant_for_every_company_reads_any_named_company()
    {
        // [SCENARIO] #119 item 4: "a grant for every company counts". The admin's tenant-wide role covers a
        // company that has no explicit role entry, so naming it is allowed (200), unlike for the accountant.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Admin, EveryScope)).RequireAccessToken();

        using var response = await PostExplainAsync(host, token, Guid.NewGuid().ToString("D"));

        await ExpectOkAsync(response);
    }

    [Fact]
    public async Task An_agent_reads_where_it_has_a_grant_and_is_refused_elsewhere()
    {
        // [SCENARIO] #119 item 4: agents are checked like people, by their own grants. The MCP agent acting for
        // the accountant may read the demo company but not company B - an agent must not become the way around
        // the company check.
        await using var host = await StartAsync();
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();

        using (var allowed = await PostExplainAsync(host, token, DemoCompany))
        {
            await ExpectOkAsync(allowed);
        }

        using var refused = await PostExplainAsync(host, token, Guid.NewGuid().ToString("D"));
        Assert.Equal(AccessErrorCodes.NotPermitted, await SingleErrorAsync(refused, HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task A_token_whose_membership_has_ended_reads_nothing()
    {
        // [SCENARIO] #119 item 4: an unresolved principal (no active membership) is 403 auth.no-membership.
        // Suspending a person must stop their reads now, with the token they already hold, as it stops commands.
        await using var host = await StartAsync();
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        using (var before = await PostExplainAsync(host, token, DemoCompany))
        {
            await ExpectOkAsync(before);
        }

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            var memberships = await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct);
            Assert.NotEmpty(memberships);
            memberships.ForEach(m => m.Status = MembershipStatus.Suspended);
        });

        using (var explain = await PostExplainAsync(host, token, DemoCompany))
        {
            Assert.Equal(AccessErrorCodes.NoMembership, await SingleErrorAsync(explain, HttpStatusCode.Forbidden));
        }

        using var history = await GetHistoryAsync(host, token, DemoCompany);
        Assert.Equal(AccessErrorCodes.NoMembership, await SingleErrorAsync(history, HttpStatusCode.Forbidden));
    }

    /// <summary>A host on a fresh database with an in-memory kernel, which implements history, so explain is available.</summary>
    private async Task<IdentityTestHost> StartAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: RecordingKernel.Modules,
            kernel: new InMemoryKernel(RecordingKernel.Modules));

    /// <summary>Explains the balance of account 1200 (no entries in these books).</summary>
    private static async Task<HttpResponseMessage> PostExplainAsync(IdentityTestHost host, string accessToken, string? company)
    {
        var body = new JsonObject { ["target"] = new JsonObject { ["kind"] = "balance", ["account"] = "1200" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.ExplainPath)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        return await SendAsync(host, request, accessToken, company);
    }

    private static async Task<HttpResponseMessage> GetHistoryAsync(IdentityTestHost host, string accessToken, string? company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SomeHistory);
        return await SendAsync(host, request, accessToken, company);
    }

    private static async Task<HttpResponseMessage> SendAsync(IdentityTestHost host, HttpRequestMessage request, string accessToken, string? company)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task ExpectOkAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"A caller with a grant in the company must be allowed to read (200); got {response.StatusCode}: {body}");
    }

    /// <summary>The code of the single error of an ErrorResponse; fails unless the status is <paramref name="expected"/>.</summary>
    private static async Task<string> SingleErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, expected, $"The read must be refused with {expected}; got {response.StatusCode}: {body}");
        var errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options)
            ?? throw new InvalidOperationException($"Expected an ErrorResponse; got {response.StatusCode}: {body}");
        return Assert.Single(errors.Errors).Code;
    }
}
