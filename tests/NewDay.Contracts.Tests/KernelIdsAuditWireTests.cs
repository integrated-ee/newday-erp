using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md K12 and K18 on the wire: <c>CommandPlan.LegacyId</c> is kernel API only, and
/// explain's command reads carry the observed version and the in-plan step (<c>planStep</c>, from 0).
/// </summary>
public sealed class KernelIdsAuditWireTests
{
    [Fact]
    public void K12_no_generated_contract_carries_a_legacy_id()
    {
        // [SCENARIO] K12: a client must never be able to name a legacy plan id (it would let it claim a seeded plan).
        // The drift tests keep these files equal to what the code generates.
        foreach (var file in new[] { "openapi.json", "mcp-tools.json", "ui-metadata.json" })
        {
            var text = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", file));
            Assert.DoesNotContain("legacyId", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void K18_the_explained_read_schema_has_an_optional_integer_plan_step()
    {
        // [SCENARIO] K18: the generated OpenAPI describes reads with version and planStep (integer or null).
        var text = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "openapi.json"));
        var reads = FindReadsSchemas(JsonNode.Parse(text)).ToArray();

        Assert.NotEmpty(reads);
        Assert.All(reads, items =>
        {
            var planStep = Obj(Obj(items["properties"])["planStep"]);
            Assert.Contains("integer", Arr(planStep["type"]).Select(t => Str(t)));
            Assert.Contains("null", Arr(planStep["type"]).Select(t => Str(t)));
        });
    }

    [Fact]
    public async Task K18_explain_shows_the_second_deposit_read_the_account_at_version_2_from_step_0()
    {
        // [SCENARIO] K18: A-1 seeded at version 1; plan [deposit 100.00, deposit 25.00]. Explaining the second deposit's
        // entry shows the read of toy.account/A-1 at version 2 with planStep 0 ("version 2 (this plan, step 1)" on a
        // screen); the first deposit's read is version 1 with planStep null.
        var books = ExplainBooks.Empty();
        var first = new Deposit(Guid.NewGuid(), "A-1", 100.00m);
        var second = new Deposit(Guid.NewGuid(), "A-1", 25.00m);
        var result = books.Kernel.Execute(ExplainBooks.PersonContext, CommandPlan.Of(first, second));
        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        await using var app = await ExplainBooks.StartAsAsync(books.Kernel, ExplainBooks.PersonCaller);
        using var client = app.GetTestClient();

        async Task<JsonObject> ReadOfAccount(Guid commandId)
        {
            var sequence = books.Kernel.Journal.Single(e => e.CommandId == commandId).Sequence;
            using var response = await ExplainBooks.PostExplainAsync(client, ExplainBooks.Entry(sequence));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var command = ExplainBooks.FirstCommand(await BodyAsync(response));
            return Assert.Single(Arr(command["reads"]).Select(Obj), r => Str(r["stream"]) == "toy.account/A-1");
        }

        var firstRead = await ReadOfAccount(first.CommandId);
        var secondRead = await ReadOfAccount(second.CommandId);

        Assert.Equal(1m, Num(firstRead["version"]));
        Assert.True(firstRead.ContainsKey("planStep") && firstRead["planStep"] is null, "planStep is sent, null when not in-plan.");
        Assert.Equal(2m, Num(secondRead["version"]));
        Assert.Equal(0m, Num(secondRead["planStep"]));
    }

    /// <summary>Every <c>items</c> schema of a property named <c>reads</c> whose items have a <c>stream</c> and a <c>version</c>.</summary>
    private static IEnumerable<JsonObject> FindReadsSchemas(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["reads"] is JsonObject reads && reads["items"] is JsonObject items
                    && items["properties"] is JsonObject props && props.ContainsKey("stream") && props.ContainsKey("version"))
                {
                    yield return items;
                }

                foreach (var (_, child) in obj)
                {
                    foreach (var found in FindReadsSchemas(child))
                    {
                        yield return found;
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    foreach (var found in FindReadsSchemas(child))
                    {
                        yield return found;
                    }
                }

                break;
        }
    }
}
