using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Review of #68 (new tests): <c>GET /bank/payment-files/{id}</c> on the real host with identity and the PostgreSQL kernel
/// (needs Docker). Who may download is who may run <c>payment-file.create</c> (the same command policy as the statement
/// upload); the file is rendered from its state, the same bytes every time; a cancelled file is 409, an unknown one 404.
/// </summary>
public sealed class BankDownloadTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid setup.admin payment.post vendor.write purchase.post";

    private const string LhvIban = "EE367700771000000001";

    private const string IbanA = "EE382200221020145685";

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000d0e1");

    private sealed record Started(WebApplication App, HttpClient Client, PostgresKernel Kernel) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static CommandContext Person(Guid person) => new(
        new TenantId(DevTenant.TenantId), new CompanyId(Demo), new Actor(person.ToString("D"), ActorKind.Person), Provenance: new Provenance(TestContexts.Reason), SignedInAt: DateTimeOffset.UtcNow);

    private static async Task RunAsync(PostgresKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    internal static IModule[] Modules() => BankModules();

    /// <summary>
    /// Changes the dev tenant's Bookkeeping permission set the product's way, through <c>identity.define-permission-set</c>
    /// (as an admin would), from its current patterns.
    /// </summary>
    internal static async Task RedefineBookkeepingAsync(IKernel kernel, Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        var tenant = new TenantId(DevTenant.TenantId);
        var current = (await Assert.IsAssignableFrom<IStateStore>(kernel).GetStateAsync(tenant, IdentityStreams.PermissionSet("Bookkeeping"), Ct))?.State as PermissionSetState
            ?? throw new InvalidOperationException("The dev seed must define Bookkeeping.");
        var context = new CommandContext(tenant, new CompanyId(Guid.Empty), new Actor("test-admin", ActorKind.System));
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(new DefinePermissionSet(Guid.NewGuid(), "Bookkeeping", change(current.Commands))), Ct);
        Assert.True(result.Succeeded, "Test setup must redefine Bookkeeping; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>The seed and a payment file of PM-1; returns the file id.</summary>
    internal static async Task<Guid> SeedWithFileAsync(PostgresKernel kernel)
    {
        await SeedAsync(kernel);
        var fileId = Guid.NewGuid();
        await RunAsync(kernel, Person(Guid.NewGuid()), new CreatePaymentFile(Guid.NewGuid(), fileId, "LHV", new DateOnly(2026, 11, 20), [new PaymentFileLine("PM-1")]));
        return fileId;
    }

    private static IModule[] BankModules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private async Task<Started> StartAsync()
    {
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}"],
            BankModules());
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());
        await SeedAsync(kernel);
        return new Started(app, app.GetTestClient(), kernel);
    }

    /// <summary>The demo company, bank account LHV, vendor V with account A in effect (#215 way) and PM-1 100.00 on 20 Nov.</summary>
    private static async Task SeedAsync(PostgresKernel kernel)
    {
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            new CreateBankAccount(Guid.NewGuid(), "LHV", "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"),
            new CreateVendor(Guid.NewGuid(), VendorV, "Tarnija AS", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic));

        // Vendor account A in effect the #215 way: one person puts the phone on file, another requests, the first calls
        // back, a third confirms.
        var p = Person(Guid.NewGuid());
        var q = Person(Guid.NewGuid());
        var r = Person(Guid.NewGuid());
        await RunAsync(kernel, p, new SetVendorCallbackPhone(Guid.NewGuid(), VendorV, "+372 5555 0101"));
        await RunAsync(kernel, q, new RequestVendorBankAccountChange(Guid.NewGuid(), VendorV, [new VendorBankAccount(IbanA, "HABAEE2X")]));
        await RunAsync(kernel, p, new RecordVendorBankAccountCallback(Guid.NewGuid(), VendorV, 2, "+37255550101", DateTimeOffset.UtcNow, CallbackOutcome.Confirmed));
        await RunAsync(kernel, r, new ConfirmVendorBankAccountChange(Guid.NewGuid(), VendorV, 2));
        await RunAsync(kernel, p, new RecordMadePayment(Guid.NewGuid(), VendorV, new DateOnly(2026, 11, 20), EstonianAccounts.Bank, 100.00m));
    }

    private static async Task<Guid> FileAsync(Started host)
    {
        var fileId = Guid.NewGuid();
        await RunAsync(host.Kernel, Person(Guid.NewGuid()), new CreatePaymentFile(Guid.NewGuid(), fileId, "LHV", new DateOnly(2026, 11, 20), [new PaymentFileLine("PM-1")]));
        return fileId;
    }

    private static async Task<string> TokenAsync(Started host, string user, string scopes)
    {
        var request = IdentityTestHost.WebRequest(scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, user, consent: null);
        return (await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException("No code: " + outcome))).RequireAccessToken();
    }

    private static async Task<HttpResponseMessage> DownloadAsync(Started host, string token, string fileId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bank/payment-files/" + fileId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task A_person_who_may_make_payment_files_downloads_the_same_pain_001_bytes_every_time()
    {
        await using var host = await StartAsync();
        var fileId = await FileAsync(host);
        var token = await TokenAsync(host, DevTenant.Admin, AdminScopes);

        using var first = await DownloadAsync(host, token, fileId.ToString("D"));
        using var second = await DownloadAsync(host, token, fileId.ToString("D"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("application/xml", first.Content.Headers.ContentType?.MediaType);
        var bytes = await first.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal(bytes, await second.Content.ReadAsByteArrayAsync(Ct));
        XNamespace ns = Pain001Format.Namespace;
        var xml = XDocument.Parse(Encoding.UTF8.GetString(bytes));
        Assert.Equal(fileId.ToString("N"), xml.Descendants(ns + "MsgId").Single().Value);
        Assert.Equal(IbanA, xml.Descendants(ns + "CdtrAcct").Single().Descendants(ns + "IBAN").Single().Value);
    }

    [Fact]
    public async Task A_cancelled_file_is_a_conflict_and_an_unknown_one_is_not_found()
    {
        await using var host = await StartAsync();
        var fileId = await FileAsync(host);
        await RunAsync(host.Kernel, Person(Guid.NewGuid()), new CancelPaymentFile(Guid.NewGuid(), fileId, "wrong date"));
        var token = await TokenAsync(host, DevTenant.Admin, AdminScopes);

        using var cancelled = await DownloadAsync(host, token, fileId.ToString("D"));
        using var unknown = await DownloadAsync(host, token, Guid.NewGuid().ToString("D"));

        Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        Assert.Contains(BankErrors.FileCancelled, await cancelled.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_caller_whose_role_does_not_allow_payment_files_is_refused()
    {
        // A Bookkeeping set that allows payment.* but not payment-file.*: the role decides, not the scope. (The seeded set
        // has payment-file.* since spec slice-4/internal-commands IC10, so the test takes it out first.)
        await using var host = await StartAsync();
        var fileId = await FileAsync(host);
        await RedefineBookkeepingAsync(host.Kernel, patterns => [.. patterns.Where(p => p != "payment-file.*")]);

        var token = await TokenAsync(host, DevTenant.Accountant, "openid payment.post");

        using var response = await DownloadAsync(host, token, fileId.ToString("D"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_token_without_the_payment_scope_is_refused()
    {
        await using var host = await StartAsync();
        var fileId = await FileAsync(host);
        var token = await TokenAsync(host, DevTenant.Admin, "openid setup.admin");

        using var response = await DownloadAsync(host, token, fileId.ToString("D"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}

/// <summary>
/// Review of #68 (new test, implementer): an agent downloads a payment file only when its own command allow-list covers
/// <c>payment-file.create</c>, even when the person it acts for may (needs Docker).
/// </summary>
public sealed class BankDownloadAgentTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid payment.post";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Sets the dev agent's allow-list (agent principals have no command; test setup only) and makes sure the accountant's
    /// Bookkeeping set allows payment files, through <c>identity.define-permission-set</c>.
    /// </summary>
    private static async Task SetAsync(IdentityTestHost host, List<string> agentCommands)
    {
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            (await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct)).Commands = agentCommands;
        });
        var bookkeeping = (await Assert.IsAssignableFrom<IStateStore>(KernelOf(host)).GetStateAsync(new TenantId(DevTenant.TenantId), IdentityStreams.PermissionSet("Bookkeeping"), Ct))?.State as PermissionSetState;
        if (bookkeeping?.Commands.Contains("payment-file.*") != true)
        {
            await BankDownloadTests.RedefineBookkeepingAsync(KernelOf(host), patterns => [.. patterns, "payment-file.*"]);
        }
    }

    private static async Task<HttpResponseMessage> DownloadAsync(IdentityTestHost host, string token, Guid fileId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/bank/payment-files/" + fileId.ToString("D"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task An_agent_outside_its_allow_list_is_refused_and_inside_it_downloads()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules());
        var kernel = KernelOf(host);
        var fileId = await BankDownloadTests.SeedWithFileAsync(kernel);

        // The accountant may now make payment files; the agent acting for them may only record payments.
        await SetAsync(host, ["payment.*"]);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        using var refused = await DownloadAsync(host, token, fileId);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        await SetAsync(host, ["payment.*", "payment-file.*"]);
        var allowed = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        using var downloaded = await DownloadAsync(host, allowed, fileId);
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
    }
}
