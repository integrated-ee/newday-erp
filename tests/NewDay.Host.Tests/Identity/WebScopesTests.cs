using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/ui-permissions.md</c> section 4 (#346), the server side. The web app asks for exactly the scopes
/// the token service advertises in discovery (<c>scopes_supported</c>; U86, proven in <c>web/src/auth/scope.test.ts</c>).
/// U90: that is enough only when every scope a seeded dev role's permission sets need is advertised, and a web sign-in
/// asking for all of them gets each scope the role needs (and nothing the role does not reach). U91: the dev Bookkeeping
/// set gains <c>e-invoice.accept-duplicate</c> (#310), so the accountant may receive a duplicate e-invoice anyway.
/// Runs the shipped distribution (<c>NewDay.Server.Distribution.Modules()</c>). Each test has its own database. Needs Docker.
/// </summary>
public sealed class WebScopesTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>The roles the dev seed defines (identity I32).</summary>
    private static readonly string[] SeededRoles = ["Admin", "Accountant"];

    /// <summary>The OpenID scopes the web app needs besides the command scopes (sign-in, name, refresh).</summary>
    private static readonly string[] OpenIdScopes = ["openid", "profile", "offline_access"];

    /// <summary>The access refusals: a command refused with one of these is one the person may not run (as U63).</summary>
    private static readonly HashSet<string> AccessCodes = new(StringComparer.Ordinal)
    {
        AccessErrorCodes.MissingScope,
        AccessErrorCodes.NotPermitted,
        AccessErrorCodes.UnknownCommand,
        AccessErrorCodes.InternalCommand,
        AccessErrorCodes.NoMembership,
    };

    private static readonly TenantId Dev = new(DevTenant.TenantId);

    private async Task<IdentityTestHost> StartAsync() =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);

    /// <summary>Every shipped command that is not internal: module and surfaced kernel commands of the distribution.</summary>
    private static string[] ShippedPublicCommands()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        return [.. catalog.Commands.Concat(catalog.SurfacedKernelCommands).Where(c => !InternalCommandAttribute.IsOn(c.Key)).Select(c => c.Value)];
    }

    private static async Task<string[]> ScopesSupportedAsync(IdentityTestHost host)
    {
        using var response = await host.GetAsync("/.well-known/openid-configuration", accessToken: null);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Discovery must answer 200; got {response.StatusCode}: {body}");
        var root = JsonElement.Parse(body);
        Assert.True(root.TryGetProperty("scopes_supported", out var scopes), "Discovery must list scopes_supported: the web app asks for exactly those.");
        return [.. scopes.EnumerateArray().Select(e => e.GetString() ?? throw new InvalidOperationException("A scope must be text."))];
    }

    private static async Task<T> StateAsync<T>(IdentityTestHost host, StreamId record)
        where T : class
    {
        var store = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>());
        return (await store.GetStateAsync(Dev, record, Ct))?.State as T
            ?? throw new InvalidOperationException($"The dev seed must define {record}.");
    }

    /// <summary>The command patterns of a seeded role: the patterns of each of its permission sets, as seeded.</summary>
    private static async Task<List<string>> PatternsOfAsync(IdentityTestHost host, string role)
    {
        var state = await StateAsync<RoleState>(host, IdentityStreams.Role(role));
        var patterns = new List<string>();
        foreach (var set in state.PermissionSets)
        {
            patterns.AddRange((await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet(set))).Commands);
        }

        return patterns;
    }

    /// <summary>
    /// The scopes a role's patterns need, each with a reason: the scope of every shipped public command a pattern
    /// matches, and every catalogue scope whose commands a pattern overlaps (the token service's grant rule, identity
    /// I56; it also covers read scopes such as <c>reporting.read</c> that name no shipped command).
    /// </summary>
    private static SortedDictionary<string, string> NeededScopes(IReadOnlyList<string> patterns, string[] shipped)
    {
        var needed = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in shipped)
        {
            var pattern = patterns.FirstOrDefault(p => CommandPattern.Matches(p, command));
            if (pattern is not null && ScopeCatalog.Default.ScopeFor(command) is { } scope)
            {
                needed.TryAdd(scope, $"{command} (pattern {pattern})");
            }
        }

        foreach (var scope in ScopeCatalog.Default.Scopes.Select(s => s.Name))
        {
            var pattern = patterns.FirstOrDefault(p => ScopeCatalog.Default.CommandsOf(scope).Any(c => CommandPattern.Overlaps(p, c)));
            if (pattern is not null)
            {
                needed.TryAdd(scope, $"pattern {pattern}");
            }
        }

        return needed;
    }

    private static async Task<string[]> MyCommandsAsync(IdentityTestHost host, string token, string company)
    {
        var body = Obj(await OkAsync(host, ReadPaths.MyCommands, token, company));
        return [.. Arr(body["commands"]).Select(n => Str(n) ?? throw new InvalidOperationException("A command name must be text."))];
    }

    /// <summary>Simulates the command with <c>{}</c>: answers the access refusal code, or null when access let it through.</summary>
    private static async Task<string?> AccessRefusalAsync(IdentityTestHost host, string token, string company, string command)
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
            return null;
        }

        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct));
        var codes = body?["errors"] is JsonArray errors
            ? errors.Select(e => (string?)e?["code"])
            : [(string?)body?["code"]];
        return codes.FirstOrDefault(code => code is not null && AccessCodes.Contains(code));
    }

    // ---- U90 every scope a seeded role needs is advertised, and a sign-in asking for all of them gets it -------------

    [Fact]
    public async Task U90_discovery_advertises_the_OpenID_scopes_and_every_scope_a_seeded_dev_role_needs()
    {
        await using var host = await StartAsync();
        var supported = await ScopesSupportedAsync(host);
        var shipped = ShippedPublicCommands();

        Assert.Equal(supported.Length, supported.Distinct(StringComparer.Ordinal).Count());
        foreach (var scope in OpenIdScopes)
        {
            Assert.True(supported.Contains(scope, StringComparer.Ordinal), $"Discovery must advertise {scope}: the web app asks only for what is advertised.");
        }

        var missing = new List<string>();
        foreach (var role in SeededRoles)
        {
            var needed = NeededScopes(await PatternsOfAsync(host, role), shipped);
            Assert.NotEmpty(needed);
            missing.AddRange(needed.Where(n => !supported.Contains(n.Key, StringComparer.Ordinal)).Select(n => $"{n.Key} for {role}: {n.Value}"));
        }

        Assert.True(missing.Count == 0, "Discovery must advertise every scope a seeded role needs; missing:\n" + string.Join("\n", missing));
    }

    [Fact]
    public async Task U90_the_admin_needs_the_scopes_the_old_web_list_lacked_and_discovery_advertises_them()
    {
        // [SCENARIO] Villem, 2 Dec 2026: signed in as Dev Admin, the project record had no Edit / Record time / Record
        // expense, and journals, reports, contracts and approvals were refused. Those scopes must be advertised, and
        // NeededScopes must see them in the Admin role (a guard against the property above passing on an empty set).
        await using var host = await StartAsync();
        var supported = await ScopesSupportedAsync(host);
        var needed = NeededScopes(await PatternsOfAsync(host, "Admin"), ShippedPublicCommands());

        string[] lacked =
        [
            NewDayScopes.ResourceWrite, NewDayScopes.ProjectWrite, NewDayScopes.ProjectPost, NewDayScopes.TimeWrite, NewDayScopes.TimeApprove,
            NewDayScopes.ContractWrite, NewDayScopes.DocumentsAdmin, NewDayScopes.ReportingAdmin, NewDayScopes.ReportingRead, NewDayScopes.LedgerPost,
            NewDayScopes.ApprovalDecide,
        ];
        foreach (var scope in lacked)
        {
            Assert.True(needed.ContainsKey(scope), $"Admin (Everything, *) must need {scope}.");
            Assert.True(supported.Contains(scope, StringComparer.Ordinal), $"Discovery must advertise {scope}.");
        }
    }

    [Fact]
    public async Task U90_a_web_sign_in_asking_for_exactly_the_advertised_scopes_gets_every_scope_the_role_needs_and_no_more()
    {
        await using var host = await StartAsync();
        var supported = await ScopesSupportedAsync(host);
        var shipped = ShippedPublicCommands();
        var everything = string.Join(' ', supported);

        // Admin (Everything, every company): every scope it needs, which is every catalogue scope a shipped command has.
        var admin = await host.SignInWebAsync(DevTenant.Admin, everything);
        var adminNeeded = NeededScopes(await PatternsOfAsync(host, "Admin"), shipped);
        var adminMissing = adminNeeded.Keys.Where(s => !admin.Scopes.Contains(s, StringComparer.Ordinal)).ToArray();
        Assert.True(adminMissing.Length == 0, "admin@dev's token lacks " + string.Join(", ", adminMissing) + "; granted: " + admin.Scope);
        Assert.Contains("offline_access", admin.Scopes);
        Assert.False(string.IsNullOrEmpty(admin.RefreshToken), "Asking for offline_access gives the web app a refresh token.");

        // Accountant (Bookkeeping, demo company): every scope Bookkeeping needs, and not the admin's setup or identity scopes.
        var accountant = await host.SignInWebAsync(DevTenant.Accountant, everything);
        var accountantNeeded = NeededScopes(await PatternsOfAsync(host, "Accountant"), shipped);
        var accountantMissing = accountantNeeded.Keys.Where(s => !accountant.Scopes.Contains(s, StringComparer.Ordinal)).ToArray();
        Assert.True(accountantMissing.Length == 0, "accountant@dev's token lacks " + string.Join(", ", accountantMissing) + "; granted: " + accountant.Scope);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, accountant.Scopes);
        Assert.DoesNotContain(NewDayScopes.IdentityAdmin, accountant.Scopes);
        var beyond = accountant.Scopes.Where(s => !OpenIdScopes.Contains(s, StringComparer.Ordinal) && !accountantNeeded.ContainsKey(s)).ToArray();
        Assert.True(beyond.Length == 0, "Asking for everything must not give the accountant a scope her role does not need: " + string.Join(", ", beyond));
    }

    // ---- U91 the accountant may accept a duplicate e-invoice (#310) ---------------------------------------------------

    [Fact]
    public async Task U91_the_seeded_bookkeeping_set_has_accept_duplicate_right_after_reopen_inbound_and_no_e_invoice_wildcard()
    {
        await using var host = await StartAsync();
        var bookkeeping = (await StateAsync<PermissionSetState>(host, IdentityStreams.PermissionSet("Bookkeeping"))).Commands.ToList();

        Assert.Contains("e-invoice.accept-duplicate", bookkeeping);
        Assert.Equal(bookkeeping.IndexOf("e-invoice.reopen-inbound") + 1, bookkeeping.IndexOf("e-invoice.accept-duplicate"));
        Assert.Single(bookkeeping, p => p == "e-invoice.accept-duplicate");
        Assert.DoesNotContain("e-invoice.*", bookkeeping);
        Assert.False(CommandPattern.Matches("e-invoice.accept-duplicate", "e-invoice.set-up"), "The exact name must not reach the admin's set-up.");
    }

    [Fact]
    public async Task U91_accountant_dev_may_run_accept_duplicate_in_the_demo_company()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, "openid e-invoice.inbound")).RequireAccessToken();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, "openid e-invoice.inbound")).RequireAccessToken();

        // Control: the command is installed and its scope is in both tokens; the admin may run it.
        Assert.Equal(NewDayScopes.EInvoiceInbound, ScopeCatalog.Default.ScopeFor("e-invoice.accept-duplicate"));
        Assert.Contains("e-invoice.accept-duplicate", await MyCommandsAsync(host, admin, DemoId));

        var accountantCommands = await MyCommandsAsync(host, accountant, DemoId);
        Assert.Contains("e-invoice.discard-inbound", accountantCommands);
        Assert.Contains("e-invoice.accept-duplicate", accountantCommands);

        // The server agrees command by command (U63): the simulation is not refused on access.
        Assert.Null(await AccessRefusalAsync(host, accountant, DemoId, "e-invoice.accept-duplicate"));
    }
}
