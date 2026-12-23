using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decision 10 (review of #578 increment 2, m2): a declared endpoint's operation id is its MCP
/// tool name, so it may not be the name of a tool the surface owns (<c>simulate</c>, <c>explain</c>,
/// <c>execute_plan</c>, a generic read tool or <c>describe_read</c>); generation refuses it. No Docker.
/// </summary>
public sealed class McpFixedToolNameTests
{
    private static EndpointContract Readable(string operationId) => new(
        "GET",
        "/toy/fixed-name/{id}",
        operationId,
        "A toy read",
        "A toy read whose operation id is under test.",
        null,
        typeof(string),
        "The answer.",
        [new EndpointParameter("id", typeof(string), "The id.")],
        [new EndpointRefusal(401, "Not signed in.")])
    {
        Operation = "toy.read",
        AgentReadable = true,
    };

    [Theory]
    [InlineData("describe_read")]
    [InlineData("simulate")]
    [InlineData("explain")]
    [InlineData("execute_plan")]
    [InlineData("list_companies")]
    [InlineData("query")]
    [InlineData("get_record")]
    [InlineData("lookup")]
    [InlineData("get_history")]
    [InlineData("search")]
    [InlineData("get_approval")]
    public void A_declared_endpoint_named_like_a_fixed_tool_is_a_generation_problem(string toolName)
    {
        var error = Assert.Throws<ContractGenerationException>(() =>
            ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.fixed", Readable(toolName))])).ToOpenApi());

        Assert.Contains(error.Problems, p => p.Contains("toy.fixed", StringComparison.Ordinal) && p.Contains("'" + toolName + "'", StringComparison.Ordinal));
    }

    [Fact]
    public void Another_name_is_accepted_and_becomes_the_tool()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new DeclaringModule("toy.fixed", Readable("toy_fixed_read"))]));

        Assert.Contains(JsonRead.Arr(contracts.ToMcpTools()["tools"]), t => (string?)t?["name"] == "toy_fixed_read");
    }
}
