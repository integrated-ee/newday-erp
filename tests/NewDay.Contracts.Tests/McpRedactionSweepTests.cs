using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md MP106 (#578 increment 2): agent-redaction AR100's sweep with every MCP tool. Over the same
/// format-driven sentinel world, G (the agent) and P-MCP (P's own token on MCP) call every generic read tool for every
/// query (with and without <c>q</c>, every sortable column), every lookup, <c>search</c> for every searchable type, every record the lists name and its history,
/// <c>describe_read</c> for every query, record and lookup, <c>list_companies</c>, <c>get_queue</c>, <c>get_principal</c>, and every read-only
/// declared tool that takes no argument. No untrusted sentinel may appear in any result (structured content or text).
/// </summary>
public sealed partial class AgentRedactionRestTests
{
    private static async Task<CallToolResult> CallToolAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = arguments.ToDictionary(kv => kv.Key, kv => (object?)JsonSerializer.SerializeToElement(kv.Value), StringComparer.Ordinal);
        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    /// <summary>A tool result as an <see cref="Answer"/>, so <see cref="SentinelsIn"/> reads its structured content and every text block.</summary>
    private static Answer AsAnswer(CallToolResult result)
    {
        var structured = result.StructuredContent is null ? null : JsonSerializer.SerializeToNode(result.StructuredContent);
        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        return new Answer(result.IsError == true ? HttpStatusCode.BadRequest : HttpStatusCode.OK, structured, null, null, text);
    }

    private static string GivenWaitingStatement(InMemoryKernel kernel, Sentinels s)
    {
        var id = Guid.NewGuid();
        var read = new Camt053Format().Read(SentinelCamt(s, "08", "LHV-AR100-HELD", 1m, 12));
        var statement = read.Statements[0];
        var command = new ImportBankStatement(Guid.NewGuid(), BankWorld.Lhv, statement.Iban, statement.StatementId, statement.FromDate, statement.ToDate,
            statement.Currency, statement.OpeningBalance, statement.ClosingBalance, statement.Lines);
        var step = new ProposedStep(ContractNameAttribute.Of(typeof(ImportBankStatement))!, JsonSerializer.SerializeToElement(command, ContractJson.Options));
        kernel.Seed(Approvals.Stream(BankWorld.Company, id), new ApprovalRequested(
            id, Guid.NewGuid(), [step], ReaderCallerContext.P, null, null,
            new Provenance(s.New("approval reason"), [new SourceReference("file", "held", null, s.New("approval source label"))]),
            new PolicyDecision(AutonomyLevel.ApprovalRequired, "statements", 1, false, id, null), null, null, [step], null));
        return id.ToString("D");
    }

    [Fact]
    public async Task MP106_no_untrusted_sentinel_reaches_G_or_P_MCP_through_any_MCP_tool()
    {
        // [SCENARIO] MP106: AR100 with every MCP tool in the sweep.
        var (world, s) = BuildSentinelWorld();
        await using var app = await world.StartAsync();
        var client = app.GetTestClient();
        var catalog = world.Kernel.Catalog;

        var calls = new List<(string Tool, JsonObject Arguments)>();
        foreach (var query in catalog.Queries.Concat(catalog.KernelQueries))
        {
            calls.Add(("query", new JsonObject { ["name"] = query.Name, ["limit"] = 500 }));
            calls.Add(("query", new JsonObject { ["name"] = query.Name, ["limit"] = 500, ["q"] = "⟦AR" }));
            calls.AddRange(query.Sortable.Select(column => ("query", new JsonObject { ["name"] = query.Name, ["limit"] = 500, ["sort"] = JsonNamingPolicy.CamelCase.ConvertName(column) })));
            calls.Add(("describe_read", new JsonObject { ["kind"] = "query", ["name"] = query.Name }));
        }

        foreach (var lookup in catalog.Lookups)
        {
            calls.Add(("lookup", new JsonObject { ["entity"] = lookup.Entity, ["limit"] = 50 }));
            calls.Add(("lookup", new JsonObject { ["entity"] = lookup.Entity, ["limit"] = 50, ["q"] = "⟦AR" }));
            calls.Add(("describe_read", new JsonObject { ["kind"] = "lookup", ["name"] = lookup.Entity }));
        }

        // search (global-search GS61): over all types and each type alone, by the sentinels' own text and by the two parties'
        // names and numbers, which do find something.
        string[] searched = ["⟦AR", "ar100", BankWorld.CustomerName, "tarnija", "c-0", "v-0", "100"];
        Assert.Contains("customer", catalog.Searches.Select(x => x.Entity));
        foreach (var q in searched)
        {
            calls.Add(("search", new JsonObject { ["q"] = q, ["limit"] = GlobalSearch.MaxLimit }));
            calls.AddRange(catalog.Searches.Select(source => ("search", new JsonObject { ["q"] = q, ["types"] = source.Entity, ["limit"] = GlobalSearch.MaxLimit })));
        }

        foreach (var entity in catalog.RecordReads.Select(r => r.Entity).Distinct(StringComparer.Ordinal))
        {
            calls.Add(("describe_read", new JsonObject { ["kind"] = "record", ["name"] = entity }));
        }

        var records = 0;
        foreach (var (query, entity) in new[] { ("bank-entry.list", "bank-entry"), ("inbox.items", "inbox-item"), ("e-invoice.inbound-list", "inbound-e-invoice"), ("bank-statement.list", "bank-statement") })
        {
            foreach (var row in Arr(await OkAsync(client, $"/queries/{query}?limit=500", "P")).Select(Obj))
            {
                var id = Str(row["id"]);
                calls.Add(("get_record", new JsonObject { ["entity"] = entity, ["id"] = id }));
                var stream = Str(Obj(await OkAsync(client, $"/records/{entity}/{Uri.EscapeDataString(id)}", "P"))["stream"]);
                var slash = stream.IndexOf('/', StringComparison.Ordinal);
                calls.Add(("get_history", new JsonObject { ["category"] = stream[..slash], ["key"] = stream[(slash + 1)..] }));
                records++;
            }
        }

        Assert.True(records >= 10, "The sweep must reach the sentinel world's records.");
        calls.Add(("list_companies", new JsonObject()));
        calls.Add(("get_queue", new JsonObject { ["limit"] = 500 }));

        // get_approval (approval-review-card RV2): a waiting bank statement whose every text is a sentinel, asked with one.
        var approval = GivenWaitingStatement(world.Kernel, s);
        var seenByP = await OkAsync(client, "/approvals/" + approval, "P");
        Assert.Contains("AR-SENTINEL", seenByP.ToJsonString(), StringComparison.Ordinal);
        calls.Add(("get_approval", new JsonObject { ["approvalId"] = approval }));
        calls.Add(("get_principal", new JsonObject { ["id"] = ReaderCallerContext.P.Id }));

        // A new generic read tool joins the sweep or fails here.
        Assert.All(McpReadTools.Generic, tool => Assert.Contains(tool, calls.Select(c => c.Tool)));

        var leaks = new SortedSet<string>(StringComparer.Ordinal);
        var answered = 0;
        var entriesSeenByG = 0;
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var reader in new[] { "G", "PMCP" })
        {
            await using var mcp = await McpAsync(app, reader);

            // Every read-only declared tool that needs no argument (reports catalogue, key figures, system modules, ...).
            var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
            Assert.Contains(tools, t => t.Name == "describe_read");
            var noArgument = tools
                .Where(t => t.Annotations?.ReadOnlyHint == true && t.Name is not (McpToolSchema.SimulateTool or McpToolSchema.ExplainTool) && !McpReadTools.Generic.Contains(t.Name))
                .Where(t => JsonSerializer.SerializeToNode(t.InputSchema)?["required"] is not JsonArray { Count: > 0 })
                .Select(t => (t.Name, new JsonObject()));

            foreach (var (tool, arguments) in calls.Concat(noArgument))
            {
                var result = await CallToolAsync(mcp, tool, Obj(arguments.DeepClone()));
                if (result.IsError != true)
                {
                    answered++;
                }

                var answer = AsAnswer(result);
                if (answer.Text.Contains("ar100-sender-", StringComparison.Ordinal) || (answer.Body?.ToJsonString().Contains("ar100-sender-", StringComparison.Ordinal) ?? false))
                {
                    leaks.Add($"{reader} {tool} {arguments.ToJsonString()}: a mail sender address");
                }

                foreach (var n in SentinelsIn(answer).Where(n => !s[n].Allowed))
                {
                    leaks.Add($"{reader} {tool} {arguments.ToJsonString()}: sentinel {n} from {s[n].Origin}");
                }

                if (tool == "search")
                {
                    Assert.True(result.IsError != true, $"{reader} search {arguments.ToJsonString()}: {answer.Text}");
                    found.UnionWith(Arr(Obj(answer.Body)["groups"]).Select(Obj).Where(g => Arr(g["hits"]).Count > 0).Select(g => $"{reader} {Str(g["entity"])}"));
                }

                if (reader == "G" && tool == "query" && (string?)arguments["name"] == "bank-entry.list" && arguments.Count == 2 && answer.Body is JsonObject page)
                {
                    entriesSeenByG = Arr(page["items"]).Count;
                }
            }
        }

        Assert.True(leaks.Count == 0, $"Untrusted text reached a redacted reader over MCP ({leaks.Count}):\n{string.Join("\n", leaks.Take(80))}");

        // The sweep is not vacuous: the tools answered, and G's entry list has every entry P sees.
        Assert.True(answered > 100, $"The sweep must mostly answer, not only refuse; {answered} of {2 * calls.Count} calls answered.");
        Assert.Equal(Arr(await OkAsync(client, "/queries/bank-entry.list?limit=500", "P")).Count, entriesSeenByG);
        Assert.Equal(["G customer", "G vendor", "PMCP customer", "PMCP vendor"], found);
        Assert.True(entriesSeenByG >= 4, "The sentinel world has the bank entries of both camt files.");
    }
}
