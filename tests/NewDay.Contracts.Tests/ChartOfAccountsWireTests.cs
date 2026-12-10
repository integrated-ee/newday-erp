using System.Net;
using System.Text.Json.Nodes;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec chart-of-accounts A12–A16 and A21 on the wire: every journal line a command result (simulate and execute) or
/// an explanation carries names its account (<c>accountName</c>), as the account was named when the entry was
/// posted. The shipped modules on the real host under TestServer with the in-memory kernel, the development caller
/// (person on REST) in its company, set up with the Estonian pack: 1200 "Nõuded ostjate vastu", 3000 "Müügitulu",
/// 2410 "Käibemaks". No Docker.
/// </summary>
public sealed class ChartOfAccountsWireTests
{
    private const string Receivables = "Nõuded ostjate vastu";
    private const string Revenue = "Müügitulu";
    private const string Vat = "Käibemaks";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000000c1");

    // --- A12: simulate and execute -----------------------------------------------------------------------

    [Fact]
    public async Task A12_a_simulated_invoice_names_every_account_and_execute_returns_the_same_lines_and_names()
    {
        await using var books = await Books.StartAsync();

        var simulated = Lines(await books.CommandAsync("sales.post-invoice", V1(), simulate: true));
        var executed = Lines(await books.CommandAsync("sales.post-invoice", V1(), simulate: false));

        Assert.Equal(
            [("1200", Receivables), ("3000", Revenue), ("2410", Vat)],
            simulated.Select(l => (Str(l["account"]), Name(l))).ToArray());
        Assert.Equal(
            simulated.Select(l => (Str(l["account"]), Name(l), Num(l["amount"]))).ToArray(),
            executed.Select(l => (Str(l["account"]), Name(l), Num(l["amount"]))).ToArray());
    }

    // --- A13: explain --------------------------------------------------------------------------------------

    [Fact]
    public async Task A13_explaining_a_posted_document_a_line_and_a_balance_names_every_account()
    {
        await using var books = await Books.StartAsync();
        await books.CommandAsync("sales.post-invoice", V1(), simulate: false);

        var document = await books.ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" });
        var sequence = (long)Num(Obj(Arr(document["entries"])[0])["sequence"]);
        var line = await books.ExplainAsync(new JsonObject { ["kind"] = "line", ["sequence"] = sequence, ["line"] = 2 });
        var balance = await books.ExplainAsync(new JsonObject { ["kind"] = "balance", ["account"] = "1200" });

        Assert.Equal([("1200", Receivables), ("3000", Revenue), ("2410", Vat)], ExplainedLines(document).Select(l => (Str(l["account"]), Name(l))).ToArray());
        Assert.Equal(("2410", Vat), ExplainedLines(line).Select(l => (Str(l["account"]), Name(l))).Single());
        Assert.Equal(("1200", Receivables), ExplainedLines(balance).Select(l => (Str(l["account"]), Name(l))).Single());
    }

    // --- A14: a rename after posting ----------------------------------------------------------------------

