using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewCompany = NewDay.Modules.Finance.CreateCompany;
using NewCustomer = NewDay.Modules.Sales.CreateCustomer;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Shared givens and HTTP helpers of the read surface tests (ADR 0008): the slice's modules on the real host
/// with identity and the PostgreSQL kernel, the demo company of the dev tenant, and plain GETs with a bearer
/// token and an optional <c>X-Company-Id</c>.
/// </summary>
internal static class ReadSurface
{
    /// <summary>The accountant's web scopes (spec M2/M3).</summary>
    public const string AccountantScopes = "openid customer.write sales.post";

    /// <summary>Every scope the admin has.</summary>
    public const string AdminScopes = "openid customer.write sales.post setup.admin identity.admin";

    public static readonly Guid Demo = DevTenant.DemoCompanyId;

    public static readonly string DemoId = Demo.ToString("D");

    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The modules of a sales company, in hook order.</summary>
    public static IModule[] SalesModules() => [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>A system context in a company of the dev tenant, for givens run straight on the kernel.</summary>
    public static CommandContext Seed(Guid company) => new(new TenantId(DevTenant.TenantId), new CompanyId(company), new Actor("seed", ActorKind.System));

    /// <summary>The host's PostgreSQL kernel.</summary>
    public static PostgresKernel KernelOf(IdentityTestHost host) => Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());

    /// <summary>Executes each command as its own plan in the company; fails the test unless each commits.</summary>
    public static async Task GivenAsync(PostgresKernel kernel, Guid company, params Command[] commands)
    {
        foreach (var command in commands)
        {
            await GivenAsync(kernel, company, CommandPlan.Of(command));
        }
    }

    /// <summary>Executes a plan in the company; fails the test unless it commits.</summary>
    public static async Task GivenAsync(PostgresKernel kernel, Guid company, CommandPlan plan)
    {
        var result = await kernel.ExecuteAsync(Seed(company), plan, Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>A company with the Estonian pack applied and 2026 open, created in its own context.</summary>
    public static CommandPlan CompanyPlan(Guid company, string name, string registrationNumber) =>
        new(Guid.NewGuid(),
        [
            new NewCompany(Guid.NewGuid(), company, name, registrationNumber, "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
        ]);

    /// <summary>A domestic customer with 14 days' payment terms and every optional text set.</summary>
    public static NewCustomer Customer(Guid id, string name, string registrationNumber) =>
        new(Guid.NewGuid(), id, name, EstonianPostingGroups.Domestic, 14, registrationNumber, "EE1" + registrationNumber, "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>One line of services at the standard rate.</summary>
    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting") =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    /// <summary>Spec V1: 3 x 100.00 consulting and 1 x 50.00 travel at 24% = 350.00 + 84.00 = 434.00.</summary>
    public static NewInvoice V1Invoice(Guid customer) =>
        new(Guid.NewGuid(), customer, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    /// <summary>GET with an optional bearer token and company header.</summary>
    public static async Task<HttpResponseMessage> GetAsync(IdentityTestHost host, string path, string? token, string? company = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>GETs a path and returns the 200 body as JSON; fails with the body otherwise.</summary>
    public static async Task<JsonNode> OkAsync(IdentityTestHost host, string path, string? token, string? company = null)
    {
        using var response = await GetAsync(host, path, token, company);
        return await OkBodyAsync(response, path);
    }

    /// <summary>The 200 body of a response as JSON; fails with the body otherwise.</summary>
    public static async Task<JsonNode> OkBodyAsync(HttpResponseMessage response, string what)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"GET {what} must answer 200; got {(int)response.StatusCode} {response.StatusCode}: {body}");
        return JsonNode.Parse(body) ?? throw new InvalidOperationException($"GET {what} answered JSON null.");
    }

    /// <summary>The single typed error of an ErrorResponse (<c>{ errors: [...] }</c>); fails unless the status is <paramref name="expected"/>.</summary>
    public static async Task<TypedError> ErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, expected, $"Expected {(int)expected} {expected}; got {(int)response.StatusCode} {response.StatusCode}: {body}");
        ErrorResponse? errors;
        try
        {
            errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options);
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"The refusal body must be an ErrorResponse; got: {body}", e);
        }

        Assert.NotNull(errors);
        Assert.NotNull(errors.Errors);
        return Assert.Single(errors.Errors);
    }

    /// <summary>GETs a path and returns its single typed error; fails unless the status is <paramref name="expected"/>.</summary>
    public static async Task<TypedError> RefusedAsync(IdentityTestHost host, string path, string? token, string? company, HttpStatusCode expected)
    {
        using var response = await GetAsync(host, path, token, company);
        return await ErrorAsync(response, expected);
    }

    /// <summary>The reason the tests give where one is needed (agents, commands marked [RequiresReason]; #368).</summary>
    public const string Reason = TestContexts.Reason;

    /// <summary>The body with <c>provenance.reason</c> set (REST body, MCP arguments or plan), for an agent or a marked command.</summary>
    public static JsonObject Because(JsonObject body, string reason = Reason)
    {
        body["provenance"] = new JsonObject { ["reason"] = reason };
        return body;
    }

    /// <summary>
    /// POSTs a command over REST (<c>POST /commands/{name}</c>) and fails unless it commits. A body without
    /// <c>provenance</c> gets the shared test reason (#368: agents and marked commands need one).
    /// </summary>
    public static async Task<CommandResult> PostCommandAsync(IdentityTestHost host, string token, string contractName, JsonObject body, string? company = null)
    {
        if (!body.ContainsKey("provenance"))
        {
            Because(body);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + contractName)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /commands/{contractName} must execute (200); got {response.StatusCode}: {text}");
        var result = JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.True(result.Committed && result.Succeeded, $"{contractName} must commit; got {text}");
        return result;
    }

