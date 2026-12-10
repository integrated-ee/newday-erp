using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// The review of PR #457, INV19a over the production read path: on the real host with identity and the PostgreSQL kernel
/// (needs Docker), <c>GET /queries/inventory.setup-warnings</c> shows <c>inventory.setup-not-applied</c> (productGroup GOODS,
/// account 1500) for a company on pack 11 whose 1500 was renamed before the upgrade to pack 12.
/// </summary>
public sealed class InventorySetupWarningsHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scopes = "openid setup.admin customer.write sales.post";

    private sealed record Started(WebApplication App, HttpClient Client, string Token, PostgresKernel Kernel) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private async Task<Started> StartAsync(OlderEstonianPackForHost older)
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"],
            [new FinanceModule(), new LedgerModule(), new PaymentsModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), older]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        var browser = new TestBrowser(client);
        var request = IdentityTestHost.WebRequest(Scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, DevTenant.Admin, consent: null);
        var token = (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
        return new Started(app, client, token, kernel);
    }

    private static async Task<HttpResponseMessage> GetAsync(Started host, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task INV19a_the_setup_warnings_query_over_rest_shows_setup_not_applied_after_the_upgrade()
    {
        var older = new OlderEstonianPackForHost();
        await using var host = await StartAsync(older);
        await GivenAsync(host.Kernel, Demo,
            new NewDay.Modules.Finance.CreateCompany(Guid.NewGuid(), Demo, "Demo OÜ", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new UpdateAccount(Guid.NewGuid(), "1500", Name: "Prepayments"));
        older.Active = false;
        await GivenAsync(host.Kernel, Demo, new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));

        using var response = await GetAsync(host, "/queries/" + InventoryReadNames.SetupWarnings);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");

        var rows = Assert.IsType<JsonArray>(JsonNode.Parse(body)).Select(r => Assert.IsType<JsonObject>(r)).ToArray();
        var warning = Assert.Single(rows, r => (string?)r["code"] == "inventory.setup-not-applied");
        var args = Assert.IsType<JsonObject>(warning["args"]);
        Assert.Equal(("GOODS", "1500"), ((string?)args["productGroup"], (string?)args["account"]));
    }
}

/// <summary>
/// The Estonian pack before inventory (version − 1) for the host tests: 1500 Varud allows direct posting and the two
/// inventory steps are missing. Turn <see cref="Active"/> off to upgrade.
/// </summary>
public sealed class OlderEstonianPackForHost : IModule
{
    public bool Active { get; set; } = true;

    public string Name => "ee-before-inventory";

    public void Register(IModuleBuilder builder) => builder.Provide(SetupPacks.Content, new Supplier(this));

    private static SetupPack Build()
    {
        var steps = EstonianSetup.Pack.Steps
            .Where(s => s.Key is not "account-update:1500:no-direct-posting" and not "inventory-setup:GOODS")
            .Select(s => s.Key == "account:1500"
                ? s with { Create = id => new CreateAccount(id, "1500", "Varud", AccountCategory.Asset, DirectPosting: true) }
                : s)
            .ToArray();
        return new SetupPack(EstonianLocalizationModule.PackCode, EstonianSetup.Version - 1, EstonianLocalizationModule.PackCode, steps);
    }

    private sealed class Supplier(OlderEstonianPackForHost owner) : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        private static readonly SetupPack Pack = Build();

        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
            owner.Active && request.PackCode == Pack.Code ? Pack : previous;
    }
}
