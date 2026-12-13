using System.Net;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec section 7a: what a person who signs in with Entra may get. I56 (property): the token never carries a
/// scope the person's role does not allow, whatever is asked, including the scopes of the purchases, CRM and
/// payments streams. I57: an agent connected by a federated person works with its owner's current rights.
/// Against the in-process <see cref="FakeEntra"/>. Needs Docker.
/// </summary>
public sealed class EntraScopeTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Mari = "mari@contoso.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Patterns a permission set may hold: everything, every scope's module wildcards, and some exact names.</summary>
    private static readonly string[] PatternPool =
    [
        CommandPattern.All,
        "customer.*", "sales.*", "vendor.*", "purchase.*", "contact.*", "crm.*", "payment.*", "settlement.*",
        "identity.*", "company.*", "tax.*", "period.*",
        "sales.post-invoice", "vendor.create", "payment.record-received", "identity.invite-person", "company.create", "approval.approve", "notice.dismiss",

        // Spec slice-4/internal-commands IC12: the bank and e-invoicing patterns, including e-invoice.* (which overlaps the
        // setup.admin command e-invoice.set-up) and bank-account.* (setup.admin).
        "bank-statement.*", "payment-file.*", "bank-account.*", "e-invoice.*", "e-invoice.send",
    ];

    private static readonly string[] CatalogScopes = [.. ScopeCatalog.Default.Scopes.Select(s => s.Name)];

    /// <summary>The catalog scopes a set of patterns overlaps (the upper bound of what a token may carry).</summary>
    private static HashSet<string> Overlapped(IEnumerable<string> patterns) =>
    [
        .. CatalogScopes.Where(scope => patterns.Any(p => ScopeCatalog.Default.CommandsOf(scope).Any(c => CommandPattern.Overlaps(p, c)))),
    ];

    private sealed record Case(string[] Patterns, bool TenantWide, string[] Requested)
    {
        public override string ToString() =>
            $"patterns [{string.Join(", ", Patterns)}], {(TenantWide ? "every company" : "demo company only")}, asks [{string.Join(" ", Requested)}]";
    }

    private static readonly Gen<Case> CaseGen = Gen.Select(
        Gen.Int[0, PatternPool.Length - 1].HashSet[1, 4],
        Gen.Bool,
        Gen.Int[0, CatalogScopes.Length - 1].HashSet[1, CatalogScopes.Length],
        (patterns, tenantWide, requested) => new Case(
            [.. patterns.Order().Select(i => PatternPool[i])], tenantWide, [.. requested.Order().Select(i => CatalogScopes[i])]));

    [Fact]
    public async Task I56_a_federated_persons_token_never_carries_a_scope_their_role_does_not_allow()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var run = 0;

        await CaseGen.SampleAsync(
            async c =>
            {
                var n = Interlocked.Increment(ref run);
                var set = $"Set{n}";
                var role = $"Role{n}";
                var email = $"person{n}@contoso.test";
                await host.GivenAsync(
                    new DefinePermissionSet(Guid.NewGuid(), set, c.Patterns),
                    new DefineRole(Guid.NewGuid(), role, [set]),
                    EntraHost.Invite(email, [new RoleGrant(role, c.TenantWide ? null : [DevTenant.DemoCompanyId])]));

                var token = await host.SignInWebWithEntraAsync(fake, new EntraUser(email, $"Person {n}"), "openid " + string.Join(' ', c.Requested));

                var granted = token.Scopes.Where(CatalogScopes.Contains).ToHashSet();
                var allowed = Overlapped(c.Patterns);
                if (!c.TenantWide)
                {
                    allowed.Remove(NewDayScopes.IdentityAdmin); // identity commands are tenant-level
                }

                var beyond = granted.Where(s => !c.Requested.Contains(s) || !allowed.Contains(s)).ToList();
                Assert.True(beyond.Count == 0, $"{c}: granted [{string.Join(" ", beyond)}] that was not both asked for and allowed by the role");

                // Every requested company-level scope the role overlaps is granted.
                var expected = c.Requested.Where(allowed.Contains).Where(s => c.TenantWide || s is not NewDayScopes.SetupAdmin).ToList();
                var missing = expected.Where(s => !granted.Contains(s)).ToList();
                Assert.True(missing.Count == 0, $"{c}: missing [{string.Join(" ", missing)}] the role allows");
            },
            iter: 12,
            threads: 1);
    }

    [Fact]
    public async Task I56_asking_for_every_scope_gives_an_accountant_exactly_the_bookkeeping_scopes()
    {
        // The dev seed's Bookkeeping set (customer, sales, vendor, purchase, contact, crm, payment, settlement, the
        // services stream's resource, project and entry commands one by one, and the bank and e-invoicing commands of
        // spec slice-4/internal-commands IC10; journal, revaluation, contract, email.send and reporting.read from the month-end,
        // contracts, email and reporting streams) for one company. calendar.*, project.set-posting-setup, bank-account.* and
        // e-invoice.set-up stay admin-only (spec services J62, IC11), so no setup.admin (IC12). Every person role gets
        // approval.decide (spec policy-engine decision 13). Since #481 Bookkeeping has cost.adjust, but still no stock.post
        // or inventory.setup (the warehouse roles keep stock documents). Since spec mcp-parity M1 (#632) it has documents.write,
        // which comes only from the exact pattern documents.preview.
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [new RoleGrant("Accountant", [DevTenant.DemoCompanyId])]));

        var token = await host.SignInWebWithEntraAsync(fake, new EntraUser(Mari), "openid " + string.Join(' ', CatalogScopes));

        Assert.Equal(
            [
                NewDayScopes.ApprovalDecide, NewDayScopes.ContractWrite, NewDayScopes.CostAdjust /* #481 */, NewDayScopes.CrmManage /* spec sales-assistant, #582 */, NewDayScopes.CrmWrite, NewDayScopes.CustomerWrite, NewDayScopes.DocumentsWrite /* spec mcp-parity M1, #632 */, NewDayScopes.EInvoiceInbound, NewDayScopes.EInvoiceSend,
                NewDayScopes.EmailSend, NewDayScopes.LedgerPost, NewDayScopes.PaymentPost, NewDayScopes.ProjectPost, NewDayScopes.ProjectWrite, NewDayScopes.PurchaseOrder, NewDayScopes.PurchasePost, NewDayScopes.PurchaseReceive, // purchase.order, purchase.receive: orders O1 (#139)
                NewDayScopes.ReportingRead, NewDayScopes.ResourceWrite, NewDayScopes.SalesOrder, NewDayScopes.SalesPost, NewDayScopes.SalesShip, // sales.order, sales.ship: orders O2 (#139)
                NewDayScopes.TimeApprove,
                NewDayScopes.TimeWrite, NewDayScopes.VendorWrite,
            ],
            token.Scopes.Where(CatalogScopes.Contains).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task I57_an_agent_connected_by_a_federated_person_acts_for_her_with_her_current_rights()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        await host.GivenAsync(EntraHost.Invite(Mari, [new RoleGrant("Admin")]));
        var mari = new EntraUser(Mari);
        var browser = new TestBrowser(host.Client);
        var web = await host.SignInWebWithEntraAsync(fake, mari, "openid identity.admin", browser);
        var person = (await host.MeAsync(web.RequireAccessToken())).Subject;

        // The MCP client: same browser (her session), consent, code.
        var mcp = IdentityTestHost.McpRequest("openid identity.admin");
        var consented = await OAuthFlow.AuthorizeAsync(browser, mcp, signInAs: null, consent: "accept");
        var agentToken = await OAuthFlow.RedeemCodeAsync(host.Client, mcp, consented.Code ?? throw new InvalidOperationException($"The MCP client must get a code after consent; got {consented}"));
        var agent = agentToken.RequireAccessToken();

        var me = await host.MeAsync(agent);
        Assert.Equal(ActorKind.Agent, me.Kind);
        Assert.NotEqual(person, me.Subject);
        Assert.Equal(person, me.OnBehalfOf);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Contains(NewDayScopes.IdentityAdmin, agentToken.Scopes);

        var commandId = Guid.NewGuid();
        await host.ExecuteOverRestAsync(agent, "identity.invite-person", InviteBody(commandId, "colleague@contoso.test"));
        var audit = Assert.Single(await host.AuditAsync(commandId));
        Assert.Equal(new Actor(me.Subject, ActorKind.Agent), audit.Actor);
        Assert.Equal(new Actor(person, ActorKind.Person), audit.OnBehalfOf);

        // Her Admin role goes; the agent's existing token goes with it.
        await host.GivenAsync(new RemoveRole(Guid.NewGuid(), Guid.Parse(person), "Admin"));
        using var refused = await host.PostCommandAsync(agent, "identity.invite-person", InviteBody(Guid.NewGuid(), "another@contoso.test"));
        Assert.Equal(AccessErrorCodes.NotPermitted, (await EntraHost.ErrorAsync(refused, HttpStatusCode.Forbidden)).Code);
    }

    private static JsonObject InviteBody(Guid commandId, string email) => new()
    {
        ["commandId"] = commandId,
        ["invitationId"] = Guid.NewGuid(),
        ["email"] = email,
        ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["roles"] = new JsonArray(),
    };
}
