using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/slice-4/internal-commands.md</c> section 2 (#288): the dev Accountant's Bookkeeping set covers the
/// bank and e-invoicing commands an accountant uses every day (IC11) and none of the admin's setup or identity commands
/// nor an internal one; on the real host the accountant gets the payment and e-invoicing scopes, downloads and
/// regenerates payment files and imports statements (IC13, IC14), is still refused bank account setup (IC15) and a step-up
/// command after 15 minutes (IC16). Section 3 (review): the dev agent's allow-list leaves out payment files (IC20, IC21,
/// IC22); the dev integration inherits the accountant's bank and e-invoicing commands (IC23). Needs Docker.
/// </summary>
public sealed class AccountantBankEInvoicingTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantScopes = "openid payment.post e-invoice.send e-invoice.inbound setup.admin";

    private const string LhvIban = "EE367700771000000001";

    /// <summary>The commands of #288 the accountant uses day to day.</summary>
    private static readonly string[] DayToDay =
    [
        "bank-statement.import", "bank-statement.void", "bank-entry.match-payment", "bank-entry.unmatch",
        "payment-file.create", "payment-file.regenerate", "payment-file.mark-sent", "payment-file.cancel",
        "e-invoice.send", "e-invoice.assign-vendor", "e-invoice.propose-purchase-invoice", "e-invoice.discard-inbound", "e-invoice.reopen-inbound",
    ];

    /// <summary>Commands that stay with the admin whatever else the set holds.</summary>
    private static readonly string[] AdminOnly =
        ["calendar.create", "calendar.update", "project.set-posting-setup", "bank-account.create", "bank-account.update", "e-invoice.set-up"];

    private static readonly Guid DevTenantId = DevTenant.TenantId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<string>> SeededBookkeepingAsync(IdentityTestHost host)
    {
        var state = Assert.IsAssignableFrom<IStateStore>(host.App.Services.GetRequiredService<IKernel>());
        var set = (await state.GetStateAsync(new TenantId(DevTenantId), IdentityStreams.PermissionSet("Bookkeeping"), Ct))?.State as PermissionSetState;
        return set?.Commands ?? throw new InvalidOperationException("The dev seed must define the Bookkeeping permission set.");
    }

    /// <summary>Every shipped command (module and surfaced kernel commands) with whether it is internal: the modules of <c>NewDay.Server.Distribution.Modules()</c>, the same source as the Contracts tests' IC3.</summary>
    private static (string Name, bool Internal)[] ShippedCommands()
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        return [.. catalog.Commands.Concat(catalog.SurfacedKernelCommands).Select(c => (c.Value, InternalCommandAttribute.IsOn(c.Key)))];
    }

    [Fact]
    public async Task IC11_the_seeded_bookkeeping_set_covers_the_day_to_day_bank_and_e_invoicing_commands_and_no_admin_or_internal_one()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var patterns = await SeededBookkeepingAsync(host);
        bool Allows(string command) => patterns.Any(p => CommandPattern.Matches(p, command));

        var missing = DayToDay.Where(c => !Allows(c)).ToArray();
        Assert.True(missing.Length == 0, "Bookkeeping must allow " + string.Join(", ", missing));

        var adminOnly = AdminOnly.Where(Allows).ToArray();
        Assert.True(adminOnly.Length == 0, "Bookkeeping must not allow " + string.Join(", ", adminOnly));

        // Property over the whole distribution: no Bookkeeping pattern reaches a setup, identity or internal command.
        var shipped = ShippedCommands();
        Assert.Superset(new HashSet<string>(StringComparer.Ordinal) { "e-invoice.set-up", "bank-account.create", "calendar.create", "e-invoice.record-sent" }, shipped.Select(c => c.Name).ToHashSet(StringComparer.Ordinal));
        var reached = shipped
            .Where(c => Allows(c.Name) && (c.Internal || ScopeCatalog.Default.ScopeFor(c.Name) is NewDayScopes.SetupAdmin or NewDayScopes.IdentityAdmin))
            .Select(c => $"{c.Name} ({(c.Internal ? "internal" : ScopeCatalog.Default.ScopeFor(c.Name))})")
            .ToArray();
        Assert.True(reached.Length == 0, "Bookkeeping reaches admin or internal commands: " + string.Join(", ", reached));
    }

    [Fact]
    public async Task IC13_to_IC15_the_dev_accountant_works_with_payment_files_and_statements_but_not_bank_accounts()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules());
        var fileId = await BankDownloadTests.SeedWithFileAsync(KernelOf(host));

        // IC13: the scopes.
        var signIn = await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes);
        Assert.Equal(
            [NewDayScopes.EInvoiceInbound, NewDayScopes.EInvoiceSend, NewDayScopes.PaymentPost],
            signIn.Scopes.Where(s => s.Contains('.', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());
        var token = signIn.RequireAccessToken();

        // IC14: download the payment file.
        using (var download = await GetFileAsync(host, token, fileId))
        {
            var body = await download.Content.ReadAsStringAsync(Ct);
            Assert.True(download.StatusCode == HttpStatusCode.OK, $"The accountant must download the payment file; got {(int)download.StatusCode}: {body}");
            Assert.Equal(fileId.ToString("N"), MessageId(body));
        }

        // IC14: import a statement for LHV.
        using (var upload = await UploadAsync(host, token, Encoding.UTF8.GetBytes(Camt())))
        {
            var body = await upload.Content.ReadAsStringAsync(Ct);
            Assert.True(upload.StatusCode == HttpStatusCode.OK, $"The accountant must import the statement; got {(int)upload.StatusCode}: {body}");
            var statement = JsonNode.Parse(body)!["statements"]!.AsArray().Single()!.AsObject();
            Assert.Equal(("LHV-ACC-1", true), ((string?)statement["statementId"], (bool?)statement["committed"]));
        }

        // IC14: regenerate the file (a step-up command; the sign-in a moment ago satisfies it), then download version 2.
        var regenerated = await ExecuteAsync(host, token, "payment-file.regenerate", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["fileId"] = fileId,
            ["reason"] = "bank rejected the upload",
        });
        Assert.True(regenerated.Committed && regenerated.Succeeded, "payment-file.regenerate must commit; got " + KernelJson.Canonical(regenerated.Errors));
        using (var again = await GetFileAsync(host, token, fileId))
        {
            Assert.Equal(HttpStatusCode.OK, again.StatusCode);
            Assert.Equal(fileId.ToString("N") + "-2", MessageId(await again.Content.ReadAsStringAsync(Ct)));
        }

        // IC15: bank accounts stay with the admin.
        using var refused = await host.PostCommandAsync("/commands/bank-account.create", token, DemoId, new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["code"] = "SEB",
            ["name"] = "SEB arveldus",
            ["iban"] = "EE382200221020145685",
            ["glAccount"] = "1020",
        }.ToJsonString());
        var error = await EntraHost.ErrorAsync(refused, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (error.Code, error.Rule));
    }

    [Fact]
    public async Task IC16_an_accountant_signed_in_more_than_15_minutes_ago_is_refused_a_payment_file_regeneration_until_a_fresh_sign_in()
    {
        var clock = new JumpClock();
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules(), services: s => s.AddSingleton<TimeProvider>(clock));
        var fileId = await BankDownloadTests.SeedWithFileAsync(KernelOf(host));

        // Signed in 16 minutes ago; a refresh now keeps that sign-in time (StepUpSignInTests) on a token valid now. The clock only
        // goes forward: a membership counts from the UTC day it was made, so a sign-in on the day before is refused (#1029).
        var old = await host.SignInWebAsync(DevTenant.Accountant, "openid offline_access payment.post");
        clock.Jump(TimeSpan.FromMinutes(16));
        var stale = (await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, old.RefreshToken ?? throw new InvalidOperationException("No refresh token."))).RequireAccessToken();
        Assert.True((await host.MeAsync(stale)).SignedInAt < clock.GetUtcNow().AddMinutes(-15), "Test setup: the sign-in must be older than 15 minutes.");

        var refused = await PostAsync(host, stale, "payment-file.regenerate", Regenerate(fileId));
        var error = Assert.Single(Errors(refused));
        Assert.Equal((KernelErrorCodes.RecentSignInRequired, "recent-sign-in"), ((string?)error["code"], (string?)error["rule"]));
        Assert.Equal(fileId.ToString("N"), await MessageIdAsync(host, (await host.SignInWebAsync(DevTenant.Admin, "openid payment.post")).RequireAccessToken(), fileId));

        // A fresh sign-in (the step-up) lets the same request through.
        var fresh = (await host.SignInWebAsync(DevTenant.Accountant, "openid payment.post")).RequireAccessToken();
        var regenerated = await ExecuteAsync(host, fresh, "payment-file.regenerate", Regenerate(fileId));
        Assert.True(regenerated.Committed && regenerated.Succeeded, "payment-file.regenerate must commit after a fresh sign-in; got " + KernelJson.Canonical(regenerated.Errors));
        Assert.Equal(fileId.ToString("N") + "-2", await MessageIdAsync(host, fresh, fileId));
    }

    [Fact]
    public async Task IC20_the_dev_agents_allow_list_is_the_bookkeeping_set_without_payment_files()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var agent = await AgentCommandsAsync(host);

        Assert.Equal([.. (await SeededBookkeepingAsync(host)).Where(p => p != "payment-file.*")], agent);
        Assert.DoesNotContain(CommandPattern.All, agent);
        Assert.DoesNotContain(agent, p => DayToDay.Where(c => c.StartsWith("payment-file.", StringComparison.Ordinal)).Any(c => CommandPattern.Matches(p, c)));
        Assert.Contains(agent, p => CommandPattern.Matches(p, "bank-statement.import"));
        Assert.Contains(agent, p => CommandPattern.Matches(p, "e-invoice.send"));
    }

    [Fact]
    public async Task IC21_a_restart_replaces_the_old_seeded_agent_allow_list_and_keeps_an_admins_own()
    {
        var old = await postgres.CreateDatabaseAsync();
        var edited = await postgres.CreateDatabaseAsync();
        IReadOnlyList<string> expected;
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(old))
        {
            expected = await AgentCommandsAsync(first);
            await SetAgentCommandsAsync(first, [CommandPattern.All]);
        }

        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(edited))
        {
            await SetAgentCommandsAsync(first, ["payment.*"]);
        }

        await using (var restarted = await IdentityTestHost.StartOnDatabaseAsync(old))
        {
            Assert.Equal(expected, await AgentCommandsAsync(restarted));
            Assert.DoesNotContain(CommandPattern.All, expected);
        }

        await using var kept = await IdentityTestHost.StartOnDatabaseAsync(edited);
        Assert.Equal(["payment.*"], await AgentCommandsAsync(kept));
    }

    [Fact]
    public async Task IC22_the_dev_agent_imports_statements_but_is_refused_payment_files()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules());
        var fileId = await BankDownloadTests.SeedWithFileAsync(KernelOf(host));
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, "openid payment.post")).RequireAccessToken();
        Assert.Equal(ActorKind.Agent, (await host.MeAsync(agent)).Kind);

        using (var download = await GetFileAsync(host, agent, fileId))
        {
            Assert.Equal(HttpStatusCode.Forbidden, download.StatusCode);
        }

        await AssertImportedAsync(host, agent, "LHV-AGENT-1");
    }

    [Fact]
    public async Task IC23_the_dev_integration_gets_the_payment_and_e_invoicing_scopes_and_imports_statements()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules());
        await BankDownloadTests.SeedWithFileAsync(KernelOf(host));

        var token = await OAuthFlow.ClientCredentialsAsync(host.Client, "payment.post e-invoice.send e-invoice.inbound setup.admin");

        Assert.Equal(
            [NewDayScopes.EInvoiceInbound, NewDayScopes.EInvoiceSend, NewDayScopes.PaymentPost],
            token.Scopes.Where(s => s.Contains('.', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray());
        await AssertImportedAsync(host, token.RequireAccessToken(), "LHV-INT-1");
    }

    private static JsonObject Regenerate(Guid fileId) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["fileId"] = fileId,
        ["reason"] = "bank rejected the upload",
    };

    private static async Task<JsonObject> PostAsync(IdentityTestHost host, string token, string command, JsonObject body)
    {
        using var response = await host.PostCommandAsync("/commands/" + command, token, DemoId, body.ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        return JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException($"POST /commands/{command} answered {(int)response.StatusCode} without a JSON object: {text}");
    }

    private static JsonObject[] Errors(JsonObject body) => [.. (body["errors"] as JsonArray ?? []).Select(e => Assert.IsType<JsonObject>(e))];

    private static async Task<string> MessageIdAsync(IdentityTestHost host, string token, Guid fileId)
    {
        using var download = await GetFileAsync(host, token, fileId);
        var body = await download.Content.ReadAsStringAsync(Ct);
        Assert.True(download.StatusCode == HttpStatusCode.OK, $"The download must answer 200; got {(int)download.StatusCode}: {body}");
        return MessageId(body);
    }

    private static async Task AssertImportedAsync(IdentityTestHost host, string token, string statementId)
    {
        using var upload = await UploadAsync(host, token, Encoding.UTF8.GetBytes(Camt(statementId, statementId + "-F1")));
        var body = await upload.Content.ReadAsStringAsync(Ct);
        Assert.True(upload.StatusCode == HttpStatusCode.OK, $"The statement must be imported; got {(int)upload.StatusCode}: {body}");
        var statement = JsonNode.Parse(body)!["statements"]!.AsArray().Single()!.AsObject();
        Assert.Equal((statementId, true), ((string?)statement["statementId"], (bool?)statement["committed"]));
    }

    private static async Task<IReadOnlyList<string>> AgentCommandsAsync(IdentityTestHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        IQueryable<AgentPrincipalRecord> agents = scope.ServiceProvider.GetRequiredService<IdentityDbContext>().AgentPrincipals;
        return [.. (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(agents, a => a.Id == DevTenant.McpAgentId, Ct)).Commands];
    }

    /// <summary>Test setup only: agent principals have no command, so the allow-list is set in the identity store.</summary>
    private static async Task SetAgentCommandsAsync(IdentityTestHost host, List<string> commands) =>
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(agents, a => a.Id == DevTenant.McpAgentId, Ct)).Commands = commands;
        });

    /// <summary>The real clock plus an offset the test moves, shared by the token service and the kernel.</summary>
    private sealed class JumpClock : TimeProvider
    {
        private long _offsetTicks;

        public void Jump(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));
    }

    private static string Camt(string statementId = "LHV-ACC-1", string reference = "ACC-F1") =>
        $$"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-{{statementId}}</MsgId><CreDtTm>2026-11-21T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>{{statementId}}</Id>
              <FrToDt><FrDtTm>2026-11-21T00:00:00</FrDtTm><ToDtTm>2026-11-21T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-21</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-21</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-21</Dt></BookgDt><AcctSvcrRef>{{reference}}</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;

    private static string MessageId(string pain001)
    {
        XNamespace ns = Pain001Format.Namespace;
        return XDocument.Parse(pain001).Descendants(ns + "MsgId").Single().Value;
    }

    private static async Task<HttpResponseMessage> GetFileAsync(IdentityTestHost host, string token, Guid fileId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bank/payment-files/" + fileId.ToString("D"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> UploadAsync(IdentityTestHost host, string token, byte[] file)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");

        // An agent's upload gives its own reason (#368, spec PV97); a service may give one too.
        content.Add(new StringContent(TestContexts.Reason), "reason");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bank/statements") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<CommandResult> ExecuteAsync(IdentityTestHost host, string token, string command, JsonObject body)
    {
        using var response = await host.PostCommandAsync("/commands/" + command, token, DemoId, body.ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /commands/{command} must execute (200); got {response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
    }
}
