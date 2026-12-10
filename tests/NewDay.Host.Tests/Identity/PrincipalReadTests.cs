using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// ADR 0009 items 1-3 end to end on the real host with identity: <c>GET /principals/{id}</c> names the persons,
/// agents and integrations that history and explain show as ids. Kind is the actor kind they already write
/// ("person", "agent", "plugin"); persons are named by display name with their email, agents by their client's
/// name with their owner as onBehalfOf. It sits behind the same read check as /records, and a principal the
/// caller's tenant does not know is 404 principal.not-found - never another tenant's people. Needs Docker.
/// </summary>
public sealed class PrincipalReadTests(SeededReadHost fixture) : IClassFixture<SeededReadHost>
{
    private static readonly string AccountantId = DevTenant.AccountantPersonId.ToString("D");

    private IdentityTestHost Host => fixture.Host;

    private static string PathOf(Guid id) => PathOf(id.ToString("D"));

    private static string PathOf(string id) => ReadPaths.Principal.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal);

    private async Task<JsonObject> AccountantReadsAsync(string path) => Obj(await OkAsync(Host, path, fixture.Accountant, DemoId));

    private static void AssertPerson(JsonNode? principal, string id, string name, string email)
    {
        var p = Obj(principal);
        Assert.Equal((id, "person", name, email), (Str(p["id"]), Str(p["kind"]), Str(p["name"]), Str(p["email"])));
        Assert.Null(p["onBehalfOf"]);
    }

    private async Task<TypedError> NotFoundAsync(string path)
    {
        var error = await RefusedAsync(Host, path, fixture.Accountant, DemoId, HttpStatusCode.NotFound);
        Assert.Equal(ContractErrorCodes.PrincipalNotFound, error.Code);
        Assert.Equal("id", error.Field);
        return error;
    }

    /// <summary>A person with the given memberships in the given tenants, added straight to the identity store.</summary>
    private async Task<Guid> AddPersonAsync(string displayName, params (Guid Tenant, MembershipStatus Status)[] memberships)
    {
        var id = Guid.NewGuid();
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-60);
        await Host.UpdateIdentityAsync(db =>
        {
            db.Persons.Add(new PersonRecord { Id = id, Issuer = "test", Subject = "test-" + id.ToString("N"), Email = id.ToString("N")[..8] + "@test", DisplayName = displayName });
            foreach (var (tenant, status) in memberships)
            {
                db.Memberships.Add(new MembershipRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant,
                    PersonId = id,
                    Status = status,
                    ValidFrom = since,
                    ValidTo = status == MembershipStatus.Active ? null : since.AddDays(30),
                    GrantedBy = "test",
                });
            }

            return Task.CompletedTask;
        });
        return id;
    }

    /// <summary>A second tenant with its own slug.</summary>
    private async Task<Guid> AddTenantAsync()
    {
        var id = Guid.NewGuid();
        await Host.UpdateIdentityAsync(db =>
        {
            db.Tenants.Add(new TenantRecord { Id = id, Slug = "other-" + id.ToString("N")[..8], Name = "Other tenant" });
            return Task.CompletedTask;
        });
        return id;
    }

    // ---- persons ------------------------------------------------------------------------------------

    [Fact]
    public async Task The_accountant_reads_itself_by_display_name_and_email()
    {
        // [SCENARIO] ADR 0009 items 1 and 3: persons are named by display name (a real directory has real names),
        // with the email for the title; the dev accountant is "Dev Accountant", accountant@dev. A person acts for
        // nobody, so onBehalfOf is null.
        AssertPerson(await AccountantReadsAsync(PathOf(DevTenant.AccountantPersonId)), AccountantId, "Dev Accountant", "accountant@dev");
    }

    [Fact]
    public async Task The_accountant_reads_another_person_of_the_tenant()
    {
        // [SCENARIO] ADR 0009 item 1: history shows who changed a record; the accountant sees the admin's changes
        // and must see the admin's name, not only their own.
        AssertPerson(await AccountantReadsAsync(PathOf(DevTenant.AdminPersonId)), DevTenant.AdminPersonId.ToString("D"), "Dev Admin", "admin@dev");
    }

    [Fact]
    public async Task An_id_in_another_guid_format_finds_the_same_person_and_answers_the_D_format()
    {
        // [SCENARIO] Ids are compared as GUIDs: actor ids reach the web app from several places, and an upper-case
        // or brace-less form of the same id is the same person. The answer's id is always the "D" format.
        var principal = await AccountantReadsAsync(PathOf(DevTenant.AccountantPersonId.ToString("N").ToUpperInvariant()));

        Assert.Equal(AccountantId, Str(principal["id"]));
        Assert.Equal("Dev Accountant", Str(principal["name"]));
    }

    [Theory]
    [InlineData(MembershipStatus.Suspended)]
    [InlineData(MembershipStatus.Revoked)]
    public async Task A_person_whose_membership_is_suspended_or_ended_is_still_named(MembershipStatus status)
    {
        // [SCENARIO] ADR 0009 item 1: history must still name people who left; a membership of any status in the
        // caller's tenant is enough to be named.
        var id = await AddPersonAsync("Former Colleague", (DevTenant.TenantId, status));

        var principal = await AccountantReadsAsync(PathOf(id));

        Assert.Equal((id.ToString("D"), "person", "Former Colleague"), (Str(principal["id"]), Str(principal["kind"]), Str(principal["name"])));
        Assert.Equal(id.ToString("N")[..8] + "@test", Str(principal["email"]));
    }

    [Fact]
    public async Task A_person_without_any_membership_in_the_tenant_is_not_found()
    {
        // [SCENARIO] ADR 0009 item 1: the person store is shared across tenants; a person who never belonged to the
        // caller's tenant must not be confirmed or named.
        var id = await AddPersonAsync("Stranger");

        await NotFoundAsync(PathOf(id));
    }

    [Fact]
    public async Task A_person_of_another_tenant_is_not_found()
    {
        // [SCENARIO] ADR 0009 item 1 / tenant isolation: a person who is a member only of another tenant is 404 -
        // not 403, which would confirm the person exists.
        var other = await AddTenantAsync();
        var id = await AddPersonAsync("Other Tenant Person", (other, MembershipStatus.Active));

        await NotFoundAsync(PathOf(id));
    }

    // ---- agents and integrations ---------------------------------------------------------------------

    [Fact]
    public async Task The_agent_is_named_by_its_client_and_acts_for_its_owner()
    {
        // [SCENARIO] ADR 0009 item 1: the UI reads "Agent · MCP client for Dev Accountant": kind "agent", name = its
        // client's display name, no email, and onBehalfOf = the owner as a person.
        var agent = await AccountantReadsAsync(PathOf(DevTenant.McpAgentId));

        Assert.Equal((DevTenant.McpAgentId.ToString("D"), "agent", "MCP client"), (Str(agent["id"]), Str(agent["kind"]), Str(agent["name"])));
        Assert.Null(Str(agent["email"]));
        var owner = Obj(agent["onBehalfOf"]);
        Assert.Equal((AccountantId, "person", "Dev Accountant", "accountant@dev"), (Str(owner["id"]), Str(owner["kind"]), Str(owner["name"]), Str(owner["email"])));
        Assert.Null(owner["onBehalfOf"]);
    }

    [Fact]
    public async Task The_service_client_is_a_plugin_named_by_its_client()
    {
        // [SCENARIO] ADR 0009 item 1: an integration's principal is written as kind "plugin" in explain and history;
        // it is named by its client's display name and has no email and no owner.
        var service = await AccountantReadsAsync(PathOf(DevTenant.ServicePrincipalId));

        Assert.Equal((DevTenant.ServicePrincipalId.ToString("D"), "plugin", "Dev integration"), (Str(service["id"]), Str(service["kind"]), Str(service["name"])));
        Assert.Null(Str(service["email"]));
        Assert.Null(service["onBehalfOf"]);
    }

    [Fact]
    public async Task An_agent_of_another_tenant_is_not_found()
    {
        // [SCENARIO] Tenant isolation: another tenant's agent principal is not named, even through a client both
        // tenants use.
        var other = await AddTenantAsync();
        var owner = await AddPersonAsync("Other Owner", (other, MembershipStatus.Active));
        var agentId = Guid.NewGuid();
        await Host.UpdateIdentityAsync(db =>
        {
            db.AgentPrincipals.Add(new AgentPrincipalRecord
            {
                Id = agentId,
                TenantId = other,
                ClientId = DevTenant.McpClientId,
                OwnerPersonId = owner,
                DisplayName = "MCP client for Other Owner",
                Commands = ["sales.*"],
            });
            return Task.CompletedTask;
        });

        await NotFoundAsync(PathOf(agentId));
    }

    // ---- not found ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("00000000-0000-4000-8000-0000000000ff")]
    [InlineData("not-a-principal-id")]
    [InlineData("dev-user")]
    public async Task An_unknown_or_malformed_id_is_404_principal_not_found_on_the_id(string id)
    {
        // [SCENARIO] ADR 0009 item 1: a typed 404 principal.not-found with field "id" - the web app caches it and
        // keeps showing the id. A malformed id must not surface as a 500 or a 400 the web app would retry.
        await NotFoundAsync(PathOf(id));
    }

    // ---- access ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Without_a_token_the_principal_read_is_401()
    {
        // [SCENARIO] ADR 0009 item 1: the read is in the authenticated contract group; names and emails of people
        // are not readable anonymously.
        using var response = await GetAsync(Host, PathOf(DevTenant.AccountantPersonId), token: null, company: DemoId);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_caller_with_several_companies_must_name_one()
    {
        // [SCENARIO] ADR 0009 item 1: the same read check as /records - the admin's role is tenant-wide, so reading
        // without X-Company-Id is 400 auth.company-required.
        var error = await RefusedAsync(Host, PathOf(DevTenant.AccountantPersonId), fixture.Admin, company: null, HttpStatusCode.BadRequest);

        Assert.Equal(AccessErrorCodes.CompanyRequired, error.Code);
    }

    [Fact]
    public async Task Naming_a_company_without_a_role_there_is_403()
    {
        // [SCENARIO] ADR 0009 item 1: the same read check as /records - the accountant has no role in Aurora AS, so
        // naming it is 403 auth.not-permitted even for the accountant's own principal.
        var error = await RefusedAsync(Host, PathOf(DevTenant.AccountantPersonId), fixture.Accountant, SeededReadHost.Aurora.ToString("D"), HttpStatusCode.Forbidden);

        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
    }

    [Fact]
    public async Task The_admin_naming_a_company_reads_the_same_principal()
    {
        // [SCENARIO] Principals belong to the tenant, not a company: the admin in the demo company sees the same
        // accountant as the accountant does.
        AssertPerson(await OkAsync(Host, PathOf(DevTenant.AccountantPersonId), fixture.Admin, DemoId), AccountantId, "Dev Accountant", "accountant@dev");
    }
}
