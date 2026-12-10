using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Review findings on docs/specs/mcp-parity.md decision 8 (#578 increment 1): a declaration naming both a route
/// operation and a command is refused whether or not agents may use it (MapContract checks only one); a command-authorized
/// route names its command (<c>x-command</c>) and the command's scope (<c>x-scope</c>) in the OpenAPI. No Docker.
/// </summary>
public sealed class McpParityReviewTests
{
    private static EndpointContract Get() =>
        new("GET", "/toy/thing/{id}", "get_toy_thing", "Toy thing", "Reads a toy thing.", null, typeof(ToyLedgerPage), "The thing.",
            [new EndpointParameter("id", typeof(string), "The id.")], [new EndpointRefusal(403, "Not permitted.")]);

    private static ModuleCatalog Build(EndpointContract endpoint) => ModuleCatalog.Build([new ToyModule(), new DeclaringModule("toy.review", endpoint)]);

    [Fact]
    public void A_route_for_people_naming_both_an_operation_and_a_command_is_refused()
    {
        var error = Assert.Throws<ModuleCatalogException>(() => Build(Get() with { Operation = "toy.read", Command = "toy.deposit" }));

        Assert.Contains(error.Problems, p => p.Contains("toy.review", StringComparison.Ordinal) && p.Contains("get_toy_thing", StringComparison.Ordinal));
    }

    [Fact]
    public void A_route_for_people_naming_only_a_command_or_only_an_operation_is_accepted()
    {
        Assert.Contains(Build(Get() with { Command = "toy.deposit" }).Endpoints, e => e.Contract.OperationId == "get_toy_thing");
        Assert.Contains(Build(Get() with { Operation = "toy.read" }).Endpoints, e => e.Contract.OperationId == "get_toy_thing");
    }

    [Fact]
    public void A_command_authorized_route_names_its_command_and_the_commands_scope_in_the_OpenAPI()
    {
        var contracts = ContractSet.Generate(Build(Get() with { Command = "toy.deposit", AgentReadable = true }))
            .WithCommandScopes(name => name == "toy.deposit" ? "toy.accounting" : null);

        var operation = Obj(contracts.ToOpenApi()["paths"]?["/toy/thing/{id}"]?["get"]);

        Assert.Equal("toy.deposit", Str(operation["x-command"]));
        Assert.Equal("toy.accounting", Str(operation["x-scope"]));
        Assert.False(operation.ContainsKey("x-operation"), "A command-authorized route has no route operation.");
        var keys = operation.Select(p => p.Key).ToList();
        Assert.Equal(keys.IndexOf("x-command") + 1, keys.IndexOf("x-scope"));
    }
}