    // ---- JSON reading -------------------------------------------------------------------------------

    public static JsonArray Arr(JsonNode? node) => Assert.IsType<JsonArray>(node);

    public static JsonObject Obj(JsonNode? node) => Assert.IsType<JsonObject>(node);

    public static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static decimal Dec(JsonNode? node) => Assert.IsAssignableFrom<JsonValue>(node).GetValue<decimal>();

    /// <summary>A JSON number's exact text, e.g. "434.00": decimals keep their scale on the wire.</summary>
    public static string Raw(JsonNode? node) => Assert.IsAssignableFrom<JsonValue>(node).ToJsonString();

    /// <summary>The string member <paramref name="property"/> of every element.</summary>
    public static string?[] Column(JsonNode? array, string property) => [.. Arr(array).Select(row => Str(Obj(row)[property]))];

    /// <summary>The element whose string member <paramref name="property"/> is <paramref name="value"/>; fails unless exactly one.</summary>
    public static JsonObject Find(JsonNode? array, string property, string value) =>
        Obj(Assert.Single(Arr(array), n => Str(Obj(n)[property]) == value));

    /// <summary>A reference's entity, written as <c>"entity"</c> or <c>{ "entity": "..." }</c> (both appear in the web app's adapter).</summary>
    public static string? ReferenceEntity(JsonNode? reference) => reference switch
    {
        JsonObject o => Str(o["entity"]),
        JsonValue => Str(reference),
        _ => null,
    };
}

/// <summary>
/// One host and database for the read tests that only read: the demo company with four customers, eleven
/// invoices and two credit memos, a second company "Aurora AS" with its own SI-1, and two created currencies.
/// Everything is posted before the first test, so every test sees the same data whatever the order.
/// </summary>
public sealed class SeededReadHost : IAsyncLifetime
{
    public static readonly Guid AcmeId = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid BravoId = new("00000000-0000-4000-8000-00000000c0b2");
    public static readonly Guid CharlieId = new("00000000-0000-4000-8000-00000000c0c3");
    public static readonly Guid DeltaId = new("00000000-0000-4000-8000-00000000c0d4");

    /// <summary>The other company of the tenant; the accountant has no role in it.</summary>
    public static readonly Guid Aurora = new("0d000000-0000-4000-8000-0000000000e2");

    /// <summary>Aurora's own customer.</summary>
    public static readonly Guid AuroraCustomerId = new("00000000-0000-4000-8000-0000000000e9");

    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    /// <summary>accountant@dev: a role in the demo company only.</summary>
    public string Accountant => _accountant?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _accountant;

    /// <summary>admin@dev: a tenant-wide role.</summary>
    public string Admin => _admin?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _admin;

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: ReadSurface.SalesModules());
        var kernel = ReadSurface.KernelOf(_host);
        var demo = ReadSurface.Demo;

        await ReadSurface.GivenAsync(kernel, demo, EstonianDemoCompany.Plan(demo, 2026));
        await ReadSurface.GivenAsync(
            kernel,
            demo,
            new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2),
            new CreateCurrency(Guid.NewGuid(), "CHF", "Swiss franc", 2),
            ReadSurface.Customer(AcmeId, "Acme OÜ", "10000001"),
            ReadSurface.Customer(BravoId, "bravo Ehitus AS", "10000002"),
            ReadSurface.Customer(CharlieId, "Charlie Kala OÜ", "10000003"),
            ReadSurface.Customer(DeltaId, "Delta Puit OÜ", "10000004"));

        // SI-1: spec V1 to Acme, 434.00. SI-2 to bravo; SI-3 .. SI-10 to Charlie; each 1 x 10.00 = 12.40.
        await ReadSurface.GivenAsync(kernel, demo, ReadSurface.V1Invoice(AcmeId));
        await ReadSurface.GivenAsync(kernel, demo, new NewInvoice(Guid.NewGuid(), BravoId, ReadSurface.Nov5, [ReadSurface.Line(1m, 10.00m)]));
        for (var i = 3; i <= 10; i++)
        {
            await ReadSurface.GivenAsync(kernel, demo, new NewInvoice(Guid.NewGuid(), CharlieId, ReadSurface.Nov5, [ReadSurface.Line(1m, 10.00m)]));
        }

        // SI-11 to Delta, back-dated to 1 Oct: the newest number with the oldest posting date.
        await ReadSurface.GivenAsync(kernel, demo, new NewInvoice(Guid.NewGuid(), DeltaId, new DateOnly(2026, 10, 1), [ReadSurface.Line(1m, 10.00m)]));

        // SC-1 credits SI-3 (Charlie), SC-2 credits SI-2 (bravo), both on 6 Nov.
        await ReadSurface.GivenAsync(
            kernel,
            demo,
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-3", new DateOnly(2026, 11, 6)),
            new PostSalesCreditMemo(Guid.NewGuid(), "SI-2", new DateOnly(2026, 11, 6)));

        // Aurora AS: its own SI-1 of 999.00 + 24% = 1238.76 to its own customer.
        await ReadSurface.GivenAsync(kernel, Aurora, ReadSurface.CompanyPlan(Aurora, "Aurora AS", "87654321"));
        await ReadSurface.GivenAsync(
            kernel,
            Aurora,
            ReadSurface.Customer(AuroraCustomerId, "Aurora Klient OÜ", "20000001"),
            new NewInvoice(Guid.NewGuid(), AuroraCustomerId, ReadSurface.Nov5, [ReadSurface.Line(1m, 999.00m)]));

        _accountant = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, ReadSurface.AccountantScopes);
        _admin = await FixtureToken.SignInAsync(_host, DevTenant.Admin, ReadSurface.AdminScopes);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}
