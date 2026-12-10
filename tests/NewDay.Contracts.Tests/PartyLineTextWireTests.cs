using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// ADR 0024 (amends ADR 0009 item 4) on the wire: the ledger stores the receivable line's text as the document number
/// only and names the customer by party reference; every surface that shows journal lines to people shows the text
/// followed by the customer's name, read at read time: a command result (simulate and execute, a single command and a
/// plan, a retry's stored result), an explanation and the account's journal lines. The other lines keep their stored
/// texts. After an erasure the name reads as the placeholder; a failing line explainer never fails a command result.
/// The shipped modules on the real host under TestServer with the in-memory kernel, the Estonian pack and customer C
/// "Põhja Puit OÜ". No Docker.
/// </summary>
public sealed class PartyLineTextWireTests
{
    private const string CustomerName = "Põhja Puit OÜ";

    private const string PrivateName = "Mari Maasikas";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000000c1");

    private static readonly Guid PrivateCustomer = new("00000000-0000-4000-8000-0000000000c2");

    private static readonly string[] Shown = ["SI-1 " + CustomerName, "SI-1 Teenused", "SI-1 Standardmäär 24%"];

    [Fact]
    public async Task Simulate_and_execute_show_the_receivable_line_with_the_customers_name_after_the_number()
    {
        await using var books = await Books.StartAsync();

        var simulated = await books.CommandAsync("sales.post-invoice", V1(), simulate: true);
        var simulatedPlan = await books.PostOkAsync("/simulate", Payloads.Plan(Payloads.Step("sales.post-invoice", V1())));
        var executed = await books.CommandAsync("sales.post-invoice", V1(), simulate: false);

        Assert.Equal(Shown, Texts(simulated));
        Assert.Equal(Shown, Texts(simulatedPlan));
        Assert.Equal(Shown, Texts(executed));
    }

    [Fact]
    public async Task Explain_and_the_accounts_journal_lines_show_the_customers_name_and_the_ledger_keeps_the_number_only()
    {
        await using var books = await Books.StartAsync();
        await books.CommandAsync("sales.post-invoice", V1(), simulate: false);

        var explained = Arr((await books.ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" }))["entries"])
            .Select(Obj).SelectMany(e => Arr(e["lines"]).Select(Obj)).ToArray();
        var accountLines = Arr(await books.GetAsync($"/queries/{FinanceReadNames.AccountJournalLines}?account=1200")).Select(Obj).ToArray();

        Assert.Equal(Shown, explained.Select(l => Str(l["description"])));
        Assert.Equal("SI-1 " + CustomerName, Str(Assert.Single(accountLines, l => Str(l["documentNo"]) == "SI-1")["description"]));
        Assert.Equal("SI-1", Assert.Single(books.Kernel.Journal, p => p.Entry.DocumentNo == "SI-1").Entry.Lines[0].Description);
    }

    [Fact]
    public async Task A_retried_command_returns_its_stored_result_with_the_same_names_and_after_erasure_the_placeholder()
    {
        // A retry's stored result is rebuilt from the log and the name is read again: the same name while the customer
        // exists, the placeholder once the customer is erased, never the plaintext.
        await using var books = await Books.StartAsync(privateCustomer: true);
        var invoice = V1(PrivateCustomer);

        var executed = await books.CommandAsync("sales.post-invoice", invoice.DeepClone().AsObject(), simulate: false);
        var retried = await books.CommandAsync("sales.post-invoice", invoice.DeepClone().AsObject(), simulate: false);

        Assert.Equal(new[] { "SI-1 " + PrivateName, "SI-1 Teenused", "SI-1 Standardmäär 24%" }, Texts(executed));
        Assert.True(retried["duplicate"]?.GetValue<bool>(), "The retry must return the stored result.");
        Assert.Equal(Texts(executed), Texts(retried));

        // Balance zero (a credit memo), then the erasure, by a person signed in just now.
        books.Given(Books.Seed, CommandPlan.Of(new PostSalesCreditMemo(Guid.NewGuid(), "SI-1", new DateOnly(2026, 11, 6))));
        books.Given(
            Books.Seed with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = Books.Now, Provenance = new Provenance(Payloads.Reason) },
            CommandPlan.Of(new ErasePersonalData(Guid.NewGuid(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, PrivateCustomer)])));
        var afterErasure = await books.CommandAsync("sales.post-invoice", invoice.DeepClone().AsObject(), simulate: false);

        Assert.True(afterErasure["duplicate"]?.GetValue<bool>(), "The retry must return the stored result.");
        Assert.Equal(new[] { "SI-1 " + ErasedPersonalData.Placeholder, "SI-1 Teenused", "SI-1 Standardmäär 24%" }, Texts(afterErasure));
        Assert.DoesNotContain(PrivateName, afterErasure.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_line_explainer_never_fails_a_command_result_the_line_shows_its_stored_text()
    {
        // A name is display only: a broken explainer must not turn a committed command (and every retry of it) into an
        // error. The line shows its stored text (the gateway logs the failure); explain still names the explainer.
        await using var books = await Books.StartAsync(faultyExplainer: true);
        var invoice = V1();

        var simulated = await books.CommandAsync("sales.post-invoice", V1(), simulate: true);
        var executed = await books.CommandAsync("sales.post-invoice", invoice.DeepClone().AsObject(), simulate: false);
        var retried = await books.CommandAsync("sales.post-invoice", invoice.DeepClone().AsObject(), simulate: false);

        Assert.Equal("SI-1", Texts(simulated)[0]);
        Assert.Equal("SI-1", Texts(executed)[0]);
        Assert.True(retried["duplicate"]?.GetValue<bool>(), "The retry must return the stored result.");
        Assert.Equal(Texts(executed), Texts(retried));
    }

    /// <summary>Spec V1 on 5 Nov: 3 x 100.00 + 1 x 50.00 at 24%, to customer C or <paramref name="customer"/>.</summary>
    private static JsonObject V1(Guid? customer = null)
    {
        var lines = new JsonArray();
        foreach (var (quantity, price) in new[] { (3, 100.00m), (1, 50.00m) })
        {
            lines.Add(new JsonObject
            {
                ["description"] = "Consulting",
                ["quantity"] = quantity,
                ["unitPrice"] = price,
                ["productGroup"] = EstonianPostingGroups.Services,
                ["taxCategory"] = EstonianTaxCategories.Standard,
            });
        }

        return new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = customer ?? CustomerC, ["postingDate"] = "2026-11-05", ["lines"] = lines };
    }

    /// <summary>The texts of every journal line of every step of a command result, in order.</summary>
    private static string[] Texts(JsonObject result) =>
        [.. Arr(result["steps"]).Select(Obj).SelectMany(s => Arr(s["journalEntries"]).Select(Obj)).SelectMany(e => Arr(e["lines"]).Select(Obj)).Select(l => Str(l["description"]))];

    /// <summary>The shipped modules on the real host with an in-memory kernel: the development company, the Estonian pack, customer C.</summary>
    private sealed class Books : IAsyncDisposable
    {
        /// <summary>The kernel's fixed clock: after the invoices' posting date, within the 2026 financial year.</summary>
        public static readonly DateTimeOffset Now = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);

        public static readonly CommandContext Seed = new(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));

        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Books(WebApplication app, InMemoryKernel kernel)
        {
            _app = app;
            _client = app.GetTestClient();
            Kernel = kernel;
        }

