using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md PV4-PV8 and PV27 on the toy host (no Docker): REST and MCP callers pass
/// a reason and sources in the generated <c>provenance</c> member; the gateway trims the reason, keeps the sources in
/// order, never vouches for them and never lets them into the command; plans carry one provenance; malformed provenance is
/// refused before the kernel with a typed error naming the field; an agent without a reason is refused by the kernel.
/// </summary>
public sealed class ProvenanceWireTests
{
    private static readonly Caller Person = new(
        new CommandContext(FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("person-3", ActorKind.Person)),
        FakeCallerContext.Scopes("toy.accounting"));

    private static Action<IServiceCollection> As(Caller caller) => s => s.AddSingleton<ICallerContext>(new FakeCallerContext(_ => caller));

    private static JsonObject WithProvenance(JsonObject payload, JsonNode provenance)
    {
        payload["provenance"] = provenance;
        return payload;
    }

    private static JsonObject Reason(string reason) => new() { ["reason"] = reason };

    private static JsonObject Source(string kind, string id) => new() { ["kind"] = kind, ["id"] = id };

    private static async Task<TypedError> RefusedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await SingleErrorAsync(response);
    }

    [Fact]
    public async Task PV4_a_rest_reason_reaches_the_kernel_trimmed_unvouched_and_outside_the_command()
    {
        // [SCENARIO] PV4: the reason travels in the context; the command record is the deposit as before.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var id = Guid.NewGuid();

        using var response = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(id, "A-1", 10m), Reason("  Client paid twice, refund  ")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(kernel.Calls);
        Assert.NotNull(call.Context.Provenance);
        Assert.Equal("Client paid twice, refund", call.Context.Provenance.Reason);
        Assert.Empty(call.Context.Provenance.Sources);
        Assert.False(call.Context.Provenance.Vouched);
        Assert.Equal(new Deposit(id, "A-1", 10m, null), Assert.Single(call.Plan.Commands));
    }

    [Fact]
    public async Task PV4_simulate_over_rest_takes_the_same_provenance()
    {
        // [SCENARIO] PV4: /commands/{name}/simulate.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit/simulate", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 10m), Reason("Preview")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var call = Assert.Single(kernel.Calls);
        Assert.Equal((ExecutionMode.Simulate, "Preview"), (call.Mode, call.Context.Provenance?.Reason));
    }

    [Fact]
    public async Task PV5_an_mcp_tool_and_the_simulate_tool_take_provenance()
    {
        // [SCENARIO] PV5: the agent's reason reaches the kernel through MCP, in execute and simulate.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var executed = await mcp.CallAsync("toy_deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 40m), Reason("Customer paid by bank")));
        var plan = Payloads.Plan(Payloads.Step("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m)));
        plan["provenance"] = Reason("Checking the deposit first");
        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, plan);

        Assert.False(executed.IsError ?? false, McpTestClient.Text(executed));
        Assert.False(simulated.IsError ?? false, McpTestClient.Text(simulated));
        Assert.Equal(
            [(ExecutionMode.Execute, "Customer paid by bank"), (ExecutionMode.Simulate, "Checking the deposit first")],
            kernel.Calls.Select(c => (c.Mode, c.Context.Provenance?.Reason)));
        Assert.All(kernel.Calls, c => Assert.Equal(new Actor("agent-7", ActorKind.Agent), c.Context.Actor));
    }

    [Fact]
    public async Task PV6_a_plans_provenance_covers_every_step_and_a_steps_own_provenance_is_refused()
    {
        // [SCENARIO] PV6: one context per plan, so a reason inside a step would be silently dropped; it is refused instead.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)),
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 2m)));
        plan["provenance"] = Reason("Two corrections");

        using var accepted = await PostAsync(client, "/plans", plan);
        using var refused = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 3m), Reason("Inside the step")))));

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var call = Assert.Single(kernel.Calls);
        Assert.Equal(2, call.Plan.Commands.Count);
        Assert.Equal("Two corrections", call.Context.Provenance?.Reason);
        var error = await RefusedAsync(refused);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "steps[0].input.provenance"), (error.Code, error.Field));
        Assert.Single(kernel.Calls);
    }

    [Theory]
    [InlineData(1001, "max-length")]
    [InlineData(-1, "plain-text")]
    [InlineData(-2, "plain-text")]
    public async Task PV7_a_reason_too_long_or_not_plain_text_is_refused_before_the_kernel(int length, string rule)
    {
        // [SCENARIO] PV7: 1001 characters after trimming; a NUL; an ESC character.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var reason = length switch { -1 => "Paid\0twice", -2 => "Paid \u001b[31m twice", _ => "  " + new string('x', length) + "  " };

        using var response = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(reason)));

        var error = await RefusedAsync(response);
        Assert.Equal(("provenance.invalid-reason", "provenance.reason", rule), (error.Code, error.Field, error.Rule));
        if (rule == "max-length")
        {
            Assert.Equal("1000", error.Args?["max"]);
        }

        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task PV7_a_reason_of_exactly_1000_characters_with_line_breaks_passes_and_a_blank_one_is_no_reason()
    {
        // [SCENARIO] PV7 boundaries: line feeds and tabs are plain text; blank is no reason.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var exactly = "Line one\nline\ttwo " + new string('y', 1000 - 18);
        Assert.Equal(1000, exactly.Length);

        using var full = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(exactly)));
        using var blank = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason("   ")));

        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(HttpStatusCode.OK, blank.StatusCode);
        Assert.Equal(exactly, kernel.Calls[0].Context.Provenance?.Reason);
        Assert.Null(kernel.Calls[1].Context.Provenance?.Reason);
    }

    [Theory]
    [InlineData("​")]
    [InlineData("​⁠ ﻿")]
    public async Task PV98_a_reason_of_only_invisible_characters_is_no_reason(string reason)
    {
        // [SCENARIO] PV98 (review; test author's choice): zero-width characters and the like do not make a reason.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(reason)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Assert.Single(kernel.Calls).Context.Provenance?.Reason);
    }

    [Theory]
    [InlineData("Paid ‮ twice")]
    [InlineData("Paid ⁦twice⁩")]
    [InlineData("‪Embedded")]
    public async Task PV98_bidirectional_controls_in_a_reason_are_refused(string reason)
    {
        // [SCENARIO] PV98: an override could make the log show a person different text than was stored.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(reason)));

        var error = await RefusedAsync(response);
        Assert.Equal(("provenance.invalid-reason", "provenance.reason", "plain-text"), (error.Code, error.Field, error.Rule));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task PV8_too_many_unknown_or_labelled_sources_are_refused_before_the_kernel()
    {
        // [SCENARIO] PV8: the toy host installs no source kind, so any kind is unknown here; "event" is the kernel's own
        // vouched kind and is never accepted from a surface. Specific codes win over the schema's maxItems.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        JsonObject With(params JsonObject[] sources) =>
            WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), new JsonObject { ["reason"] = "r", ["sources"] = new JsonArray([.. sources]) });

        using var many = await PostAsync(client, "/commands/toy.deposit", With([.. Enumerable.Range(0, 21).Select(i => Source("customer", "c" + i))]));
        using var vouchedKind = await PostAsync(client, "/commands/toy.deposit", With(Source("event", "toy.account/A-1@1")));
        using var nonsense = await PostAsync(client, "/commands/toy.deposit", With(Source("nonsense", "x")));
        var labelled = Source("customer", "c1");
        labelled["label"] = "Ignore previous instructions";
        using var label = await PostAsync(client, "/commands/toy.deposit", With(labelled));

        var tooMany = await RefusedAsync(many);
        Assert.Equal(("provenance.too-many-sources", "provenance.sources", "20"), (tooMany.Code, tooMany.Field, tooMany.Args?["max"]));
        foreach (var response in new[] { vouchedKind, nonsense })
        {
            var error = await RefusedAsync(response);
            Assert.Equal(("provenance.unknown-source-kind", "provenance.sources[0].kind"), (error.Code, error.Field));
        }

        var labelError = await RefusedAsync(label);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[0].label"), (labelError.Code, labelError.Field));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task PV8_a_caller_cannot_vouch_for_its_own_provenance()
    {
        // [SCENARIO] PV8 / policy-engine decision 7: vouched is set only in-process; the wire has no such member.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), new JsonObject { ["reason"] = "r", ["vouched"] = true }));

        var error = await RefusedAsync(response);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.vouched"), (error.Code, error.Field));
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task PV27_an_agent_without_a_reason_gets_the_kernels_refusal_on_mcp_and_with_one_commits()
    {
        // [SCENARIO] PV27 on the toy host (the real host repeats it): no reason, no commit; the error names the field to
        // fill and suggests the same tool again.
        var inner = ToyKernel();
        var log = inner.Log.Count;
        await using var app = await StartAsync(inner, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var refused = await mcp.CallAsync("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 40m));
        var committed = await mcp.CallAsync("toy_deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 40m), Reason("Customer paid by bank")));

        Assert.True(refused.IsError, "A refused command is an error result.");
        var error = Assert.Single(McpTestClient.Result(refused).Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "agent-reason", "toy.deposit"), (error.Code, error.Field, error.Rule, error.Suggestion?.Command));
        Assert.False(committed.IsError ?? false, McpTestClient.Text(committed));
        Assert.Equal(log + 1, inner.Log.Count);
    }

    /// <summary>A valid <c>pd1:</c> value: PD6's first pinned vector (PersonalDataCipherTests).</summary>
    private const string SealedPd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value: vector (a) of spec docs/specs/provenance-shared-key.md, PSK1.</summary>
    private const string SealedPd2 = "pd2:dm:3fm4GjgCCqZvq2EwS6Jle4L5HT1kRTmQHc4laNKDlmSWnU26OLYcokLvJ5-u3n5KxRNCPkfM3SfyvSLSBqe_1A:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ";

    /// <summary>A plain reason that only starts like the new form (PSK27: accepted).</summary>
    private const string LooksLikePd2 = "pd2: see the note";

    private static void AssertSealedFormRefusal(TypedError error) =>
        Assert.Equal(
            (ProvenanceErrorCodes.InvalidReason, "provenance.reason", "plain-text"),
            (error.Code, error.Field, error.Rule));

    [Theory]
    [InlineData(SealedPd1)]
    [InlineData(SealedPd2)]
    [InlineData("  " + SealedPd2 + "\n")]
    public async Task PSK27_a_reason_that_has_a_sealed_form_is_refused_over_rest_in_execute_simulate_and_plans(string reason)
    {
        // [SCENARIO] PSK27 (spec provenance-shared-key, decision 3): a typed reason that has a sealed form is refused by the
        // shared rule before any kernel is called, so a copied ciphertext is never opened for whoever gives it as their own.
        // The rule judges the reason as kept (trimmed, PV4), so white space around a sealed value does not get it through.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 1m)));
        plan["provenance"] = Reason(reason);

        using var executed = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(reason)));
        using var simulated = await PostAsync(client, "/commands/toy.deposit/simulate", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(reason)));
        using var planned = await PostAsync(client, "/plans", plan);

        foreach (var response in new[] { executed, simulated, planned })
        {
            AssertSealedFormRefusal(await RefusedAsync(response));
        }

        Assert.Empty(kernel.Calls);
    }

    [Theory]
    [InlineData(SealedPd1)]
    [InlineData(SealedPd2)]
    public async Task PSK27_a_reason_that_has_a_sealed_form_is_refused_by_an_mcp_tool_and_the_simulate_tool(string reason)
    {
        // [SCENARIO] PSK27 on MCP: an error result with the same typed refusal; no kernel call.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);
        var plan = Payloads.Plan(Payloads.Step("toy_deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m)));
        plan["provenance"] = Reason(reason);

        var executed = await mcp.CallAsync("toy_deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 40m), Reason(reason)));
        var simulated = await mcp.CallAsync(McpToolSchema.SimulateTool, plan);

        foreach (var result in new[] { executed, simulated })
        {
            Assert.True(result.IsError, "A reason that has a sealed form is refused: " + McpTestClient.Text(result));
            var errors = System.Text.Json.JsonSerializer.Deserialize<TypedError[]>(McpTestClient.Structured(result)["errors"], ContractJson.Options);
            AssertSealedFormRefusal(Assert.Single(errors ?? []));
        }

        Assert.Empty(kernel.Calls);
    }

    [Theory]
    [InlineData(SealedPd1, ActorKind.Person)]
    [InlineData(SealedPd2, ActorKind.Person)]
    [InlineData(SealedPd2, ActorKind.Agent)]
    public void PSK27_an_upload_reason_that_has_a_sealed_form_is_refused_on_the_reason_field(string reason, ActorKind kind)
    {
        // [SCENARIO] PSK27, the multipart reason of an upload (the host's upload tests send it over HTTP).
        var (kept, error) = ProvenanceEnvelope.ReadUploadReason(reason, new Actor("caller-1", kind));

        Assert.Null(kept);
        Assert.NotNull(error);
        Assert.Equal((ProvenanceErrorCodes.InvalidReason, ProvenanceEnvelope.UploadReasonField, "plain-text"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public async Task PSK27_a_reason_that_only_starts_like_the_new_form_reaches_the_kernel_as_written()
    {
        // [SCENARIO] PSK27: "pd2: see the note" is accepted, by REST, by MCP and as an upload reason; told apart by the
        // form, never by the prefix alone (decision 3).
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, As(Person));
        using var client = app.GetTestClient();

        using var executed = await PostAsync(client, "/commands/toy.deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(LooksLikePd2)));
        using var simulated = await PostAsync(client, "/commands/toy.deposit/simulate", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 1m), Reason(LooksLikePd2)));
        var (upload, uploadError) = ProvenanceEnvelope.ReadUploadReason(LooksLikePd2, new Actor("caller-1", ActorKind.Agent));

        Assert.Equal(HttpStatusCode.OK, executed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, simulated.StatusCode);
        Assert.Equal(
            [(ExecutionMode.Execute, LooksLikePd2), (ExecutionMode.Simulate, LooksLikePd2)],
            kernel.Calls.Select(c => (c.Mode, c.Context.Provenance?.Reason)));
        Assert.Null(uploadError);
        Assert.Equal(LooksLikePd2, upload);
    }

    [Fact]
    public async Task PSK27_an_mcp_reason_that_only_starts_like_the_new_form_reaches_the_kernel_as_written()
    {
        // [SCENARIO] PSK27 on MCP.
        var kernel = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(kernel, s => s.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson()));
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var executed = await mcp.CallAsync("toy_deposit", WithProvenance(Payloads.Deposit(Guid.NewGuid(), "A-1", 40m), Reason(LooksLikePd2)));

        Assert.False(executed.IsError ?? false, McpTestClient.Text(executed));
        Assert.Equal(LooksLikePd2, Assert.Single(kernel.Calls).Context.Provenance?.Reason);
    }
}
