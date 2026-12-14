using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 2, on the toy host (no Docker): a NUL in the reason reaches no
/// kernel from any surface entry. REST execute, REST simulate, REST plans, the MCP command tool and the MCP
/// <c>simulate</c> tool all answer the typed refusal <c>provenance.invalid-reason</c> (field <c>provenance.reason</c>,
/// rule <c>plain-text</c>, spec PV7), never a 500; the multipart upload reason answers the same on its field
/// <c>reason</c>. The source id and label cases need source kinds, so they run on the real host
/// (NewDay.Host.Tests ProvenanceNulHostTests).
/// </summary>
public sealed class ProvenanceNulWireTests
{
    private const string NulReason = "Paid\0twice";

    private static readonly Caller Person = new(
        new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-3", ActorKind.Person)),
        FakeCallerContext.Scopes("toy.accounting"));

    private static Action<IServiceCollection> As(Caller caller) => s => s.AddSingleton<ICallerContext>(new FakeCallerContext(_ => caller));

    private static JsonObject WithReason(JsonObject payload, string reason)
    {
        payload["provenance"] = new JsonObject { ["reason"] = reason };
        return payload;
    }

    private static void AssertPlainTextRefusal(TypedError error) =>
        Assert.Equal(
            (ProvenanceErrorCodes.InvalidReason, "provenance.reason", "plain-text"),
            (error.Code, error.Field, error.Rule));

    private static async Task<TypedError> RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await SingleErrorAsync(response);
    }

    [Theory]
    [InlineData("Paid\0twice")]
    [InlineData("\0")]
    [InlineData("  Paid twice\0  ")]
    public async Task A_NUL_in_the_reason_over_rest_is_a_typed_400_in_execute_simulate_and_plans(string reason)
    {
        // [SCENARIO] #201 decision 2 / PV7: the three REST entries that carry provenance; no kernel call in any.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)));
        plan["provenance"] = new JsonObject { ["reason"] = reason };

        using var executed = await PostAsync(client, "/commands/toy.deposit", WithReason(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), reason));
        using var simulated = await PostAsync(client, "/commands/toy.deposit/simulate", WithReason(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), reason));
        using var planned = await PostAsync(client, "/plans", plan);

        foreach (var response in new[] { executed, simulated, planned })
        {
            AssertPlainTextRefusal(await RefusedAsync(response));
        }

        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task A_NUL_in_the_reason_over_mcp_is_a_typed_error_result_in_the_tool_and_the_simulate_tool()
    {
        // [SCENARIO] #201 decision 2 / PV7 "REST and MCP": the existing PV7 test covers REST only.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var plan = Payloads.Plan(Payloads.Step("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m)));
        plan["provenance"] = new JsonObject { ["reason"] = NulReason };

        var executed = await mcp.CallAsync("toy_deposit", WithReason(Payloads.Deposit(Guid.NewGuid(), "A-1", 40m), NulReason));
        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, plan);

        foreach (var result in new[] { executed, simulated })
        {
            Assert.True(result.IsError, "A NUL in the reason is refused: " + McpTestClient.Text(result));
            var errors = JsonSerializer.Deserialize<TypedError[]>(McpTestClient.Structured(result)["errors"], ContractJson.Options);
            AssertPlainTextRefusal(Assert.Single(errors ?? []));
        }

        Assert.Empty(kernel.Calls);
    }

    [Theory]
    [InlineData(ActorKind.Person)]
    [InlineData(ActorKind.Agent)]
    public void A_NUL_in_an_upload_reason_is_refused_on_the_reason_field(ActorKind kind)
    {
        // [SCENARIO] #201 decision 2 / provenance section 7: the multipart reason of an upload follows the rules of
        // provenance.reason; the error names the form field.
        var (reason, error) = ProvenanceEnvelope.ReadUploadReason(NulReason, new Actor("caller-1", kind));

        Assert.Null(reason);
        Assert.NotNull(error);
        Assert.Equal((ProvenanceErrorCodes.InvalidReason, "reason", "plain-text"), (error.Code, error.Field, error.Rule));
    }
}