    [Fact]
    public async Task A14_a_rename_after_posting_leaves_posted_lines_as_they_were_and_names_everything_new_with_the_new_name()
    {
        await using var books = await Books.StartAsync();
        await books.CommandAsync("sales.post-invoice", V1(), simulate: false);
        await books.CommandAsync("account.update", new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1200", ["name"] = "Ostjate nõuded" }, simulate: false);

        var posted = ExplainedLines(await books.ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" }));
        var simulated = Lines(await books.CommandAsync("sales.post-invoice", V1(), simulate: true));
        var list = Arr(await books.GetAsync("/queries/" + FinanceReadNames.AccountList));
        var record = Obj(Obj(await books.GetAsync("/records/" + FinanceReadNames.Account + "/1200"))["values"]);

        Assert.Equal(Receivables, Name(posted.Single(l => Str(l["account"]) == "1200")));
        Assert.Equal("Ostjate nõuded", Name(simulated.Single(l => Str(l["account"]) == "1200")));
        Assert.Equal("Ostjate nõuded", Str(Obj(list.Single(r => Str(Obj(r)["no"]) == "1200"))["name"]));
        Assert.Equal("Ostjate nõuded", Str(record["name"]));
        Assert.Equal(434.00m, Num(record["balance"]));
    }

    // --- A15: the plan's earlier steps count -------------------------------------------------------------

    [Fact]
    public async Task A15_a_plan_that_renames_an_account_and_then_posts_names_the_account_with_the_new_name_in_simulate_and_in_the_ledger()
    {
        await using var books = await Books.StartAsync();
        var plan = Payloads.Plan(
            Payloads.Step("account.update", new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "3000", ["name"] = "Teenuste müük" }),
            Payloads.Step("sales.post-invoice", V1()));

        var simulated = Lines(await books.PostOkAsync("/simulate", plan));
        var executed = Lines(await books.PostOkAsync("/plans", plan));
        var posted = ExplainedLines(await books.ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" }));

        Assert.Equal("Teenuste müük", Name(simulated.Single(l => Str(l["account"]) == "3000")));
        Assert.Equal("Teenuste müük", Name(executed.Single(l => Str(l["account"]) == "3000")));
        Assert.Equal("Teenuste müük", Name(posted.Single(l => Str(l["account"]) == "3000")));
    }

    // --- A16: an account without a record ----------------------------------------------------------------

    [Fact]
    public async Task A16_a_line_on_an_account_number_without_an_account_record_has_no_name()
    {
        // [SCENARIO] The toy module posts to accounts finance never created: the line shows its number only; a name
        // is never made up (not the number again, not an empty text).
        var kernel = ToyKernel();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        using var simulated = await PostAsync(client, "/commands/toy.issue-invoice/simulate", Payloads.Invoice(Guid.NewGuid(), "A-1"));
        using var executed = await PostAsync(client, "/commands/toy.issue-invoice", Payloads.Invoice(Guid.NewGuid(), "A-1"));
        var simulatedLines = Lines(await BodyAsync(simulated));
        var executedLines = Lines(await BodyAsync(executed));

        Assert.NotEmpty(simulatedLines);
        Assert.All(simulatedLines.Concat(executedLines), l => Assert.Null(l["accountName"]));
    }

    // --- A21: property ------------------------------------------------------------------------------------

    private abstract record Step;

    private sealed record InvoiceStep((int Quantity, int Cents, string Group)[] Lines) : Step;

    private sealed record RenameStep(string Account, int Suffix) : Step;

    private static readonly Gen<Step> Steps = Gen.Frequency(
        (3, Gen.Select(Gen.Int[1, 5], Gen.Int[1, 100_000], Gen.OneOf(EstonianPostingGroups.Services, EstonianPostingGroups.Goods), (q, c, g) => (q, c, g)).Array[1, 3]
            .Select(lines => (Step)new InvoiceStep(lines))),
        (2, Gen.Select(Gen.OneOf("1200", "3000", "2410"), Gen.Int[1, 3], (account, suffix) => (Step)new RenameStep(account, suffix))));

    [Fact]
    public Task A21_posted_lines_always_name_their_accounts_as_they_were_named_when_posted_and_simulate_names_them_as_execute_does() =>
        Check.SampleAsync(
            Steps.Array[1, 8],
            async steps =>
            {
                await using var books = await Books.StartAsync();
                var names = new Dictionary<string, string>(StringComparer.Ordinal) { ["1200"] = Receivables, ["3000"] = Revenue, ["2410"] = Vat };
                var expected = new List<(string Document, Dictionary<string, string> Names)>();
                foreach (var step in steps)
                {
                    switch (step)
                    {
                        case RenameStep rename:
                            var name = $"{names[rename.Account].Split(" #")[0]} #{rename.Suffix}";
                            if (name == names[rename.Account])
                            {
                                continue;
                            }

                            await books.CommandAsync("account.update", new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = rename.Account, ["name"] = name }, simulate: false);
                            names[rename.Account] = name;
                            break;
                        case InvoiceStep invoice:
                            var body = Invoice(invoice.Lines);
                            var simulated = Lines(await books.CommandAsync("sales.post-invoice", body.DeepClone().AsObject(), simulate: true));
                            var executed = await books.CommandAsync("sales.post-invoice", body, simulate: false);
                            Assert.Equal(
                                simulated.Select(l => (Str(l["account"]), Name(l))).ToArray(),
                                Lines(executed).Select(l => (Str(l["account"]), Name(l))).ToArray());
                            Assert.All(simulated, l => Assert.Equal(names[Str(l["account"])], Name(l)));
                            expected.Add((DocumentNo(executed), new Dictionary<string, string>(names, StringComparer.Ordinal)));
                            break;
                    }
                }

                foreach (var (document, then) in expected)
                {
                    var lines = ExplainedLines(await books.ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = document }));
                    Assert.NotEmpty(lines);
                    Assert.All(lines, l => Assert.Equal(then[Str(l["account"])], Name(l)));
                }
            },
            iter: 6,
            threads: 1);

    // --- payloads and reading ------------------------------------------------------------------------------

    /// <summary>Spec V1 to customer C on 5 Nov: 3 x 100.00 + 1 x 50.00 at 24%.</summary>
    private static JsonObject V1() => Invoice([(3, 10_000, EstonianPostingGroups.Services), (1, 5_000, EstonianPostingGroups.Services)]);

    private static JsonObject Invoice((int Quantity, int Cents, string Group)[] lines)
    {
        var array = new JsonArray();
        foreach (var (quantity, cents, group) in lines)
        {
            array.Add(new JsonObject
            {
                ["description"] = "Consulting",
                ["quantity"] = quantity,
                ["unitPrice"] = cents / 100m,
                ["productGroup"] = group,
                ["taxCategory"] = EstonianTaxCategories.Standard,
            });
        }

        return new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = CustomerC, ["postingDate"] = "2026-11-05", ["lines"] = array };
    }

    /// <summary>Every journal line of every step of a command result, in order.</summary>
    private static JsonObject[] Lines(JsonObject result) =>
        [.. Arr(result["steps"]).Select(Obj).SelectMany(s => Arr(s["journalEntries"]).Select(Obj)).SelectMany(e => Arr(e["lines"]).Select(Obj))];

    /// <summary>Every line of every entry of an explanation, in order.</summary>
    private static JsonObject[] ExplainedLines(JsonObject explanation) =>
        [.. Arr(explanation["entries"]).Select(Obj).SelectMany(e => Arr(e["lines"]).Select(Obj))];

    /// <summary>The line's account name; fails when it has none.</summary>
    private static string Name(JsonObject line) => Str(line["accountName"]);

    /// <summary>The invoice number a posting drew.</summary>
    private static string DocumentNo(JsonObject result) =>
        Str(Arr(result["steps"]).Select(Obj).SelectMany(s => Arr(s["journalEntries"]).Select(Obj)).First()["documentNo"]);

    /// <summary>The shipped modules on the real host with an in-memory kernel: the development company, the Estonian pack, customer C.</summary>
    private sealed class Books : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Books(WebApplication app)
        {
            _app = app;
            _client = app.GetTestClient();
        }

        public static async Task<Books> StartAsync()
        {
            var modules = global::NewDay.Server.Distribution.Modules().ToArray();
            var kernel = new InMemoryKernel(modules);
            var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            Given(kernel, seed, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
            Given(kernel, seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), CustomerC, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)));

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new Books(app);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        /// <summary>Runs or simulates one command over REST; fails unless it is accepted (and, executed, committed).</summary>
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

        public Task<JsonObject> ExplainAsync(JsonObject target) => PostOkExplainAsync(new JsonObject { ["target"] = target });

        private async Task<JsonObject> PostOkExplainAsync(JsonObject body)
        {
            using var response = await PostAsync(_client, ContractEndpoints.ExplainPath, body);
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
}

