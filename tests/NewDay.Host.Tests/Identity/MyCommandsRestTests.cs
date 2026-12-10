using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Host.Tests.Identity.InviteLinks;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/ui-permissions.md U60-U64 and U72 (#244) on the real host with identity and PostgreSQL: what the
/// signed-in person may run in a company, as the server's command access decides it. Token scopes are coarser than
/// roles: accountant@dev's Bookkeeping role overlaps <c>payment.post</c>, so her token carries it, but the role does
/// not allow the bank commands that scope also covers. The list must follow the role, and must equal what the server
/// accepts command by command (U63). Each test has its own database. Needs Docker.
/// </summary>
public sealed class MyCommandsRestTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminWebScopes =
        "openid customer.write sales.post setup.admin identity.admin payment.post vendor.write purchase.post crm.write documents.write documents.admin";

    private const string AccountantWebScopes = "openid customer.write sales.post payment.post";

    /// <summary>A company of the dev tenant the accountant has no role in (her role is for the demo company only).</summary>
    private static readonly string OtherCompany = new Guid("0d000000-0000-4000-8000-0000000244c2").ToString("D");

    /// <summary>The access refusals: a command refused with one of these is one the person may not run.</summary>
    private static readonly HashSet<string> AccessCodes = new(StringComparer.Ordinal)
    {
        AccessErrorCodes.MissingScope,
        AccessErrorCodes.NotPermitted,
        AccessErrorCodes.UnknownCommand,
        AccessErrorCodes.InternalCommand,
        AccessErrorCodes.NoMembership,
    };

    private static IModule[] Modules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(),
        new BankModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    private async Task<(IdentityTestHost Host, string Admin, string Accountant)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantWebScopes)).RequireAccessToken();
        return (host, admin, accountant);
    }

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token, string company)
    {
        var body = Obj(await OkAsync(host, ReadPaths.MyCommands, token, company));
        return [.. Arr(body["commands"]).Select(n => Str(n) ?? throw new InvalidOperationException("A command name must be text."))];
    }

    // ---- U60 the admin ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task U60_the_admin_may_run_setup_bank_and_identity_commands_but_never_internal_or_unscoped_ones()
    {
        var (host, admin, _) = await StartAsync();
        await using var _ = host;

        var commands = await MyCommandsAsync(host, admin, DemoId);

        foreach (var name in new[]
                 {
                     "account.create", "company.create", "period.reopen", "currency.create", "tax.set-rate", "bank-statement.import",
                     "payment-file.create", "identity.invite-person", "sales.post-invoice",
                 })
        {
            Assert.Contains(name, commands);
        }

        Assert.DoesNotContain("identity.accept-invitation", commands);
        Assert.DoesNotContain("documents.record-rendering", commands);
        Assert.Equal(commands.Order(StringComparer.Ordinal).ToArray(), commands);
        Assert.Equal(commands.Length, commands.Distinct(StringComparer.Ordinal).Count());
    }

    // ---- U61 the accountant -------------------------------------------------------------------------------------------

    [Fact]
    public async Task U61_the_accountant_may_run_bookkeeping_but_not_setup()
    {
        var (host, _, accountant) = await StartAsync();
        await using var _ = host;

        var commands = await MyCommandsAsync(host, accountant, DemoId);

        foreach (var name in new[] { "customer.create", "sales.post-invoice", "sales.post-credit-memo", "payment.record-received", "settlement.apply-payment" })
        {
            Assert.Contains(name, commands);
        }

        foreach (var name in new[] { "account.create", "company.create", "currency.create", "tax.set-rate", "period.reopen" })
        {
            Assert.DoesNotContain(name, commands);
        }
    }

    [Fact]
    public async Task U61_the_accountants_scope_covers_the_bank_commands_but_her_role_does_not_so_they_are_not_listed()
    {
        // [SCENARIO] The QA case behind the read: payment.post is in her token (Bookkeeping overlaps it), and
        // payment.post covers bank-statement.*, bank-entry.* and payment-file.*. Bookkeeping does not allow them.
        var (host, _, accountant) = await StartAsync();
        await using var _ = host;

        // Integration with #319: the dev seed's Bookkeeping now allows the bank commands (spec internal-commands IC10), so
        // this case takes them out of the set again, as an admin may.
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<PermissionSetRecord> sets = db.PermissionSets;
            var bookkeeping = await sets.SingleAsync(p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", TestContext.Current.CancellationToken);
            bookkeeping.Commands = bookkeeping.Commands.Where(c => c is not ("bank-statement.*" or "bank-entry.*" or "payment-file.*")).ToList();
        });
        var me = await host.MeAsync(accountant);
        Assert.Contains(NewDayScopes.PaymentPost, me.Scopes);

        var commands = await MyCommandsAsync(host, accountant, DemoId);

        Assert.DoesNotContain("bank-statement.import", commands);
        Assert.DoesNotContain("bank-entry.match-payment", commands);
        Assert.DoesNotContain("payment-file.create", commands);
        Assert.Contains("payment.record-received", commands);
    }

    // ---- U62 per company ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task U62_in_a_company_where_she_has_no_role_the_accountant_may_run_nothing()
    {
        var (host, admin, accountant) = await StartAsync();
        await using var _ = host;

        var accountantThere = await MyCommandsAsync(host, accountant, OtherCompany);
        var adminHere = await MyCommandsAsync(host, admin, DemoId);
        var adminThere = await MyCommandsAsync(host, admin, OtherCompany);

        Assert.Empty(accountantThere);
        Assert.Equal(adminHere, adminThere);
    }

    // ---- U63 the list is the authority's answer (property over every command) ---------------------------------------

    [Fact]
    public async Task U63_a_command_is_listed_exactly_when_the_server_does_not_refuse_it_on_access()
    {
        var (host, admin, accountant) = await StartAsync();
        await using var _ = host;
        var all = Arr(Obj(await OkAsync(host, "/contracts", admin, DemoId))["commands"]).Select(c => Str(Obj(c)["name"])!).ToArray();
        Assert.True(all.Length > 50, "precondition: the host's contracts list the modules' commands");

        var mismatches = new List<string>();
        foreach (var (who, token, company) in new[] { ("admin", admin, DemoId), ("accountant", accountant, DemoId), ("accountant", accountant, OtherCompany) })
        {
            var listed = (await MyCommandsAsync(host, token, company)).ToHashSet(StringComparer.Ordinal);
            foreach (var name in all)
            {
                var refusedOnAccess = await RefusedOnAccessAsync(host, token, company, name);
                if (listed.Contains(name) == refusedOnAccess)
                {
                    mismatches.Add($"{who} in {company}: {name} listed={listed.Contains(name)}, refused on access={refusedOnAccess}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, "The list must equal the server's access decision:\n" + string.Join("\n", mismatches));
    }

    private static async Task<bool> RefusedOnAccessAsync(IdentityTestHost host, string token, string company, string command)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/commands/{command}/simulate")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        using var response = await host.Client.SendAsync(request, Ct);
        if (response.StatusCode != HttpStatusCode.Forbidden)
        {
            return false;
        }

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct));
        var codes = body?["errors"] is JsonArray errors
            ? errors.Select(e => (string?)e?["code"])
            : [(string?)body?["code"]];
        return codes.Any(code => code is not null && AccessCodes.Contains(code));
    }

    // ---- U64 who and where ------------------------------------------------------------------------------------------

    [Fact]
    public async Task U64_without_a_token_it_is_401_and_without_a_company_it_is_company_required()
    {
        var (host, admin, _) = await StartAsync();
        await using var _ = host;

        using var anonymous = await GetAsync(host, ReadPaths.MyCommands, token: null, company: DemoId);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var error = await RefusedAsync(host, ReadPaths.MyCommands, admin, company: null, HttpStatusCode.BadRequest);
        Assert.Equal((AccessErrorCodes.CompanyRequired, "companyId"), (error.Code, error.Field));
    }

    // ---- U72 the refusal offers no next step ------------------------------------------------------------------------

    [Fact]
    public async Task U72_the_missing_permission_refusal_suggests_no_command()
    {
        var (host, _, accountant) = await StartAsync();
        await using var _ = host;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/account.create")
        {
            Content = new StringContent(
                new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1999", ["name"] = "Test", ["category"] = "asset" }.ToJsonString(),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountant);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);

        var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Null(error.Suggestion);
        Assert.Equal(("account.create", NewDayScopes.SetupAdmin), (error.Args?["command"], error.Args?["scope"]));
    }
    // ---- U83 an agent: its owner's ceiling applies --------------------------------------------------------------------

    [Fact]
    public async Task U83_the_agent_gets_no_more_than_its_owner_and_its_list_is_its_own_access_decision()
    {
        var (host, _, accountant) = await StartAsync();
        await using var _ = host;
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, "openid customer.write sales.post setup.admin")).RequireAccessToken();

        var agentList = await MyCommandsAsync(host, agent, DemoId);
        var ownerList = await MyCommandsAsync(host, accountant, DemoId);

        Assert.DoesNotContain("account.create", agentList);
        Assert.DoesNotContain("bank-statement.import", agentList);
        Assert.Contains("sales.post-invoice", agentList);
        Assert.Empty(agentList.Except(ownerList, StringComparer.Ordinal));
        var mismatches = await MismatchesAsync(host, "agent", agent, DemoId, await AllCommandsAsync(host, accountant));
        Assert.True(mismatches.Count == 0, "The agent's list must equal its access decisions:\n" + string.Join("\n", mismatches));
    }

    // ---- U84 no membership ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task U84_a_person_whose_membership_was_revoked_gets_an_empty_list_and_every_command_is_refused()
    {
        var (host, _, accountant) = await StartAsync();
        await using var _ = host;
        var all = await AllCommandsAsync(host, accountant);
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> memberships = db.Memberships;
            var hers = await memberships.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct);
            Assert.NotEmpty(hers);
            foreach (var membership in hers)
            {
                membership.Status = MembershipStatus.Revoked;
            }
        });

        var commands = await MyCommandsAsync(host, accountant, DemoId);

        Assert.Empty(commands);
        var mismatches = await MismatchesAsync(host, "revoked accountant", accountant, DemoId, all);
        Assert.True(mismatches.Count == 0, "Every command must be refused on access:\n" + string.Join("\n", mismatches));
    }

    // ---- U82 listing does not log refusals -------------------------------------------------------------------------------

    [Fact]
    public async Task U82_listing_logs_no_refusal_warning_but_a_refused_command_still_does()
    {
        var logs = new CapturedLogs();
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: Modules(),
            services: s => s.AddSingleton<ILoggerProvider>(logs));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantWebScopes)).RequireAccessToken();
        var before = logs.Messages.Count;

        var commands = await MyCommandsAsync(host, accountant, DemoId);
        Assert.DoesNotContain("account.create", commands);
        var whileListing = logs.Messages.Skip(before).Where(IsRefusalWarning).ToArray();

        Assert.True(whileListing.Length == 0, "GET /me/commands must not log a refusal per command left out:\n" + string.Join("\n", whileListing.Take(5)));

        var afterListing = logs.Messages.Count;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/account.create")
        {
            Content = new StringContent(
                new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1999", ["name"] = "Test", ["category"] = "asset" }.ToJsonString(),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountant);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        Assert.Contains(logs.Messages.Skip(afterListing), m => IsRefusalWarning(m) && m.Contains("account.create", StringComparison.Ordinal));
    }

    /// <summary>The identity module's refusal warning (EventId 4601, "Refused {Command} with {Code} …").</summary>
    private static bool IsRefusalWarning(string message) =>
        message.StartsWith("[Warning", StringComparison.Ordinal) && message.Contains("] Refused ", StringComparison.Ordinal);

    private static async Task<string[]> AllCommandsAsync(IdentityTestHost host, string token) =>
        [.. Arr(Obj(await OkAsync(host, "/contracts", token, DemoId))["commands"]).Select(c => Str(Obj(c)["name"])!)];

    /// <summary>The commands where the list and the server's access decision disagree for this caller.</summary>
    private static async Task<List<string>> MismatchesAsync(IdentityTestHost host, string who, string token, string company, IEnumerable<string> all)
    {
        var listed = (await MyCommandsAsync(host, token, company)).ToHashSet(StringComparer.Ordinal);
        var mismatches = new List<string>();
        foreach (var name in all)
        {
            var refusedOnAccess = await RefusedOnAccessAsync(host, token, company, name);
            if (listed.Contains(name) == refusedOnAccess)
            {
                mismatches.Add($"{who} in {company}: {name} listed={listed.Contains(name)}, refused on access={refusedOnAccess}");
            }
        }

        return mismatches;
    }
}
