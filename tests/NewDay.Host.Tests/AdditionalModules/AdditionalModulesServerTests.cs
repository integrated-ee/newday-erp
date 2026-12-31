using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Host.Tests.ModuleHooks;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;
using CreateCustomer = NewDay.Modules.Sales.CreateCustomer;
using PostSalesInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decisions 35 and 36, on the server that ships, started in
/// Staging on a database of its own with a hoster's module added: ES101, ES102 and a module with commands and lists of its
/// own. Needs Docker.
/// </summary>
public sealed class AdditionalModulesServerTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminPassword = "Test-Only-Admin-Pw-84c5";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ES101_an_invoice_goes_out_through_the_added_channel_and_one_comes_in_from_it()
    {
        // [SCENARIO] ES101. Nothing but the toy module connects a channel: Staging has no local operator.
        // The mailbox is read when the server starts and then every two minutes at least, so D1 waits for the second start.
        var settings = await SettingsAsync();
        var company = new CompanyId(Guid.NewGuid());
        var first = WithPdf();
        await using (var app = await StartedAsync([first], settings))
        {
            await SetUpAndSendAsync(app, company);

            var sent = await UntilAsync(
                async () => await StateAsync<OutboundEInvoiceState>(app, EInvoicingStreams.Outbound(company, EInvoiceDocumentTypes.SalesInvoice, "SI-1")) is { Status: OutboundEInvoiceStatus.Sent } state ? state : null,
                "SI-1 sent");
            var attempt = Assert.Single(sent.Attempts);
            Assert.Equal(
                (ToyMailbox.ChannelCode, ToyJsonFormat.FormatCode, EInvoiceEnvironments.Test, "toy-SI-1"),
                (attempt.Channel, attempt.Format, attempt.Environment, attempt.MessageId));
            var message = Assert.Single(first.Mailbox.Sent);
            Assert.Equal((company, "SI-1", ToyJsonFormat.FormatCode), (message.Account.Company, message.DocumentNo, message.Format));
            var file = new ToyJsonFormat().Parse(message.Content).Invoice;
            Assert.Equal(("SI-1", 124.00m), (file?.Number, file?.Totals.TaxInclusive));
            await app.StopAsync(Ct);
        }

        var d1 = D1();
        var second = WithPdf();
        second.Mailbox.Offer(company, new EInvoiceInboundMessage("toy-in-1", new ToyJsonFormat().Serialize(d1, new EInvoiceSerializeContext("d1", d1.IssueDate)), null));
        await using (var app = await StartedAsync([second], settings))
        {
            var received = await UntilAsync(
                async () => await StateAsync<InboundIndexRow>(app, EInvoicingStreams.InboundByNumber(company, d1.Seller, d1.Number)!.Value) is { InboundId: { } id }
                    ? await StateAsync<InboundEInvoiceState>(app, EInvoicingStreams.Inbound(company, id))
                    : null,
                "D1 received");
            // A test service's message id carries its environment (decision 2).
            Assert.Equal((ToyMailbox.ChannelCode, "test:toy-in-1", ToyJsonFormat.FormatCode), (received.Received.Channel, received.Received.MessageId, received.Received.Format));
            Assert.Equal((d1.Number, d1.Totals.TaxInclusive), (received.Received.Invoice?.Number, received.Received.Invoice?.Totals.TaxInclusive));
        }

        Assert.Empty(second.Mailbox.Sent); // SI-1 went out once
    }

    /// <summary>The toy module on a server without a port, with a PDF renderer that needs no browser.</summary>
    private static ToyChannelModule WithPdf() => new()
    {
        Extra = services =>
        {
            ServeInMemory(services);
            services.AddSingleton<IPdfRenderer>(new FakePdf());
        },
    };

    /// <summary>A company set up for the toy channel; a person posts SI-1 and sends it.</summary>
    private static async Task SetUpAndSendAsync(WebApplication app, CompanyId company)
    {
        var kernel = app.Services.GetRequiredService<IKernel>();
        var customer = Guid.NewGuid();
        await GivenAsync(
            kernel,
            company,
            new CreateCompany(Guid.NewGuid(), company.Value, "Demo", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo", "12345678", "EE123456780", new PostalAddress("Harbour street 1", PostalCode: "10117", City: "Tallinn")),
            new CreateCustomer(Guid.NewGuid(), customer, "Acme", EstonianPostingGroups.Domestic, 14, "10000001", Address: "Harbour street 2", VatTreatment: PartyVatTreatment.Domestic, CountryCode: "EE"),
            new SetUpEInvoicing(Guid.NewGuid(), ToyMailbox.ChannelCode, ToyJsonFormat.FormatCode, AutoSend: false, Receive: true),
            new PostSalesInvoice(Guid.NewGuid(), customer, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));

        await GivenAsync(kernel, company, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"));
    }

    [Fact]
    public async Task ES102_system_modules_lists_the_added_module_last_with_its_own_version()
    {
        // [SCENARIO] ES102, as a person reads it.
        var toy = new ToyChannelModule { Extra = ServeInMemory };
        await using var app = await StartedAsync([toy]);
        using var client = Client(app);
        var token = await SignInAsync(client);

        var modules = Assert.IsType<JsonArray>((await GetAsync(client, "/system/modules", token))["modules"]);

        Assert.Equal([.. Distribution.Modules().Select(m => m.Name), ToyChannelModule.ModuleName], modules.Select(m => m!["code"]!.GetValue<string>()));
        Assert.Equal((ToyChannelModule.Version, "Toy channel"), (modules[^1]!["version"]!.GetValue<string>(), modules[^1]!["title"]!["en"]!.GetValue<string>()));
        Assert.Equal(1, toy.ServiceCalls);
    }

    [Fact]
    public async Task An_added_modules_command_record_and_list_are_served_like_a_shipped_ones()
    {
        // [SCENARIO] Decision 35, "ordinary modules: the same hooks". This module declares no permission, so its
        // command runs on the server's kernel here; the next test runs it over REST.
        var edge = new ToyHostedModule("toy.edge", new HookLog()) { Services = (services, _) => ServeInMemory(services) };
        await using var app = await StartedAsync([new ToyNotesModule(), edge]);
        using var client = Client(app);

        var command = app.Services.GetRequiredService<ContractSet>().FindCommand(ToyNotesModule.WriteCommand);
        Assert.Equal(typeof(WriteToyNote), command?.CommandType);
        var paths = Assert.IsType<JsonObject>((await GetAsync(client, ContractEndpoints.OpenApiPath, token: null))["paths"]);
        Assert.Contains("/commands/" + ToyNotesModule.WriteCommand, paths.Select(p => p.Key));

        var kernel = app.Services.GetRequiredService<IKernel>();
        var company = new CompanyId(DevTenant.DemoCompanyId);
        var write = new WriteToyNote(Guid.NewGuid(), "n1", "First");
        var simulated = await kernel.SimulateAsync(Person(company), CommandPlan.Of(write), Ct);
        Assert.True(simulated.Succeeded && !simulated.Committed, KernelJson.Canonical(simulated.Errors));
        var token = await SignInAsync(client);
        Assert.Empty(await RowsAsync(client, token));

        await GivenAsync(kernel, company, write, new WriteToyNote(Guid.NewGuid(), "n2", "Second"));
        await GivenAsync(kernel, new CompanyId(Guid.NewGuid()), new WriteToyNote(Guid.NewGuid(), "n3", "Another company's"));

        Assert.Equal([("n1", "First"), ("n2", "Second")], await RowsAsync(client, token));
        var record = await GetAsync(client, $"/records/{ToyNotesModule.Entity}/n2", token);
        Assert.Contains("\"Second\"", record.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_added_modules_each_declare_a_permission_and_the_command_runs_over_REST_only_with_its_own()
    {
        // [SCENARIO] docs/system/components/Server.md, "A server with modules of your own". The module of the command comes
        // first: a second one that did not build on the registered catalog would take its permission away.
        const string notes = "toy-notes.write";
        const string other = "toy-other.write";
        await using var app = await StartedAsync(
        [
            new ToyScopedModule(ToyNotesModule.ModuleName, notes, "toy-notes.*", new ToyNotesModule()),
            new ToyScopedModule("toy-other", other, "toy-other.*", extra: ServeInMemory),
        ]);
        using var client = Client(app);

        // Discovery is what a web client asks for, the resource metadata what an MCP client does.
        foreach (var path in new[] { "/.well-known/openid-configuration", IdentityPaths.ProtectedResourceMetadata + "/mcp" })
        {
            var supported = Assert.IsType<JsonArray>((await GetAsync(client, path, token: null))["scopes_supported"]).Select(s => s!.GetValue<string>()).ToArray();
            Assert.Contains(notes, supported);
            Assert.Contains(other, supported);
            Assert.Contains(NewDayScopes.SetupAdmin, supported);
        }

        // The same person without the permission, holding the other module's.
        var without = await SignInAsync(client, $"{ReadSurface.AdminScopes} {other}");
        Assert.Contains(other, without.Scopes);
        Assert.DoesNotContain(notes, without.Scopes);
        foreach (var path in new[] { "/commands/toy-notes.write/simulate", "/commands/toy-notes.write" })
        {
            using var refused = await PostNoteAsync(client, path, without.RequireAccessToken(), Guid.NewGuid());
            var error = await ReadSurface.ErrorAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, notes), (error.Code, error.Rule));
        }

        var with = await SignInAsync(client, $"openid {notes}");
        Assert.Contains(notes, with.Scopes);
        var token = with.RequireAccessToken();
        var command = Guid.NewGuid();
        var simulated = await ResultAsync(await PostNoteAsync(client, "/commands/toy-notes.write/simulate", token, command));
        Assert.True(simulated.Succeeded && !simulated.Committed);
        Assert.Equal("toy-notes.written", Assert.Single(Assert.Single(simulated.Steps).Events).Type);
        Assert.Empty(await RowsAsync(client, token)); // the refused ones wrote nothing either

        var executed = await ResultAsync(await PostNoteAsync(client, "/commands/toy-notes.write", token, command));
        Assert.True(executed.Succeeded && executed.Committed);
        Assert.Equal([("n1", "First")], await RowsAsync(client, token));
    }

    private static async Task<HttpResponseMessage> PostNoteAsync(HttpClient client, string path, string token, Guid commandId)
    {
        var body = ReadSurface.Because(new JsonObject { ["commandId"] = commandId, ["noteId"] = "n1", ["text"] = "First" });
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, ReadSurface.DemoId);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<CommandResult> ResultAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"The command must be allowed; got {(int)response.StatusCode}: {text}");
            return JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        }
    }

    [Fact]
    public async Task RunAsync_runs_the_server_with_the_additional_modules_until_it_is_stopped()
    {
        // [SCENARIO] Decision 36: a hoster's own program is one line. The module's worker sees the server started, stops it,
        // and only then does the program end.
        var started = new Started();
        var toy = new ToyChannelModule
        {
            Extra = services =>
            {
                ServeInMemory(services);
                services.AddSingleton(started);
                services.AddHostedService<StopsWhenStarted>();
            },
        };

        var run = ServerApp.RunAsync(await SettingsAsync(), [toy]);
        await run.WaitAsync(TimeSpan.FromMinutes(3), Ct);

        Assert.Equal([.. Distribution.Modules().Select(m => m.Name), ToyChannelModule.ModuleName], started.Modules);
        Assert.Equal(1, toy.ServiceCalls);
    }

    // ---- The server ------------------------------------------------------------------------------------------------------

    private async Task<string[]> SettingsAsync() => Staging(
        await postgres.CreateDatabaseAsync(),
        ToyKey,
        "--Identity:DevPasswordSignIn=true",
        $"--Secrets:identity-dev-password-admin={AdminPassword}",
        $"--{EInvoicingServer.SubscriberIntervalKey}=00:00:00.200",
        "--Documents:PollInterval=00:00:00.200",
        $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-additional-modules-" + Guid.NewGuid().ToString("N"))}");

    private async Task<WebApplication> StartedAsync(IReadOnlyList<IModule> additional, string[]? settings = null)
    {
        var app = ServerApp.Build(settings ?? await SettingsAsync(), additional: additional);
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

    private static HttpClient Client(WebApplication app)
    {
        var client = app.GetTestClient();
        client.BaseAddress = ConfiguredHost.Https;
        return client;
    }

    private static async Task<string> SignInAsync(HttpClient client) => (await SignInAsync(client, ReadSurface.AdminScopes)).RequireAccessToken();

    private static async Task<TokenResult> SignInAsync(HttpClient client, string scopes)
    {
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await PasswordFlow.AuthorizeAsync(new TestBrowser(client), request, DevTenant.Admin, AdminPassword);
        Assert.True(outcome.Code is not null, $"Test setup: {DevTenant.Admin} must sign in; got {outcome}");
        return await OAuthFlow.RedeemCodeAsync(client, request, outcome.Code);
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, ReadSurface.DemoId);
        }

        using var response = await client.SendAsync(request, Ct);
        return await ReadSurface.OkBodyAsync(response, path);
    }

    private static async Task<(string Id, string Text)[]> RowsAsync(HttpClient client, string token) =>
        [.. Assert.IsType<JsonArray>(await GetAsync(client, "/queries/" + ToyNotesModule.ListQuery, token)).Select(r => (r!["id"]!.GetValue<string>(), r["text"]!.GetValue<string>()))];

    private static CommandContext Person(CompanyId company) =>
        new(Tenant, company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance(TestContexts.Reason), SignedInAt: DateTimeOffset.UtcNow);

    private static async Task GivenAsync(IKernel kernel, CompanyId company, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var given = await kernel.ExecuteAsync(Person(company), CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(given.Errors)}");
        }
    }

    private static async Task<TState?> StateAsync<TState>(WebApplication app, StreamId stream)
        where TState : class =>
        (await Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>()).GetStateAsync(Tenant, stream, Ct))?.State as TState;

    private static async Task<T> UntilAsync<T>(Func<Task<T?>> read, string what)
        where T : class
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(90);
        while (true)
        {
            if (await read() is { } found)
            {
                return found;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"Not in time: {what}.");
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }

    /// <summary>D1: a vendor's invoice A-1001 to the company, 2 × 150.00 and VAT of 24 %.</summary>
    private static EInvoice D1() => new(
        EInvoiceKind.Invoice,
        "A-1001",
        new DateOnly(2026, 11, 3),
        new DateOnly(2026, 11, 17),
        null,
        "EUR",
        null,
        null,
        "1234561",
        null,
        new EInvoiceParty("Paper Mill", "10000002", null, new EInvoiceAddress("Harbour street 3", null, null, "EE"), null),
        new EInvoiceParty("Demo", "12345678", "EE123456780", new EInvoiceAddress("Harbour street 1", null, null, "EE"), null),
        [],
        [new EInvoiceLine("1", "Paper", 2m, "C62", 150.00m, 300.00m, new EInvoiceVatCategory("S", 24m))],
        [new EInvoiceVatBreakdown("S", 24m, 300.00m, 72.00m, null, null)],
        new EInvoiceTotals(300.00m, 0m, 0m, 300.00m, 72.00m, null, 372.00m, 0m, 0m, 372.00m),
        []);

    private sealed class FakePdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
    }

    private sealed class Started
    {
        public string[] Modules { get; set; } = [];
    }

    private sealed class StopsWhenStarted(Started started, ModuleCatalog catalog, IHostApplicationLifetime lifetime) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken)
        {
            lifetime.ApplicationStarted.Register(() =>
            {
                started.Modules = [.. catalog.Modules];
                lifetime.StopApplication();
            });
            return Task.CompletedTask;
        }
    }
}
