using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using Npgsql;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>Collects every log message of a host, at every level and category, with its structured values.</summary>
internal sealed class CapturedLogs : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            owner.Messages.Enqueue($"[scope {category}] {Describe(state)}");
            return null;
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner.Messages.Enqueue($"[{logLevel} {category}] {formatter(state, exception)} {Describe(state)} {exception}");

        private static string Describe(object? state) =>
            state is IEnumerable<KeyValuePair<string, object?>> values
                ? string.Join(" ", values.Select(v => $"{v.Key}={v.Value}"))
                : state?.ToString() ?? "";
    }
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q6, Q15–Q22 (#264): <c>POST /api/identity/invitations/{id}/link</c> makes the
/// key on the server, shows it once and keeps only its hash; the link works once; clients can neither choose a key nor
/// run the link command themselves. Needs Docker (PostgreSQL and the token service, with the fake Entra ID).
/// </summary>
public sealed partial class InvitationLinkEndpointTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid identity.admin";
    private const string Mari = "mari@contoso.test";

    private static readonly RoleGrant AccountantOfDemo = new("Accountant", [DevTenant.DemoCompanyId]);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$")]
    private static partial Regex WellFormedKey();

    private static string LinkPath(Guid invitation) =>
        IdentityPaths.InvitationLink.Replace("{invitationId}", invitation.ToString("D"), StringComparison.Ordinal);

    private static async Task<string> SignInAsync(HttpClient client, string user, string scopes)
    {
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(client), request, user, consent: null);
        var token = await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException($"No code for {user}: {outcome}"));
        return token.RequireAccessToken();
    }

    private static async Task<HttpResponseMessage> RequestLinkAsync(HttpClient client, string? token, Guid invitation, Guid? commandId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, LinkPath(invitation))
        {
            Content = new StringContent(commandId is null ? "{}" : new JsonObject { ["commandId"] = commandId.Value }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> PostCommandAsync(HttpClient client, string token, string command, JsonObject body, bool simulate = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + command + (simulate ? "/simulate" : ""))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    private static JsonObject InviteBody(Guid invitation, string email = Mari) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["invitationId"] = invitation,
        ["email"] = email,
        ["expiresOn"] = EntraHost.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["roles"] = new JsonArray(new JsonObject { ["role"] = AccountantOfDemo.Role, ["companies"] = new JsonArray(DevTenant.DemoCompanyId.ToString("D")) }),
    };

    /// <summary>Invites Mari over REST as admin (no key: the generic command cannot carry one).</summary>
    private static async Task<Guid> InviteMariAsync(EntraHost host, string admin)
    {
        var invitation = Guid.NewGuid();
        await host.ExecuteOverRestAsync(admin, "identity.invite-person", InviteBody(invitation));
        return invitation;
    }

    /// <summary>Asks for a link and fails unless 200; returns the answer and the key from its link.</summary>
    private static async Task<(InvitationLink Link, string Key, HttpResponseMessage Response)> LinkAsync(HttpClient client, string admin, Guid invitation, Guid? commandId = null)
    {
        var response = await RequestLinkAsync(client, admin, invitation, commandId ?? Guid.NewGuid());
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"The link request must answer 200; got {response.StatusCode}: {text}");
        var link = JsonSerializer.Deserialize<InvitationLink>(text, IdentityTestHost.Json) ?? throw new InvalidOperationException("No link in " + text);
        var key = QueryHelpers.ParseQuery(new Uri(link.Link).Query)["key"].ToString();
        return (link, key, response);
    }

    private static string PathOf(InvitationLink link) => new Uri(link.Link).PathAndQuery;

    /// <summary>The token service accepting on its own: a system actor in the dev tenant.</summary>
    private static async Task<ExecutionResult> AcceptWithKeyAsync(IKernel kernel, Guid invitation, string key)
    {
        var context = new CommandContext(EntraHost.DevTenantId, new CompanyId(Guid.Empty), new Actor("token-service-test", ActorKind.System));
        var subject = Guid.NewGuid().ToString("D");
        return await kernel.ExecuteAsync(context, new AcceptInvitation(Guid.NewGuid(), invitation, Guid.NewGuid(), FakeEntra.IssuerOf(FakeEntra.FabrikamTenant), subject, "someone@fabrikam.test", false, EntraHost.Today, "Some One", key), Ct);
    }

    // ---- Q15: the link is made by the server and shown once; it lets one person in -------------------------------

    [Fact]
    public async Task Q15_an_admin_gets_a_server_made_link_once_and_it_lets_one_person_in()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await SignInAsync(host.Client, DevTenant.Admin, AdminScopes);
        var invitation = await InviteMariAsync(host, admin);
        var commandId = Guid.NewGuid();

        var (link, key, response) = await LinkAsync(host.Client, admin, invitation, commandId);
        using (response)
        {
            Assert.True(response.Headers.CacheControl?.NoStore == true, "The answer holding the key must not be cached: Cache-Control: no-store.");
        }

        var uri = new Uri(link.Link);
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal(IdentityPaths.Invitation, uri.AbsolutePath);
        Assert.Equal(DevTenant.Slug, query["tenant"].ToString());
        Assert.Equal(invitation.ToString("D"), query["id"].ToString());
        Assert.Matches(WellFormedKey(), key);
        Assert.Equal(invitation, link.InvitationId);
        Assert.Equal(EntraHost.Today.AddDays(7), link.ExpiresOn);

        var state = await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation));
        Assert.Equal(IdentityGivens.LinkKeyHash(key), state?.LinkKeyHash);
        var audit = Assert.Single(await host.AuditAsync(commandId));
        Assert.Equal("identity.issue-invitation-link", audit.CommandName);
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), audit.Actor);
        var command = Assert.IsType<IssueInvitationLink>(audit.Command);
        Assert.Equal(IdentityGivens.LinkKeyHash(key), command.LinkKeyHash);
        Assert.DoesNotContain(key, KernelJson.Canonical(audit), StringComparison.Ordinal);

        // A person from another directory, with another email, comes in through the link.
        var work = new EntraUser("m.maasikas@fabrikam.test") { TenantId = FakeEntra.FabrikamTenant };
        var joined = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake, PathOf(link), work);
        Assert.True(joined.Status == HttpStatusCode.OK && joined.Location is null, $"The link must end on a page saying the person joined; got {joined}");
        var person = Assert.Single(await host.PersonsAsync(work.Issuer, work.ObjectId.ToString("D")));
        Assert.Equal(MemberStatus.Active, (await host.StateAsync<MembershipState>(IdentityStreams.Membership(person.Id)))?.Status);

        // Single use.
        var other = new EntraUser("intruder@fabrikam.test", "In Truder") { TenantId = FakeEntra.FabrikamTenant };
        var reused = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake, PathOf(link), other);
        Assert.True(reused.Status == HttpStatusCode.Forbidden, $"A used link must be refused; got {reused}");
        Assert.Contains(IdentityErrors.InvitationNotPending, reused.Body, StringComparison.Ordinal);
        Assert.Empty(await host.PersonsAsync(other.Issuer, other.ObjectId.ToString("D")));
    }

    // ---- Q16: only the hash is at rest ----------------------------------------------------------------------------

    [Fact]
    public async Task Q16_the_key_is_nowhere_in_the_database_only_its_hash()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await SignInAsync(host.Client, DevTenant.Admin, AdminScopes);
        var invitation = await InviteMariAsync(host, admin);

        var (_, key, response) = await LinkAsync(host.Client, admin, invitation);
        response.Dispose();

        var (holdingKey, holdingHash) = await TablesContainingAsync(host.Database, key, IdentityGivens.LinkKeyHash(key));
        Assert.True(holdingKey.Count == 0, "The key must not be stored anywhere; found in " + string.Join(", ", holdingKey));
        Assert.NotEmpty(holdingHash);
    }

    /// <summary>The tables (schema.table) whose rows, as text, contain each of two strings.</summary>
    private static async Task<(List<string> First, List<string> Second)> TablesContainingAsync(string database, string first, string second)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "SELECT quote_ident(table_schema) || '.' || quote_ident(table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')",
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        Assert.NotEmpty(tables);
        var withFirst = new List<string>();
        var withSecond = new List<string>();
        foreach (var table in tables)
        {
#pragma warning disable CA2100 // The table names come from the catalog, quoted with quote_ident.
            await using var search = new NpgsqlCommand($"SELECT bool_or(t::text LIKE '%' || @a || '%'), bool_or(t::text LIKE '%' || @b || '%') FROM {table} AS t", connection);
#pragma warning restore CA2100
            search.Parameters.AddWithValue("a", first);
            search.Parameters.AddWithValue("b", second);
            await using var reader = await search.ExecuteReaderAsync(Ct);
            if (await reader.ReadAsync(Ct))
            {
                if (!reader.IsDBNull(0) && reader.GetBoolean(0))
                {
                    withFirst.Add(table);
                }

                if (!reader.IsDBNull(1) && reader.GetBoolean(1))
                {
                    withSecond.Add(table);
                }
            }
        }

        return (withFirst, withSecond);
    }

    // ---- Q17: never in a log message ---------------------------------------------------------------------------------

    [Fact]
    public async Task Q17_the_key_is_in_no_log_message_when_issued_or_used()
    {
        // Every level and category, ASP.NET Core's request logs included: they write the full query string, and the
        // link carries the key there (spec open question 16).
        using var fake = new FakeEntra();
        var logs = new CapturedLogs();
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. EntraHost.EntraArgs(fake)],
            [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName).ConfigurePrimaryHttpMessageHandler(fake.CreateHandler);
        builder.Logging.AddProvider(logs);
        builder.Logging.AddFilter<CapturedLogs>(null, LogLevel.Trace);
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        var admin = await SignInAsync(client, DevTenant.Admin, AdminScopes);
        var invitation = Guid.NewGuid();
        using (var invited = await PostCommandAsync(client, admin, "identity.invite-person", InviteBody(invitation)))
        {
            IdentityTestHost.ExpectStatus(invited.StatusCode, HttpStatusCode.OK, "The invitation must commit: " + await invited.Content.ReadAsStringAsync(Ct));
        }

        var (link, key, response) = await LinkAsync(client, admin, invitation);
        response.Dispose();
        var work = new EntraUser("m.maasikas@fabrikam.test") { TenantId = FakeEntra.FabrikamTenant };
        var joined = await EntraFlow.WalkAsync(new TestBrowser(client), fake, PathOf(link), work);
        Assert.True(joined.Status == HttpStatusCode.OK, $"Precondition: the link must work; got {joined}");

        Assert.NotEmpty(logs.Messages);
        var leaks = logs.Messages.Where(m => m.Contains(key, StringComparison.Ordinal)).ToArray();
        Assert.True(leaks.Length == 0, "The invite link key must not reach the logs:" + Environment.NewLine + string.Join(Environment.NewLine, leaks.Take(10)));
    }

    // ---- Q18: who may ask -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Q18_without_a_token_without_identity_admin_for_an_unknown_invitation_or_without_a_command_id_the_link_is_refused()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await SignInAsync(host.Client, DevTenant.Admin, AdminScopes);
        var accountant = await SignInAsync(host.Client, DevTenant.Accountant, "openid customer.write sales.post");
        var invitation = await InviteMariAsync(host, admin);
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;

        using (var anonymous = await RequestLinkAsync(host.Client, null, invitation, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        using (var noScope = await RequestLinkAsync(host.Client, accountant, invitation, Guid.NewGuid()))
        {
            var error = await EntraHost.ErrorAsync(noScope, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.IdentityAdmin), (error.Code, error.Rule));
        }

        using (var unknown = await RequestLinkAsync(host.Client, admin, Guid.NewGuid(), Guid.NewGuid()))
        {
            var error = await EntraHost.ErrorAsync(unknown, HttpStatusCode.UnprocessableEntity);
            Assert.Equal((IdentityErrors.InvitationNotFound, "invitationId"), (error.Code, error.Field));
        }

        using (var noCommandId = await RequestLinkAsync(host.Client, admin, invitation, commandId: null))
        {
            var error = await EntraHost.ErrorAsync(noCommandId, HttpStatusCode.BadRequest);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "commandId"), (error.Code, error.Field));
        }

        Assert.Equal(versions, (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count);
        Assert.Null((await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);
    }

    [Fact]
    public async Task Q18_an_agent_cannot_get_a_link_even_with_identity_admin()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var invitation = Guid.NewGuid();
        using (var invited = await host.PostCommandAsync("/commands/identity.invite-person", admin, body: InviteBody(invitation).ToJsonString()))
        {
            IdentityTestHost.ExpectStatus(invited.StatusCode, HttpStatusCode.OK, "The invitation must commit: " + await invited.Content.ReadAsStringAsync(Ct));
        }

        _ = await host.SignInMcpAsync(DevTenant.Admin, AdminScopes);
        await host.UpdateIdentityAsync(async db =>
        {
            foreach (var agent in db.AgentPrincipals)
            {
                agent.Commands = ["*"];
            }

            await Task.CompletedTask;
        });
        var agentToken = await host.SignInMcpAsync(DevTenant.Admin, AdminScopes);
        Assert.Contains(NewDayScopes.IdentityAdmin, agentToken.Scopes);

        using var response = await RequestLinkAsync(host.Client, agentToken.RequireAccessToken(), invitation, Guid.NewGuid());

        var error = await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(IdentityErrors.LinkNeedsPerson, error.Code);
        var store = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>());
        var state = (await store.GetStateAsync(new TenantId(DevTenant.TenantId), IdentityStreams.Invitation(invitation), Ct))?.State as InvitationState;
        Assert.NotNull(state);
        Assert.Null(state.LinkKeyHash);
    }

    // ---- Q19, Q20: retries and races -------------------------------------------------------------------------------------

    [Fact]
    public async Task Q19_a_retried_request_shows_no_key_and_keeps_the_first_link()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await SignInAsync(host.Client, DevTenant.Admin, AdminScopes);
        var invitation = await InviteMariAsync(host, admin);
        var commandId = Guid.NewGuid();
        var (link, key, first) = await LinkAsync(host.Client, admin, invitation, commandId);
        first.Dispose();
        var versions = (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count;

        using var retry = await RequestLinkAsync(host.Client, admin, invitation, commandId);
        var body = await retry.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Contains(IdentityErrors.LinkAlreadyIssued, body, StringComparison.Ordinal);
        Assert.DoesNotContain(key, body, StringComparison.Ordinal);
        Assert.Null((JsonNode.Parse(body) as JsonObject)?["link"]);
        Assert.Equal(versions, (await host.VersionsAsync(IdentityStreams.Invitation(invitation))).Count);
        Assert.Equal(IdentityGivens.LinkKeyHash(key), (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash);

        var work = new EntraUser("m.maasikas@fabrikam.test") { TenantId = FakeEntra.FabrikamTenant };
        var joined = await EntraFlow.WalkAsync(new TestBrowser(host.Client), fake, PathOf(link), work);
        Assert.True(joined.Status == HttpStatusCode.OK, $"The first link must still work after a retry; got {joined}");
    }

    [Fact]
    public async Task Q20_of_two_links_asked_for_at_once_exactly_one_works()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var admin = await SignInAsync(host.Client, DevTenant.Admin, AdminScopes);
        var invitation = await InviteMariAsync(host, admin);

        var responses = await Task.WhenAll(
            RequestLinkAsync(host.Client, admin, invitation, Guid.NewGuid()),
            RequestLinkAsync(host.Client, admin, invitation, Guid.NewGuid()));
        var keys = new List<string>();
        foreach (var response in responses)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(Ct);
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var link = JsonSerializer.Deserialize<InvitationLink>(text, IdentityTestHost.Json)!;
                    keys.Add(QueryHelpers.ParseQuery(new Uri(link.Link).Query)["key"].ToString());
                }
                else
                {
                    Assert.True((int)response.StatusCode is >= 400 and < 500, $"A losing request is a typed refusal, not a server error; got {response.StatusCode}: {text}");
                }
            }
        }

        Assert.NotEmpty(keys);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        var stored = (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.LinkKeyHash;
        var live = Assert.Single(keys, k => IdentityGivens.LinkKeyHash(k) == stored);
        foreach (var dead in keys.Where(k => k != live))
        {
            var refused = await AcceptWithKeyAsync(host.Kernel, invitation, dead);
            Assert.Contains(refused.Errors, e => e.Code == IdentityErrors.InvitationMismatch);
        }

        var accepted = await AcceptWithKeyAsync(host.Kernel, invitation, live);
        Assert.True(accepted.Committed && accepted.Succeeded, KernelJson.Canonical(accepted.Errors));
    }

    // ---- Q6, Q21: clients can neither choose a key nor run the link command ------------------------------------------

    [Fact]
    public async Task Q21_an_invitation_with_a_client_chosen_key_hash_is_refused_and_nothing_is_saved()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var invitation = Guid.NewGuid();
        var body = InviteBody(invitation);
        body["linkKeyHash"] = IdentityGivens.LinkKeyHash("k1");

        foreach (var simulate in new[] { true, false })
        {
            using var response = await host.PostCommandAsync("/commands/identity.invite-person" + (simulate ? "/simulate" : ""), admin, body: body.ToJsonString());
            var error = await EntraHost.ErrorAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "linkKeyHash", "server-filled"), (error.Code, error.Field, error.Rule));
        }

        var store = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Null(await store.GetStateAsync(new TenantId(DevTenant.TenantId), IdentityStreams.Invitation(invitation), Ct));
    }

    [Fact]
    public async Task Q6_the_link_command_is_closed_to_REST_even_for_an_admin()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var invitation = Guid.NewGuid();
        using (var invited = await host.PostCommandAsync("/commands/identity.invite-person", admin, body: InviteBody(invitation).ToJsonString()))
        {
            IdentityTestHost.ExpectStatus(invited.StatusCode, HttpStatusCode.OK, "The invitation must commit: " + await invited.Content.ReadAsStringAsync(Ct));
        }

        var issue = new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invitationId"] = invitation,
            ["linkKeyHash"] = IdentityGivens.LinkKeyHash("k1"),
            ["issuedOn"] = EntraHost.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };

        foreach (var simulate in new[] { true, false })
        {
            using var response = await host.PostCommandAsync("/commands/identity.issue-invitation-link" + (simulate ? "/simulate" : ""), admin, body: issue.ToJsonString());
            Assert.Equal(AccessErrorCodes.InternalCommand, (await EntraHost.ErrorAsync(response, HttpStatusCode.Forbidden)).Code);
        }

        var store = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>());
        var state = (await store.GetStateAsync(new TenantId(DevTenant.TenantId), IdentityStreams.Invitation(invitation), Ct))?.State as InvitationState;
        Assert.Null(state?.LinkKeyHash);
    }

    // ---- Q22: an older, client-chosen short key cannot be redeemed ----------------------------------------------------

    [Fact]
    public async Task Q22_a_short_key_whose_hash_an_older_version_stored_is_refused_at_the_link_page()
    {
        using var fake = new FakeEntra();
        await using var host = await EntraHost.StartAsync(postgres, fake);
        var invitation = Guid.NewGuid();
        await host.GivenAsync(EntraHost.Invite(Mari, [AccountantOfDemo], invitation, linkKeyHash: IdentityGivens.LinkKeyHash("k1")));
        var guesser = new EntraUser("guesser@fabrikam.test", "Guess Er") { TenantId = FakeEntra.FabrikamTenant };

        var walk = await EntraFlow.WalkAsync(
            new TestBrowser(host.Client), fake, $"{IdentityPaths.Invitation}?tenant={DevTenant.Slug}&id={invitation:D}&key=k1", guesser);

        Assert.True(walk.Status == HttpStatusCode.Forbidden, $"A key that is not 43 base64url characters must be refused; got {walk}");
        Assert.Contains(IdentityErrors.InvitationMismatch, walk.Body, StringComparison.Ordinal);
        Assert.Equal(InvitationStatus.Pending, (await host.StateAsync<InvitationState>(IdentityStreams.Invitation(invitation)))?.Status);
        Assert.Empty(await host.PersonsAsync(guesser.Issuer, guesser.ObjectId.ToString("D")));
    }
}