/// <summary>
/// Spec chart-of-accounts A11 and A19 on the shipped distribution's contracts: finance alone registers the
/// <c>account</c> and <c>posting-account</c> lookups (#227), a purchase line picks a posting account, and the account
/// commands are offered on the surfaces. No Docker.
/// </summary>
public sealed class ChartOfAccountsContractTests
{
    private static ModuleCatalog Shipped() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

    [Fact]
    public void A19_only_finance_registers_the_account_and_posting_account_lookups()
    {
        var catalog = Shipped();

        foreach (var entity in new[] { FinanceReadNames.Account, FinanceReadNames.PostingAccount })
        {
            var lookup = Assert.Single(catalog.Lookups, l => l.Entity == entity);
            Assert.Equal(typeof(FinanceModule).Assembly, lookup.Search.Method.DeclaringType?.Assembly);
        }
    }

    [Fact]
    public void A19_a_purchase_line_picks_a_posting_account_and_a_change_of_account_picks_any_account()
    {
        var contracts = ContractSet.Generate(Shipped());

        var invoice = contracts.FindCommand("purchase.post-invoice");
        var update = contracts.FindCommand("account.update");
        Assert.NotNull(invoice);
        Assert.NotNull(update);

        Assert.Equal(FinanceReadNames.PostingAccount, Assert.Single(invoice.Fields, f => f.Path == "lines[].account").Reference);
        Assert.Equal(FinanceReadNames.Account, Assert.Single(update.Fields, f => f.Path == "no").Reference);
        Assert.DoesNotContain(typeof(PurchaseReadNames).GetFields(), f => f.IsLiteral && Equals(f.GetRawConstantValue(), FinanceReadNames.Account));
    }
}
