using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #407 on the shipped contracts, no Docker: nobody guesses a record's name. The record read already returns the
/// record's <c>stream</c> (no new <c>recordKey</c>); a person over REST (<c>GET /records/{entity}/{id}</c>) and an agent
/// over MCP (<c>get_record</c>) take it from there into <c>attachment.add</c>, which accepts it, while the guessed
/// <c>purchase.invoice/...</c> is refused <c>attachment.record-not-found</c> (field <c>record</c>, rule
/// <c>attachable-record</c>) on both surfaces. The <c>record</c> hint says where the value comes from and teaches no
/// category that takes no attachments; the new refusal has its text in English and Estonian.
/// </summary>
public sealed partial class AttachmentRecordContractTests
{
    private const string RecordNotFound = "attachment.record-not-found";

    private const string AttachableRecord = "attachable-record";

    private static readonly Actor Person = new("person-407", ActorKind.Person);

    private static readonly Actor Agent = new("agent-407", ActorKind.Agent);

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-0000004070f1");

    private static readonly Lazy<(ModuleCatalog Catalog, ContractSet Contracts)> Shipped = new(() =>
    {
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules().ToArray());
        return (catalog, ContractSet.Generate(catalog));
    });

    private static CancellationToken Ct => ToyHost.Ct;

    private static TenantId Tenant => DevelopmentCallerContext.Tenant;

    private static CompanyId Company => DevelopmentCallerContext.Company;

    /// <summary>A stream category followed by '/' in running text, e.g. <c>purchasing.invoice/</c>.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9.-])([a-z][a-z0-9-]*(?:\.[a-z0-9-]+)+)/", RegexOptions.CultureInvariant)]
    private static partial Regex CategoryExample();

    private sealed record World(InMemoryKernel Kernel, WebApplication App, HttpClient Client) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static void Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
    }

    /// <summary>
    /// Every shipped module on the in-memory kernel: the demo company, vendor V and its invoice A-1001 posted as PI-1. A
    /// person on REST, an agent for that person on MCP.
    /// </summary>
    private static async Task<World> StartAsync()
    {
        var kernel = new InMemoryKernel(global::NewDay.Server.Distribution.Modules().ToArray());
        var system = new CommandContext(Tenant, Company, new Actor("seed", ActorKind.System));
        var demo = kernel.Execute(system, EstonianDemoCompany.Plan(Company.Value, 2026));
        Assert.True(demo.Committed, KernelJson.Canonical(demo.Errors));
        Run(kernel, system, new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic));
        Run(kernel, system, new PostPurchaseInvoice(
            Guid.NewGuid(),
            VendorV,
            "A-1001",
            new DateOnly(2026, 11, 3),
            new DateOnly(2026, 11, 5),
            [new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]));
        Assert.NotNull(kernel.State<PurchaseInvoiceState>(PurchaseStreams.Invoice(Company, "PI-1")));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], global::NewDay.Server.Distribution.Modules().ToArray());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(surface => surface == ApiSurface.Mcp
            ? new Caller(new CommandContext(Tenant, Company, Agent, OnBehalfOf: Person), FakeCallerContext.Scopes(), Person.Id)
            : new Caller(new CommandContext(Tenant, Company, Person), FakeCallerContext.Scopes())));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return new World(kernel, app, app.GetTestClient());
    }

    private static JsonObject AddBody(string record) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["record"] = record,
        ["sha256"] = Convert.ToHexStringLower([.. Guid.NewGuid().ToByteArray(), .. Guid.NewGuid().ToByteArray()]),
        ["length"] = 48_211,
        ["fileName"] = "PI-1 arve.pdf",
        ["mediaType"] = "application/pdf",
        ["source"] = "upload",
    };

    private static string Guessed => $"purchase.invoice/{Company.Value:D}:PI-1";

    private static string Expected => PurchaseStreams.Invoice(Company, "PI-1").ToString();

    private static IReadOnlyList<AttachmentInfo> AttachmentsOf(World world, string record) =>
        world.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record))?.Attachments ?? [];

    /// <summary>Every category the text names as an example (<c>category/</c>) takes attachments in the shipped modules.</summary>
    private static void AssertTeachesOnlyAttachableCategories(string text, string what)
    {
        Assert.DoesNotContain("purchase.invoice/", text, StringComparison.Ordinal);
        var attachable = Shipped.Value.Catalog.RecordReads.Where(r => r.Attachments).Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        foreach (var category in CategoryExample().Matches(text).Select(m => m.Groups[1].Value))
        {
            Assert.True(attachable.Contains(category), $"{what} names '{category}/', a category that takes no attachments: {text}");
        }
    }

    // ---- the round trip -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Over_REST_the_record_reads_stream_is_what_attachment_add_takes()
    {
        // [SCENARIO] #407: GET /records/purchase-invoice/PI-1 → stream → POST /commands/attachment.add accepted.
        await using var world = await StartAsync();

        using var read = await world.Client.GetAsync("/records/purchase-invoice/PI-1", Ct);
        var readText = await read.Content.ReadAsStringAsync(Ct);
        Assert.True(read.StatusCode == HttpStatusCode.OK, $"GET /records/purchase-invoice/PI-1: {(int)read.StatusCode} {readText}");
        var stream = Str(Obj(JsonNode.Parse(readText))["stream"]);
        Assert.Equal(Expected, stream);

        using var added = await ToyHost.PostAsync(world.Client, "/commands/attachment.add", AddBody(stream));
        var addedText = await added.Content.ReadAsStringAsync(Ct);
        Assert.True(added.StatusCode == HttpStatusCode.OK, $"attachment.add: {(int)added.StatusCode} {addedText}");
        Assert.True(Bool(Obj(JsonNode.Parse(addedText))["committed"]), addedText);
        Assert.Equal("PI-1 arve.pdf", Assert.Single(AttachmentsOf(world, stream)).FileName);
    }

    [Fact]
    public async Task Over_MCP_the_get_record_stream_is_what_the_attachment_add_tool_takes()
    {
        // [SCENARIO] #407: an agent's get_record → stream → attachment_add accepted.
        await using var world = await StartAsync();
        await using var mcp = await McpTestClient.ConnectAsync(world.App);

        var read = await mcp.CallAsync("get_record", new JsonObject { ["entity"] = "purchase-invoice", ["id"] = "PI-1" });
        Assert.False(read.IsError == true, McpTestClient.Text(read));
        var stream = Str(McpTestClient.Structured(read)["stream"]);
        Assert.Equal(Expected, stream);

        var added = await mcp.CallAsync("attachment_add", Payloads.Because(AddBody(stream), "the vendor's PDF of A-1001"));

        Assert.False(added.IsError == true, McpTestClient.Text(added));
        Assert.True(McpTestClient.Result(added).Committed, McpTestClient.Text(added));
        Assert.Single(AttachmentsOf(world, stream));
    }

    // ---- the guessed category ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Over_REST_the_guessed_category_is_refused_422_with_code_field_and_rule_and_nothing_is_written()
    {
        // [SCENARIO] #407: purchase.invoice/{c}:PI-1 refused attachment.record-not-found, field record, rule attachable-record.
        await using var world = await StartAsync();
        var log = world.Kernel.Log.Count;

        using var response = await ToyHost.PostAsync(world.Client, "/commands/attachment.add", AddBody(Guessed));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var result = await ToyHost.ResultAsync(response);
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors, e => e.Code == RecordNotFound);
        Assert.Equal(("record", AttachableRecord), (error.Field, error.Rule));
        Assert.Equal(log, world.Kernel.Log.Count);
        Assert.Empty(AttachmentsOf(world, Guessed));
        Assert.Empty(AttachmentsOf(world, Expected));
    }

    [Fact]
    public async Task Over_MCP_the_guessed_category_is_an_error_result_with_code_field_and_rule_also_when_simulated()
    {
        // [SCENARIO] #407: the agent's tool call and its simulation are refused the same; nothing is written.
        await using var world = await StartAsync();
        await using var mcp = await McpTestClient.ConnectAsync(world.App);
        var log = world.Kernel.Log.Count;
        var body = AddBody(Guessed);

        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, Payloads.Because(Payloads.Plan(Payloads.Step("attachment.add", body.DeepClone().AsObject())), "the vendor's PDF of A-1001"));
        var executed = await mcp.CallAsync("attachment_add", Payloads.Because(body, "the vendor's PDF of A-1001"));

        foreach (var (result, what) in new[] { (executed, "attachment_add"), (simulated, "simulate") })
        {
            Assert.True(result.IsError == true, $"{what} must be an error result; got {McpTestClient.Text(result)}");
            var errors = Arr(McpTestClient.Structured(result)["errors"]).Select(Obj).ToArray();
            var error = errors.FirstOrDefault(e => (string?)e["code"] == RecordNotFound);
            Assert.True(error is not null, $"{what} must refuse {RecordNotFound}; got {McpTestClient.Text(result)}");
            Assert.Equal(("record", AttachableRecord), ((string?)error["field"], (string?)error["rule"]));
        }

        Assert.Equal(log, world.Kernel.Log.Count);
    }

    // ---- what the contract teaches ---------------------------------------------------------------------------------------

    [Fact]
    public void The_record_field_of_attachment_add_says_it_is_the_record_reads_stream()
    {
        // [SCENARIO] #407: no new recordKey; the record hint says the value is the record read's stream.
        var contract = Shipped.Value.Contracts.FindCommand("attachment.add");
        Assert.NotNull(contract);
        var record = Obj(Obj(contract.ToolInputSchema()["properties"])["record"]);

        Assert.True(record.ContainsKey("description"), $"attachment.add's record field must have a hint; got {record.ToJsonString()}");
        var hint = Str(record["description"]);
        Assert.Contains("stream", hint, StringComparison.Ordinal);
        AssertTeachesOnlyAttachableCategories(hint, "attachment.add's record hint");
    }

    [Fact]
    public void The_refusal_attachment_record_not_found_has_its_text_in_english_and_estonian()
    {
        // [SCENARIO] #407: "labels and errors exist in Estonian and English" for the new code.
        var errors = Obj(Obj(Shipped.Value.Contracts.ToUiMetadata()["messages"])["errors"]);

        Assert.True(errors.ContainsKey(RecordNotFound), $"{RecordNotFound} must be in the generated messages.");
        var message = Obj(Obj(errors[RecordNotFound])["message"]);
        foreach (var language in new[] { "en", "et" })
        {
            var text = Str(message[language]);
            Assert.False(string.IsNullOrWhiteSpace(text), $"{RecordNotFound} needs a text in {language}.");
            AssertTeachesOnlyAttachableCategories(text, $"The {language} text of {RecordNotFound}");
        }
    }
}
