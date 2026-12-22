using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/sales-invoice-drafts.md over REST and MCP on the real host with identity and the PostgreSQL kernel (#350):
/// DR18, DR35, DR40, DR52–DR54. Needs Docker (Testcontainers, own database per test).
/// </summary>
public sealed class InvoiceDraftHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Save = "sales.save-invoice-draft";

    private const string Discard = "sales.discard-invoice-draft";

    private const string Post = "sales.post-invoice";

    private static readonly Guid CustomerId = new("00000000-0000-4000-8000-0000003500c1");

    private static string RecordPath(Guid draft) => "/records/sales-invoice-draft/" + draft.ToString("D");

    private static JsonObject Line(string description, decimal? quantity, decimal unitPrice)
    {
        var line = new JsonObject { ["description"] = description, ["unitPrice"] = unitPrice, ["productGroup"] = "SERVICES", ["taxCategory"] = "STANDARD" };
        if (quantity is { } q)
        {
            line["quantity"] = q;
        }

        return line;
    }

    /// <summary>Content X: 3 × 100.00 and 1 × 50.00, net 350.00.</summary>
    private static JsonObject Content(Guid commandId, decimal first = 3m) => new()
    {
        ["commandId"] = commandId,
        ["customerId"] = CustomerId,
        ["lines"] = new JsonArray(Line("Consulting", first, 100m), Line("Travel", 1m, 50m)),
    };

    private static JsonObject OfDraft(JsonObject body, Guid draft, long version)
    {
        body["draftId"] = draft;
        body["draftVersion"] = version;
        return body;
    }

    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            await GivenAsync(KernelOf(host), Demo, Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(KernelOf(host), Demo, Customer(CustomerId, "Test Customer One", "10000001"));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(IdentityTestHost host, string token, string command, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + command) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<TypedError> RefusedAsync(IdentityTestHost host, string token, string command, JsonObject body, HttpStatusCode status)
    {
        using var response = await SendAsync(host, token, command, body);
        return await ErrorAsync(response, status);
    }

    private static async Task<string> AccountantAsync(IdentityTestHost host, string scopes = AccountantScopes) => (await host.SignInWebAsync(DevTenant.Accountant, scopes)).RequireAccessToken();

    [Fact]
    public async Task DR52_DR30_a_draft_is_saved_read_listed_and_posted_over_rest()
    {
        // [SCENARIO] DR52, DR30, DR50 and DR40 through the REST contract.
        await using var host = await StartAsync();
        var token = await AccountantAsync(host);
        var draft = Guid.NewGuid();

        await PostCommandAsync(host, token, Save, Content(draft), DemoId);

        var record = Obj(await OkAsync(host, RecordPath(draft), token, DemoId));
        var values = Obj(record["values"]);
        Assert.Equal((1L, "draft"), (record["version"]!.GetValue<long>(), Str(values["status"])));
        Assert.Equal("Test Customer One", Str(Obj(values["customer"])["label"]));
        Assert.Equal([300m, 50m], Arr(values["lines"]).Select(l => Obj(l)["amount"]!.GetValue<decimal>()));
        Assert.Equal((350m, "EUR"), (values["net"]!.GetValue<decimal>(), Str(values["netCurrency"])));
        Assert.Null(values["currency"]);
        Assert.DoesNotContain(values, v => v.Key.Contains("tax", StringComparison.OrdinalIgnoreCase) || v.Key.Contains("vat", StringComparison.OrdinalIgnoreCase) || v.Key == "total");
        Assert.Equal([draft.ToString("D")], Column(await OkAsync(host, "/queries/sales.invoice-draft-list", token, DemoId), "id"));

        var body = OfDraft(Content(Guid.NewGuid()), draft, 1);
        body["postingDate"] = "2026-11-05";
        var posted = await PostCommandAsync(host, token, Post, body, DemoId);
        var again = await PostCommandAsync(host, token, Post, body, DemoId);

        Assert.Equal("SI-1", Assert.Single(Assert.Single(posted.Steps).Numbers).Value);
        Assert.Equal("SI-1", Assert.Single(Assert.Single(again.Steps).Numbers).Value);
        Assert.Single(await KernelOf(host).ReadJournalAsync(Ct));
        var closed = Obj(Obj(await OkAsync(host, RecordPath(draft), token, DemoId))["values"]);
        Assert.Equal("posted", Str(closed["status"]));
        Assert.Contains("SI-1", closed["invoiceNo"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(Arr(await OkAsync(host, "/queries/sales.invoice-draft-list", token, DemoId)));
    }

    [Fact]
    public async Task DR18_a_draft_takes_no_person_text_and_no_saving_date()
    {
        // [SCENARIO] DR18.
        await using var host = await StartAsync();
        var token = await AccountantAsync(host);

        var personText = Content(Guid.NewGuid());
        Obj(Arr(personText["lines"])[0])["personText"] = new JsonObject { ["subjectKind"] = "customer", ["subjectId"] = CustomerId, ["text"] = "Hours" };
        var on = Content(Guid.NewGuid());
        on["on"] = "2026-12-01";

        foreach (var body in new[] { personText, on })
        {
            Assert.Equal(ContractErrorCodes.InvalidPayload, (await RefusedAsync(host, token, Save, body, HttpStatusCode.BadRequest)).Code);
        }

        Assert.Empty(Arr(await OkAsync(host, "/queries/sales.invoice-draft-list", token, DemoId)));
    }

    [Fact]
    public async Task DR35_an_unfinished_draft_is_saved_but_not_posted()
    {
        // [SCENARIO] DR35.
        await using var host = await StartAsync();
        var token = await AccountantAsync(host);
        var draft = Guid.NewGuid();
        JsonObject Unfinished(Guid id) => new() { ["commandId"] = id, ["customerId"] = CustomerId, ["lines"] = new JsonArray(Line("Consulting", null, 100m)) };
        await PostCommandAsync(host, token, Save, Unfinished(draft), DemoId);

        var body = OfDraft(Unfinished(Guid.NewGuid()), draft, 1);
        body["postingDate"] = "2026-11-05";
        var error = await RefusedAsync(host, token, Post, body, HttpStatusCode.BadRequest);

        Assert.Equal((ContractErrorCodes.InvalidPayload, "lines[0].quantity"), (error.Code, error.Field));
        var record = Obj(await OkAsync(host, RecordPath(draft), token, DemoId));
        Assert.Equal((1L, "draft"), (record["version"]!.GetValue<long>(), Str(Obj(record["values"])["status"])));
    }

    [Fact]
    public async Task DR53_a_person_with_the_scope_works_on_anothers_draft_and_one_without_it_is_refused()
    {
        // [SCENARIO] DR53: drafts are shared; the scope is sales.post. The admin saves one, the accountant discards it.
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var ann = await AccountantAsync(host);
        var bob = await AccountantAsync(host, "openid customer.write");
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await PostCommandAsync(host, admin, Save, Content(first), DemoId);
        await PostCommandAsync(host, admin, Save, Content(second), DemoId);

        await PostCommandAsync(host, ann, Save, Content(Guid.NewGuid()), DemoId);
        await PostCommandAsync(host, ann, Discard, OfDraft(new JsonObject { ["commandId"] = Guid.NewGuid() }, first, 1), DemoId);

        foreach (var (command, body) in new[] { (Save, Content(Guid.NewGuid())), (Discard, OfDraft(new JsonObject { ["commandId"] = Guid.NewGuid() }, second, 1)) })
        {
            var error = await RefusedAsync(host, bob, command, body, HttpStatusCode.Forbidden);
            Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
            Assert.Contains("sales.post", JsonSerializer.Serialize(error, ContractJson.Options), StringComparison.Ordinal);
        }

        var open = Column(await OkAsync(host, "/queries/sales.invoice-draft-list", ann, DemoId), "id");
        Assert.Equal(2, open.Length);
        Assert.Contains(second.ToString("D"), open);
        Assert.DoesNotContain(first.ToString("D"), open);
    }

    [Fact]
    public async Task DR53a_a_permission_to_post_invoices_does_not_grant_drafts()
    {
        // [SCENARIO] DR53a: permission sets name commands, so a narrow set does not grow on an upgrade.
        await using var host = await StartAsync();
        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<PermissionSetRecord> sets = db.PermissionSets;
            var bookkeeping = await sets.SingleAsync(p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", Ct);
            bookkeeping.Commands = [Post];
        });
        var cat = await AccountantAsync(host, "openid sales.post");

        var invoice = Content(Guid.NewGuid());
        invoice["postingDate"] = "2026-11-05";
        await PostCommandAsync(host, cat, Post, invoice, DemoId);

        Assert.Equal(AccessErrorCodes.NotPermitted, (await RefusedAsync(host, cat, Save, Content(Guid.NewGuid()), HttpStatusCode.Forbidden)).Code);
        var mine = Arr(Obj(await OkAsync(host, ReadPaths.MyCommands, cat, DemoId))["commands"]).Select(Str).ToArray();
        Assert.Contains(Post, mine);
        Assert.DoesNotContain(Save, mine);
        Assert.DoesNotContain(Discard, mine);
    }

    [Fact]
    public async Task DR54_an_agent_reads_saves_and_changes_drafts_over_mcp_and_nothing_it_reads_is_redacted()
    {
        // [SCENARIO] DR54.
        await using var host = await StartAsync();
        var person = await AccountantAsync(host);
        var draft = Guid.NewGuid();
        var body = Content(draft);
        body["reference"] = "PO 7";
        await PostCommandAsync(host, person, Save, body, DemoId);
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, agent, DemoId);

        var read = await CallAsync(mcp, "get_record", new JsonObject { ["entity"] = "sales-invoice-draft", ["id"] = draft.ToString("D") });

        Assert.False(read.IsError == true, McpAgentSession.Text(read));
        var record = Structured(read);
        Assert.Null(record["redacted"]);
        var values = Obj(record["values"]);
        Assert.Equal(("Test Customer One", "PO 7"), (Str(Obj(values["customer"])["label"]), Str(values["reference"])));
        Assert.Equal(["Consulting", "Travel"], Arr(values["lines"]).Select(l => Str(Obj(l)["description"])));
        Assert.Equal(1L, record["version"]!.GetValue<long>());

        // A new one needs a reason (an agent), then a change of it.
        var own = Guid.NewGuid();
        var saved = await CallAsync(mcp, "sales_save_invoice_draft", Because(Content(own)));
        Assert.False(saved.IsError == true, McpAgentSession.Text(saved));
        var changed = await CallAsync(mcp, "sales_save_invoice_draft", Because(OfDraft(Content(Guid.NewGuid(), 4m), own, 1)));
        Assert.False(changed.IsError == true, McpAgentSession.Text(changed));

        var state = await KernelOf(host).StateAsync<SalesInvoiceDraftState>(SalesStreams.InvoiceDraft(new CompanyId(Demo), own), Ct);
        Assert.Equal((450.00m, SalesInvoiceDraftStatus.Draft), (state!.Content.Net, state.Status));
        var audit = Assert.Single(await KernelOf(host).FindAuditAsync(new TenantId(DevTenant.TenantId), [own], Ct));
        Assert.Equal(new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), audit.Actor);
        Assert.Equal(new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person), audit.OnBehalfOf);
        Assert.Equal(Reason, audit.Provenance?.Reason);
    }
}
