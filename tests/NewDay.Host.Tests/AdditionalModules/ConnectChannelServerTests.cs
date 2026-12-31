using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 24 on the server that ships, with a hoster's channel that needs an
/// agreement: ES50, ES51 and ES91 over REST, and ES57 over a restart. Needs Docker.
/// </summary>
public sealed class ConnectChannelServerTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminPassword = "Test-Only-Admin-Pw-84d1";

    private static readonly CompanyId Company = new(DevTenant.DemoCompanyId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ES51_a_person_connects_over_REST_the_worker_asks_the_operator_and_the_query_shows_it()
    {
        // [SCENARIO] ES50, ES51 and ES91; then ES57: after a restart the operator is not asked again.
        var settings = await SettingsAsync();
        var first = new AgreementModule();
        await using (var app = await StartedAsync(first, settings))
        {
            await SetUpAsync(app.Services.GetRequiredService<IKernel>());
            using var client = Client(app);
            var token = await SignInAsync(client);
            var body = ReadSurface.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["sendOnly"] = true });

            Assert.Equal(HttpStatusCode.OK, await PostAsync(client, "/commands/e-invoice.connect-channel/simulate", token, body));
            Assert.Null((await StatusAsync(client, token))["connection"]?["pending"]);
            Assert.Equal(HttpStatusCode.OK, await PostAsync(client, "/commands/e-invoice.connect-channel", token, body));

            var row = await ConnectedAsync(client, token);
            Assert.Equal((EstonianOperator.ChannelCode, EInvoiceEnvironments.Test), ((string?)row["channel"], (string?)row["environment"]));
            Assert.Equal((true, "Confirm it at the register"), ((bool?)row["connection"]!["sendOnly"], (string?)row["connection"]!["detail"]));
            Assert.Equal((Company, "12345678", true), Assert.Single(first.Channel.Connects));
            await app.StopAsync(Ct);
        }

        var second = new AgreementModule();
        await using (var app = await StartedAsync(second, settings))
        {
            using var client = Client(app);
            await ConnectedAsync(client, await SignInAsync(client));
            await Task.Delay(TimeSpan.FromSeconds(2), Ct); // ten times the subscriber's interval
            Assert.Empty(second.Channel.Connects);
        }
    }

    private async Task<string[]> SettingsAsync() => Staging(
        await postgres.CreateDatabaseAsync(),
        "--Identity:DevPasswordSignIn=true",
        $"--Secrets:identity-dev-password-admin={AdminPassword}",
        $"--{EInvoicingServer.SubscriberIntervalKey}=00:00:00.200",
        $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-connect-channel-" + Guid.NewGuid().ToString("N"))}");

    private static async Task<WebApplication> StartedAsync(AgreementModule module, string[] settings)
    {
        var app = ServerApp.Build(settings, additional: [module]);
        try
        {
            await app.StartAsync(Ct);
            return app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static async Task SetUpAsync(IKernel kernel)
    {
        Command[] commands =
        [
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new SetUpEInvoicing(Guid.NewGuid(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, AutoSend: false, Receive: false),
        ];
        foreach (var command in commands)
        {
            var person = new CommandContext(new TenantId(DevTenant.TenantId), Company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(TestContexts.Reason), SignedInAt: DateTimeOffset.UtcNow);
            var given = await kernel.ExecuteAsync(person, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }
    }

    private static HttpClient Client(WebApplication app)
    {
        var client = app.GetTestClient();
        client.BaseAddress = ConfiguredHost.Https;
        return client;
    }

    private static async Task<string> SignInAsync(HttpClient client)
    {
        var request = IdentityTestHost.WebRequest(ReadSurface.AdminScopes);
        var outcome = await PasswordFlow.AuthorizeAsync(new TestBrowser(client), request, DevTenant.Admin, AdminPassword);
        Assert.True(outcome.Code is not null, $"Test setup: {DevTenant.Admin} must sign in; got {outcome}");
        return (await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code)).RequireAccessToken();
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string token)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, ReadSurface.DemoId);
        return request;
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string path, string token, JsonObject body)
    {
        using var request = Request(HttpMethod.Post, path, token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, Ct);
        return response.StatusCode;
    }

    private static async Task<JsonObject> StatusAsync(HttpClient client, string token)
    {
        using var request = Request(HttpMethod.Get, "/queries/e-invoice.channel-status", token);
        using var response = await client.SendAsync(request, Ct);
        var rows = Assert.IsType<JsonArray>(await ReadSurface.OkBodyAsync(response, "/queries/e-invoice.channel-status"));
        return Assert.IsType<JsonObject>(Assert.Single(rows));
    }

    private static async Task<JsonObject> ConnectedAsync(HttpClient client, string token)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            var row = await StatusAsync(client, token);
            if ((bool?)row["connection"]?["connected"] == true)
            {
                return row;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"Not connected in time: {row.ToJsonString()}");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }

    /// <summary>A hoster's module: a channel in the environment <c>test</c> whose operator needs an agreement. It talks to nobody.</summary>
    private sealed class AgreementModule : IHostedModule, IEInvoiceProviderSource
    {
        public string Name => "toy.agreement";

        public AgreementChannel Channel { get; } = new();

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
            [new(EstonianOperator.ChannelCode, [EArveFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Test, Onboards = true }];

        public void AddServices(IServiceCollection services, HostedModuleContext context)
        {
            ServeInMemory(services);
            services.AddSingleton<IEInvoiceChannel>(Channel);
        }

        public void MapRoutes(IEndpointRouteBuilder routes)
        {
        }
    }

    private sealed class AgreementChannel : IEInvoiceChannel, IEInvoiceOnboarding
    {
        private readonly ToyOperatorChannel _inner = new(EInvoiceEnvironments.Test);
        private readonly ConcurrentQueue<(CompanyId Company, string? RegistrationNumber, bool SendOnly)> _connects = new();

        public string Code => _inner.Code;

        public string Environment => _inner.Environment;

        public IReadOnlyList<(CompanyId Company, string? RegistrationNumber, bool SendOnly)> Connects => [.. _connects];

        public Task<EInvoiceConnectionResult> ConnectAsync(EInvoiceChannelAccount account, bool sendOnly, CancellationToken cancellationToken = default)
        {
            _connects.Enqueue((account.Company, account.RegistrationNumber, sendOnly));
            return Task.FromResult(new EInvoiceConnectionResult(true, "Confirm it at the register", null));
        }

        public Task<EInvoiceConnectionResult> DisconnectAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
            Task.FromResult(new EInvoiceConnectionResult(true, null, null));

        public string? DocumentId(EInvoiceDocumentIdRequest request) => _inner.DocumentId(request);

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => _inner.SendAsync(message, cancellationToken);

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) => _inner.GetStatusAsync(account, messageId, cancellationToken);

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => _inner.IsReceiverAsync(account, buyer, cancellationToken);

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) => _inner.FetchAsync(account, cancellationToken);
    }
}
