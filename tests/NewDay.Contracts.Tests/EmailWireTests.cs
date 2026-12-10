using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;
using NewDay.Modules.Finance;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/email.md E34 and E31 on the wire: <c>GET /queue</c> lists the items of every registered
/// <see cref="IQueueSource"/> for the caller's company, newest first, and <c>GET /queries/email.list</c> shows a
/// document's messages. The shipped modules on the real host under TestServer with the in-memory kernel and the
/// development caller. No Docker.
/// </summary>
public sealed class EmailWireTests
{
    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000000c1");

    private static readonly DateTimeOffset At10 = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    private const string Bounce550 = "550 5.1.0 Requested action not taken: mailbox unavailable";

    /// <summary>A queue source with one fixed item in the development company and none elsewhere.</summary>
    private sealed class FixedSource : IQueueSource
    {
        public static readonly QueueItemResponse Item = new("other:1", "Approve the payment run", "payments.approve-run", new QueueActor("agent", "Payments agent"), At10.AddHours(-1), "waiting");

        public Task<IReadOnlyList<QueueItemResponse>> ItemsAsync(ReadScope scope, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<QueueItemResponse>>(scope.Company == DevelopmentCallerContext.Company ? [Item] : []);
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly CommandContext Seed = new(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));

    private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    private static async Task<(WebApplication App, HttpClient Client, InMemoryKernel Kernel, Clock Clock)> StartAsync(bool extraSource)
    {
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var clock = new Clock(At10);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock);
        Given(kernel, Seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        Given(kernel, Seed, CommandPlan.Of(
            new CreateCustomer(Guid.NewGuid(), CustomerC, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", Email: "arved@demo.ee"), // #282: the seller is in the company details
            new PostSalesInvoice(Guid.NewGuid(), CustomerC, new DateOnly(2026, 11, 5), [new SalesLine("Consulting", 3m, 100m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)])));
        var invoiceNo = Assert.Single(kernel.Log, e => e.Event is SalesInvoicePosted).Event is SalesInvoicePosted posted ? posted.No : "";
        Given(kernel, Seed, CommandPlan.Of(new RecordDocumentRendering(
            Guid.NewGuid(),
            DocumentTypes.SalesInvoice,
            invoiceNo,
            new TemplateRef(TemplateSource.System, EstonianDocumentTemplates.SalesInvoiceEt, 1, DocumentLanguages.Et),
            DocumentContract.Version,
            "fake 1.0",
            new string('a', 64),
            100,
            At10,
            new string('b', 64))));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        if (extraSource)
        {
            builder.Services.AddSingleton<IQueueSource>(new FixedSource());
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return (app, app.GetTestClient(), kernel, clock);
    }

    private static async Task<JsonNode> GetOkAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static string InvoiceNo(InMemoryKernel kernel) => ((SalesInvoicePosted)Assert.Single(kernel.Log, e => e.Event is SalesInvoicePosted).Event).No;

    [Fact]
    public async Task E34_the_queue_lists_every_sources_items_newest_first_and_a_bounce_is_one_of_them()
    {
        var (app, client, kernel, clock) = await StartAsync(extraSource: true);
        await using var _ = app;
        using var __ = client;
        var no = InvoiceNo(kernel);
        var messageId = Guid.NewGuid();

        Assert.Equal(["other:1"], Arr(await GetOkAsync(client, "/queue")).Select(i => Str(Obj(i)["id"])).ToArray());

        clock.Now = At10.AddMinutes(1);
        using (var sent = await PostAsync(client, "/commands/email.send", new JsonObject { ["commandId"] = messageId, ["documentType"] = "sales-invoice", ["documentNo"] = no, ["to"] = "nobody@bounce.test" }))
        {
            Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync(Ct));
        }

        clock.Now = At10.AddMinutes(5);
        Given(kernel, Seed with { Actor = DocumentEmailWorker.Actor }, CommandPlan.Of(new RecordEmailDeliveryStatus(Guid.NewGuid(), messageId, EmailDeliveryStatus.HardBounce, Bounce550)));

        var queue = Arr(await GetOkAsync(client, "/queue"));

        Assert.Equal(["email:" + messageId.ToString("D"), "other:1"], queue.Select(i => Str(Obj(i)["id"])).ToArray());
        var item = Obj(queue[0]);
        Assert.Equal($"Email of {no} to nobody@bounce.test bounced", Str(item["title"]));
        Assert.Equal("email.send", Str(item["command"]));
        Assert.Equal(("system", "Email"), (Str(Obj(item["actor"])["kind"]), Str(Obj(item["actor"])["name"])));
        Assert.Equal(At10.AddMinutes(5), DateTimeOffset.Parse(Str(item["createdAt"]), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("waiting", Str(item["status"]));
    }

    [Fact]
    public async Task E56_filtering_by_number_without_type_is_a_400_with_the_typed_error()
    {
        var (app, client, _, _) = await StartAsync(extraSource: false);
        await using var _1 = app;
        using var _2 = client;

        using var response = await client.GetAsync(new Uri("/queries/email.list?documentNo=SI-1", UriKind.Relative), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"Expected 400; got {(int)response.StatusCode}: {text}");
        var error = Obj(Arr(Obj(JsonNode.Parse(text))["errors"])[0]);
        Assert.Equal("email.list-document-type-required", Str(error["code"]));
        Assert.Equal("documentType", Str(error["field"]));
    }

    [Fact]
    public async Task E31_the_email_list_of_a_document_on_the_wire()
    {
        var (app, client, kernel, clock) = await StartAsync(extraSource: false);
        await using var _ = app;
        using var __ = client;
        var no = InvoiceNo(kernel);
        var messageId = Guid.NewGuid();
        clock.Now = At10.AddMinutes(1);
        using (var sent = await PostAsync(client, "/commands/email.send", new JsonObject { ["commandId"] = messageId, ["documentType"] = "sales-invoice", ["documentNo"] = no, ["to"] = " Nobody@Bounce.test " }))
        {
            Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync(Ct));
        }

        clock.Now = At10.AddMinutes(5);
        Given(kernel, Seed with { Actor = DocumentEmailWorker.Actor }, CommandPlan.Of(new RecordEmailDeliveryStatus(Guid.NewGuid(), messageId, EmailDeliveryStatus.HardBounce, Bounce550)));

        var rows = Arr(await GetOkAsync(client, $"/queries/email.list?documentType=sales-invoice&documentNo={Uri.EscapeDataString(no)}"));
        var other = Arr(await GetOkAsync(client, "/queries/email.list?documentType=sales-invoice&documentNo=NOPE-1"));

        var row = Obj(Assert.Single(rows));
        Assert.Equal(messageId.ToString("D"), Str(row["id"]));
        Assert.Equal("nobody@bounce.test", Str(row["to"]));
        Assert.Equal("hard-bounce", Str(row["status"]));
        Assert.Equal(Bounce550, Str(row["detail"]));
        Assert.Equal($"Arve {no} – Demo OÜ", Str(row["subject"]));
        Assert.Empty(other);
    }
}