        public InMemoryKernel Kernel { get; }

        /// <summary>Starts the host; optionally with private customer M (a natural person) and a line explainer that always fails.</summary>
        public static async Task<Books> StartAsync(bool privateCustomer = false, bool faultyExplainer = false)
        {
            // The failing explainer first, so it is asked before the sales module's names the customer.
            IModule[] modules = [.. faultyExplainer ? new IModule[] { new FaultyExplainerModule() } : [], .. global::NewDay.Server.Distribution.Modules()];
            var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new FixedClock(Now), new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
            Given(kernel, Seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            Given(kernel, Seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic)));
            if (privateCustomer)
            {
                Given(kernel, Seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), PrivateCustomer, PrivateName, EstonianPostingGroups.Domestic, 14, null, null, "Kase 1, Tartu", PartyVatTreatment.Domestic)));
            }

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new Books(app, kernel);
        }

        /// <summary>Commits a plan directly on the kernel; fails unless it commits.</summary>
        public void Given(CommandContext context, CommandPlan plan) => Given(Kernel, context, plan);

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        public Task<JsonObject> CommandAsync(string name, JsonObject body, bool simulate) =>
            PostOkAsync(simulate ? $"/commands/{name}/simulate" : $"/commands/{name}", body);

        public async Task<JsonObject> PostOkAsync(string path, JsonObject body)
        {
            using var response = await PostAsync(_client, path, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST {path} must answer 200; got {(int)response.StatusCode}: {text}");
            var result = Obj(JsonNode.Parse(text));
            Assert.True(result["succeeded"]?.GetValue<bool>() == true, $"POST {path} must be accepted; got {text}");
            return result;
        }

        public async Task<JsonObject> ExplainAsync(JsonObject target)
        {
            using var response = await PostAsync(_client, ContractEndpoints.ExplainPath, new JsonObject { ["target"] = target });
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST /explain must answer 200; got {(int)response.StatusCode}: {text}");
            return Obj(JsonNode.Parse(text));
        }

        public async Task<JsonNode> GetAsync(string path)
        {
            using var response = await _client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return JsonNode.Parse(text) ?? throw new InvalidOperationException($"GET {path} answered JSON null.");
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>A line explainer that always fails, as a broken partner module's would.</summary>
    private sealed class FaultyExplainerModule : IModule
    {
        public string Name => "faulty-explainer";

        public void Register(IModuleBuilder builder) => builder.Explain(new Throwing());

        private sealed class Throwing : ILineExplainer
        {
            public IEnumerable<ExplainFact> Explain(LineExplainContext context) => throw new FormatException("The explainer could not read the line.");
        }
    }
}
