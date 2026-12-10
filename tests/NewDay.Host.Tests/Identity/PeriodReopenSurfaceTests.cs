using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// ADR 0008 item 12 and spec K8 / I3 on the real host with identity and the PostgreSQL kernel: the finance module
/// offers the kernel's <c>period.reopen</c> on the surfaces, because a <c>period.closed</c> refusal suggests it and a
/// suggestion nobody can run is a dead end. Its scope stays <c>setup.admin</c>. Needs Docker.
/// </summary>
public sealed class PeriodReopenSurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Reopen = "period.reopen";

    /// <summary>The accountant asks for setup.admin too; the token service must not grant it (accountants do not reopen books).</summary>
    private const string AccountantAskingForSetup = "openid customer.write sales.post setup.admin";

    private static readonly DateOnly October = new(2026, 10, 1);

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    [Fact]
    public async Task Period_reopen_is_a_command_on_the_contracts_and_in_the_openapi_document()
    {
        // [SCENARIO] ADR 0008 item 12 / K8: a period.closed refusal suggests period.reopen. The web app, REST
        // callers and integrators only know a command exists from GET /contracts and the OpenAPI document; a
        // suggestion that is on neither cannot be acted on.
        var (host, _) = await StartSeededAsync();
        await using (host)
        {
            var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

            var commands = Obj(await OkAsync(host, ContractEndpoints.ContractsPath, admin))["commands"];
            Assert.Contains(Reopen, Column(commands, "name"));

            var openApi = Obj(await OkAsync(host, ContractEndpoints.OpenApiPath, token: null));
            var paths = Obj(openApi["paths"]);
            Assert.True(paths.ContainsKey("/commands/" + Reopen), "The OpenAPI document must describe POST /commands/period.reopen.");
        }
    }

    [Fact]
    public async Task The_contracts_name_the_scope_each_command_needs_from_the_scope_catalog()
    {
        // [SCENARIO] #221: the web app shows a list's create button only when the user's scopes allow the
        // command, so GET /contracts names each command's scope, taken from the catalog that authorizes it.
        var (host, _) = await StartSeededAsync();
        await using (host)
        {
            var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

            var commands = ((JsonArray)Obj(await OkAsync(host, ContractEndpoints.ContractsPath, admin))["commands"]!).Select(c => (JsonObject)c!).ToArray();
            string ScopeOf(string name) => (string)((JsonArray)commands.Single(c => (string)c["name"]! == name)["scopes"]!).Single()!;
            Assert.Equal(NewDayScopes.SalesPost, ScopeOf("sales.post-invoice"));
            Assert.Equal(NewDayScopes.CustomerWrite, ScopeOf("customer.create"));
            Assert.Equal(NewDayScopes.SetupAdmin, ScopeOf(Reopen));
        }
    }

    [Fact]
    public async Task The_accountant_is_refused_period_reopen_naming_the_setup_scope()
    {
        // [SCENARIO] I3 applied to periods: reopening a closed period changes the books after the fact, so it is a
        // setup.admin action. The accountant asking for the scope does not get it, and the refusal names the
        // missing scope so a person knows whom to ask. The period stays closed.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            await GivenAsync(kernel, Demo, new ClosePeriod(Guid.NewGuid(), October));
            var token = await host.SignInWebAsync(DevTenant.Accountant, AccountantAskingForSetup);
            Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);

            using var response = await PostAsync(host, Reopen, ReopenBody(), token.RequireAccessToken(), DemoId);

            var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
            Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);

            using var stillClosed = await PostAsync(host, "sales.post-invoice", InvoiceBody(new DateOnly(2026, 10, 15)), token.RequireAccessToken(), DemoId);
            Assert.Contains(PeriodErrorCodes.Closed, await ErrorCodesAsync(stillClosed));
        }
    }

    [Fact]
    public async Task The_admin_reopens_a_closed_period_over_rest_and_an_invoice_dated_in_it_then_posts()
    {
        // [SCENARIO] K8 end to end: October is closed, so an invoice dated 15 Oct is refused period.closed. The
        // admin runs the suggested command over REST; it commits, and the same invoice now posts into October.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            await GivenAsync(kernel, Demo, new ClosePeriod(Guid.NewGuid(), October));
            var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
            var oct15 = new DateOnly(2026, 10, 15);

            using (var refused = await PostAsync(host, "sales.post-invoice", InvoiceBody(oct15), admin, DemoId))
            {
                Assert.Contains(PeriodErrorCodes.Closed, await ErrorCodesAsync(refused));
            }

            var reopened = await PostCommandAsync(host, admin, Reopen, ReopenBody(), DemoId);
            Assert.True(reopened.Committed, "period.reopen by the admin must commit.");

            var posted = await PostCommandAsync(host, admin, "sales.post-invoice", InvoiceBody(oct15), DemoId);
            Assert.True(posted.Committed, "After the reopen, an invoice dated in October must post.");
        }
    }

    private static JsonObject ReopenBody() => new() { ["commandId"] = Guid.NewGuid(), ["start"] = "2026-10-01" };

    private static JsonObject InvoiceBody(DateOnly postingDate) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["customerId"] = CustomerC,
        ["postingDate"] = postingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ["lines"] = new JsonArray(new JsonObject
        {
            ["description"] = "Consulting",
            ["quantity"] = 1,
            ["unitPrice"] = 100,
            ["productGroup"] = EstonianPostingGroups.Services,
            ["taxCategory"] = EstonianTaxCategories.Standard,
        }),
    };

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string contractName, JsonObject body, string token, string? company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + contractName)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>The codes of a refused command; fails if the command was not refused.</summary>
    private static async Task<string?[]> ErrorCodesAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        var body = Obj(JsonNode.Parse(text));
        Assert.True(body["committed"]?.GetValue<bool>() != true, $"The command must be refused, not committed; got {(int)response.StatusCode}: {text}");
        return Column(body["errors"], "code");
    }

    /// <summary>The host on a fresh database with the demo company (pack applied, 2026 open) and customer C (DOMESTIC).</summary>
    private async Task<(IdentityTestHost Host, NewDay.Kernel.Postgres.PostgresKernel Kernel)> StartSeededAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(CustomerC, "Acme OÜ", "10000001"));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }
}
