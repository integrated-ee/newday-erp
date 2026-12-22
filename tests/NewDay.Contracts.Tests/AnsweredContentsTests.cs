using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61, on what a command answers with: the contents of a step go only to who may see them
/// (<see cref="IReadAccessPolicy.CheckContents"/>). Whoever ran the plan sees its steps and how each ended, with the code, the field and
/// the rule of every error and warning. The same on REST and MCP, for a run and for a simulation.
/// </summary>
public sealed class AnsweredContentsTests
{
    public static TheoryData<string> Surfaces() => ["REST", "REST simulate", "REST plan", "MCP", "MCP simulate", "MCP plan"];

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task A_step_the_caller_may_not_see_is_answered_without_its_contents(string surface)
    {
        // [SCENARIO] I61: the caller's own command is ordinary; the step came of it.
        var (answer, body) = await AnswerAsync(surface, known: false, open: false);

        AssertNamesNobody(body);
        Assert.True(answer.Succeeded, body);
        var step = answer.Steps[1];
        Assert.Equal(("desk.invite", true), (step.Command, step.Succeeded));

        var published = Assert.Single(step.Events);
        Assert.Equal(("desk.invitation", "desk.invited"), (published.Stream, published.Type));
        AssertHidden(published.Data, published.Redacted, "email", "name");

        var saved = Assert.Single(step.Records);
        Assert.Equal(("desk.person", 1L), (saved.Record, saved.Version));
        AssertHidden(saved.Data, saved.Redacted, "email", "name");

        AssertCodeOnly(step.Warnings, "desk.not-checked", "email", "person-checked");
        AssertCodeOnly(answer.Warnings, "desk.not-checked", "email", "person-checked");
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task A_refused_step_the_caller_may_not_see_is_answered_with_code_field_and_rule(string surface)
    {
        // [SCENARIO] I61: the message, the suggestion and the arguments of an error belong to the contents.
        var (answer, body) = await AnswerAsync(surface, known: true, open: false);

        AssertNamesNobody(body);
        Assert.False(answer.Succeeded, body);
        var step = answer.Steps.Single(s => !s.Succeeded);
        Assert.Equal("desk.invite", step.Command);
        AssertCodeOnly(step.Errors, "desk.known", "email", "person-new");
        AssertCodeOnly(answer.Errors, "desk.known", "email", "person-new");
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task A_step_the_caller_may_see_is_answered_whole(string surface)
    {
        // [SCENARIO] I61: the control, accepted and refused.
        var (accepted, _) = await AnswerAsync(surface, known: false, open: true);
        var (refused, _) = await AnswerAsync(surface, known: true, open: true);

        var step = accepted.Steps[1];
        var published = Assert.Single(step.Events);
        Assert.Equal("desk.invitation/" + Desk.Email, published.Stream);
        Assert.Equal((Desk.Email, Desk.Person), (Text(published.Data, "email"), Text(published.Data, "name")));
        Assert.Null(published.Redacted);
        var saved = Assert.Single(step.Records);
        Assert.Equal("desk.person/" + Desk.Email, saved.Record);
        Assert.Equal((Desk.Email, Desk.Person), (Text(saved.Data, "email"), Text(saved.Data, "name")));
        Assert.Null(saved.Redacted);
        Assert.Equal(Desk.NotChecked, Assert.Single(step.Warnings));
        Assert.Equal(Desk.NotChecked, Assert.Single(accepted.Warnings, w => w.Code == Desk.NotChecked.Code));
        Assert.Equal(Desk.Known, Assert.Single(refused.Steps.Single(s => !s.Succeeded).Errors));
        Assert.Equal(Desk.Known, Assert.Single(refused.Errors));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_callers_own_step_is_answered_the_same_beside_one_it_may_not_see(bool open)
    {
        // [SCENARIO] I61: only the step that is kept from the caller changes; the rest of the plan reads as it did.
        var (answer, _) = await AnswerAsync("REST simulate", known: false, open);

        var own = answer.Steps[0];
        var opened = Assert.Single(own.Events);
        Assert.Equal((2, "desk.open", "desk.opened"), (answer.Steps.Count, own.Command, opened.Type));
        Assert.StartsWith("desk.log/", opened.Stream, StringComparison.Ordinal);
        Assert.Equal(7, opened.Data.GetProperty("number").GetInt32());
        Assert.Null(opened.Redacted);
        Assert.Equal("Desk 7 has no window.", Assert.Single(own.Warnings).Message);
        Assert.Equal(["desk.no-window", "desk.not-checked"], answer.Warnings.Select(w => w.Code));
    }

    // ==== helpers =============================================================================================================

    private static void AssertNamesNobody(string body)
    {
        Assert.DoesNotContain(Desk.Email, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Desk.Person, body, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertHidden(JsonElement data, IReadOnlyList<string>? redacted, params string[] members)
    {
        Assert.Equal(members, data.EnumerateObject().Select(m => m.Name));
        Assert.All(data.EnumerateObject(), m => Assert.Equal(JsonValueKind.Null, m.Value.ValueKind));
        Assert.Equal(members, redacted);
    }

    /// <summary>The one error or warning with that code has a field and a rule, and nothing of its own beside them.</summary>
    private static void AssertCodeOnly(IReadOnlyList<TypedError> errors, string code, string field, string rule)
    {
        var error = Assert.Single(errors, e => e.Code == code);
        Assert.Equal(new TypedError(code, ContractEndpoints.ContentsHiddenMessage, field, rule), error);
    }

    private static string? Text(JsonElement data, string member) => data.GetProperty(member).GetString();

    /// <summary>What <c>desk.open</c> answers on a surface, read as the wire record, and everything that was sent.</summary>
    private static async Task<(CommandResult Answer, string Body)> AnswerAsync(string surface, bool known, bool open)
    {
        await using var app = await StartAsync(known, open);
        var arguments = Payloads.Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["number"] = 7 });
        var plan = Payloads.Because(Payloads.Plan(Payloads.Step("desk.open", new JsonObject { ["commandId"] = Guid.NewGuid(), ["number"] = 7 })));
        if (surface.StartsWith("MCP", StringComparison.Ordinal))
        {
            await using var mcp = await McpTestClient.ConnectAsync(app);
            var called = surface switch
            {
                "MCP simulate" => await mcp.CallAsync(McpToolSchema.SimulateTool, plan),
                "MCP plan" => await mcp.CallAsync(McpToolSchema.ExecutePlanTool, plan),
                _ => await mcp.CallAsync("desk_open", arguments),
            };
            return (McpTestClient.Result(called), JsonSerializer.Serialize(called, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
        }

        using var client = app.GetTestClient();
        using var response = surface switch
        {
            "REST simulate" => await PostAsync(client, "/commands/desk.open/simulate", arguments),
            "REST plan" => await PostAsync(client, "/plans", plan),
            _ => await PostAsync(client, "/commands/desk.open", arguments),
        };
        return (await ResultAsync(response), await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>The host over a kernel with the desk; <paramref name="known"/>: the person is there already, so the step is refused.</summary>
    private static async Task<WebApplication> StartAsync(bool known, bool open)
    {
        IModule[] modules = [new Desk()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        if (known)
        {
            var given = kernel.Execute(ExplainBooks.PersonContext, CommandPlan.Of(new InviteToDesk(Guid.NewGuid(), Desk.Email, Desk.Person)));
            Assert.True(given.Committed && given.Succeeded, KernelJson.Canonical(given.Errors));
        }

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton<IReadAccessPolicy>(new InvitationsPolicy(open));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>Lets everybody read; what an approval's step shows of an invitation only when <paramref name="open"/>.</summary>
    private sealed class InvitationsPolicy(bool open) : IReadAccessPolicy
    {
        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) =>
            open || record.Category != Approvals.Category || CarriedCommands.Of(Assert.Single(states)) is { } carried && !carried.Contains("desk.invite")
                ? null
                : new TypedError("test.hidden", "Hidden by the test policy.");
    }

    /// <summary>An ordinary command, whose reactor invites a person because of it.</summary>
    private sealed class Desk : IModule, ISyncReactor<DeskOpened>
    {
        public const string Email = "kept.person@example.com";

        public const string Person = "Kept Person";

        public static readonly TypedError NotChecked =
            new("desk.not-checked", $"Nobody checked {Email} yet.", "email", "person-checked", args: ErrorArgs.Of(("email", Email)));

        public static readonly TypedError Known =
            new("desk.known", $"{Email} is known as {Person}.", "email", "person-new", new SuggestedCommand("desk.open", $"Open one without {Person}."), ErrorArgs.Of(("email", Email)));

        public string Name => "desk";

        public void Register(IModuleBuilder builder) => builder
            .Event<DeskOpened>()
            .Event<InvitedToDesk>()
            .Projection<DeskOpened>("desk.log", (_, e) => e as DeskOpened)
            .Projection<InvitedToDesk>("desk.invitation", (_, e) => e as InvitedToDesk)
            .Record<DeskPerson>("desk.person")
            .Handle<OpenDesk>((c, _) => Decision
                .Emit(StreamId.For("desk.log", c.CommandId.ToString("D")), new DeskOpened(DerivedIds.For(FakeCallerContext.Tenant, "desk", c.CommandId.ToString("D")), c.Number))
                .AndWarn(new TypedError("desk.no-window", $"Desk {c.Number} has no window.", "number", "window")))
            .Handle<InviteToDesk>((c, reads) => reads.Get<DeskPerson>(StreamId.For("desk.person", c.Email)) is not null
                ? Decision.Refuse(Known)
                : Decision
                    .Emit(StreamId.For("desk.invitation", c.Email), new InvitedToDesk(c.Email, c.Name))
                    .AndSave(StreamId.For("desk.person", c.Email), new DeskPerson(c.Email, c.Name))
                    .AndWarn(NotChecked))
            .React(this);

        public IEnumerable<Command> React(DeskOpened @event, IReadContext reads) => [new InviteToDesk(@event.Invitation, Email, Person)];
    }
}

/// <summary>Test command of <see cref="AnsweredContentsTests"/>: the caller's own, ordinary.</summary>
[ContractName("desk.open")]
public sealed record OpenDesk(Guid CommandId, int Number) : Command(CommandId);

/// <summary>Test event of <see cref="AnsweredContentsTests"/>.</summary>
[ContractName("desk.opened")]
public sealed record DeskOpened(Guid Invitation, int Number) : Event;

/// <summary>Test command of <see cref="AnsweredContentsTests"/>: what came of the other one.</summary>
[ContractName("desk.invite")]
public sealed record InviteToDesk(Guid CommandId, string Email, string Name) : Command(CommandId);

/// <summary>Test event of <see cref="AnsweredContentsTests"/>.</summary>
[ContractName("desk.invited")]
public sealed record InvitedToDesk(string Email, string Name) : Event;

/// <summary>Test record of <see cref="AnsweredContentsTests"/>.</summary>
public sealed record DeskPerson(string Email, string Name);
