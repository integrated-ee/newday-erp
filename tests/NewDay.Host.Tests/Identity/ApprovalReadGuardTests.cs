using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/approval-review-card.md, RV5 with RVA4 (#116), written with the implementation: on the real host, over REST and MCP,
/// who sees the content of a waiting command follows the one rule of identity I61, wherever in the request the command about access or
/// personal data stands. The request itself is read by every member. Needs Docker.
/// </summary>
public sealed class ApprovalReadGuardTests(ApprovalHistoryHost given) : IClassFixture<ApprovalHistoryHost>
{
    private static readonly Recurrence Mornings = new("0 6 * * *", "Europe/Tallinn");

    private static readonly ScheduledStep Rate =
        new("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""));

    private static readonly ScheduledStep Invitation = new(
        "identity.invite-person",
        JsonSerializer.SerializeToElement(new
        {
            invitationId = Guid.NewGuid(),
            email = ApprovalHistoryHost.Email,
            expiresOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
            roles = new[] { new { role = "Accountant" } },
        }));

    [Theory]
    [InlineData("schedule.create")]
    [InlineData("schedule.update")]
    public async Task RV5_a_schedule_that_invites_somebody_is_withheld_as_the_invitation_is(string command)
    {
        // [SCENARIO] RV5, RVA4: the account beside it is shown, and nothing of the answer holds the address.
        var asked = await HoldAsync(new CreateAccount(Guid.NewGuid(), "9990", "Muud kulud", AccountCategory.Expense), Saving(command, Rate, Invitation));

        foreach (var token in new[] { given.Accountant, given.AdminWithoutScope })
        {
            AssertWithheld(command, Obj(await OkAsync(given.Host, PathOf(asked), token, DemoId)));
        }

        var (answer, wire) = await OverMcpAsync(given.AccountantAgent, asked);
        AssertWithheld(command, answer);
        Assert.DoesNotContain(ApprovalHistoryHost.Email, wire, StringComparison.Ordinal);

        var seen = Obj(Arr(Obj(await OkAsync(given.Host, PathOf(asked), given.Admin, DemoId))["steps"])[1]);
        Assert.False((bool)seen["withheld"]!);
        Assert.Equal(ApprovalHistoryHost.Email, (string?)seen["input"]!["steps"]![1]!["arguments"]!["email"]);
    }

    [Theory]
    [InlineData("schedule.create")]
    [InlineData("schedule.update")]
    public async Task RV5_a_schedule_of_ordinary_commands_is_shown_to_every_member(string command)
    {
        // [SCENARIO] RV5: the control, for the accountant and their agent.
        var asked = await HoldAsync(Saving(command, Rate));

        foreach (var body in new[] { Obj(await OkAsync(given.Host, PathOf(asked), given.Accountant, DemoId)), (await OverMcpAsync(given.AccountantAgent, asked)).Answer })
        {
            var step = Obj(Assert.Single(Arr(body["steps"])));
            Assert.False((bool)step["withheld"]!);
            Assert.Equal("currency.set-exchange-rate", (string?)step["input"]!["steps"]![0]!["command"]);
        }
    }

    [Theory]
    [InlineData(ApprovalHistoryHost.Pending, "steps", 1)]
    [InlineData(ApprovalHistoryHost.Rejected, "steps", 1)]
    [InlineData(ApprovalHistoryHost.Approved, "steps", 1)]
    [InlineData(ApprovalHistoryHost.PersonData, "steps", 1)]
    [InlineData(ApprovalHistoryHost.HeldSchedule, "steps", 0)]
    [InlineData(ApprovalHistoryHost.FollowUp, "followUps", 0)]
    public async Task RV5_only_the_command_about_access_or_personal_data_is_withheld(string record, string list, int index)
    {
        // [SCENARIO] RV5 for the requests whose history the same person does not find (I61): waiting, answered, and what runs along.
        var asked = Guid.Parse(given.Records[record].Key.Split(':')[1]);

        var body = Obj(await OkAsync(given.Host, PathOf(asked), given.Accountant, DemoId));
        var (answer, wire) = await OverMcpAsync(given.AccountantAgent, asked);
        var full = Obj(await OkAsync(given.Host, PathOf(asked), given.Admin, DemoId));

        foreach (var shown in new[] { body, answer })
        {
            var commands = Arr(shown["steps"]).Concat(shown["followUps"] as JsonArray ?? []).Select(Obj);
            var withheld = Assert.Single(commands, c => (bool)c["withheld"]!);
            Assert.Same(Arr(shown[list])[index], withheld);
            Assert.True(withheld.ContainsKey("input") && withheld["input"] is null);
            Assert.Equal("not-permitted", (string?)withheld["withheldReason"]);
            Assert.NotEqual((string?)withheld["command"], (string?)withheld["labels"]!["en"]);
        }

        Assert.DoesNotContain(ApprovalHistoryHost.Email, body.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ApprovalHistoryHost.Email, wire, StringComparison.Ordinal);
        Assert.Equal(record != ApprovalHistoryHost.PersonData, full.ToJsonString().Contains(ApprovalHistoryHost.Email, StringComparison.Ordinal));
        Assert.NotNull(Arr(full[list])[index]!["input"]);
    }

    private static string PathOf(Guid approval) => "/approvals/" + approval.ToString("D");

    /// <summary>The command that saves a schedule with these steps: a new one, or the fixture's <c>rates</c>.</summary>
    private static Command Saving(string command, params ScheduledStep[] steps) => command == "schedule.create"
        ? new CreateSchedule(Guid.NewGuid(), "mornings", "Every morning", steps, Mornings, Enabled: false, Reason: ApprovalHistoryHost.WhyAsked)
        : new UpdateSchedule(Guid.NewGuid(), "rates", "Every morning", steps, Mornings, ApprovalHistoryHost.WhyAsked);

    /// <summary>Asks for the plan as a person; the fixture's policy holds it.</summary>
    private async Task<Guid> HoldAsync(params Command[] commands)
    {
        var asker = Seed(Demo) with
        {
            Actor = new Actor("asker", ActorKind.Person),
            SignedInAt = DateTimeOffset.UtcNow,
            Provenance = new Provenance(ApprovalHistoryHost.WhyAsked),
        };
        var result = await KernelOf(given.Host).ExecuteAsync(asker, new CommandPlan(Guid.NewGuid(), commands), Ct);
        return !result.Committed && result.Policy?.ApprovalId is { } id
            ? id
            : throw new InvalidOperationException("Test setup: the plan must wait for approval; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>The answer of <c>get_approval</c>, and everything MCP sends with it as text.</summary>
    private async Task<(JsonObject Answer, string Wire)> OverMcpAsync(string token, Guid approval)
    {
        await using var mcp = await McpAgentSession.ConnectAsync(given.Host, token, DemoId);
        var result = await McpAgentSession.CallAsync(mcp, "get_approval", new JsonObject { ["approvalId"] = approval.ToString("D") });
        Assert.False(result.IsError == true, McpAgentSession.Text(result));
        return (McpAgentSession.Structured(result), McpAgentSession.Wire(result).ToJsonString());
    }

    private static void AssertWithheld(string command, JsonObject body)
    {
        var steps = Arr(body["steps"]).Select(Obj).ToArray();
        Assert.Equal(["account.create", command], steps.Select(s => (string?)s["command"]));
        Assert.Equal([false, true], steps.Select(s => (bool)s["withheld"]!));
        Assert.Equal([null, "not-permitted"], steps.Select(s => (string?)s["withheldReason"]));
        Assert.NotNull(steps[0]["input"]);
        Assert.True(steps[1].ContainsKey("input") && steps[1]["input"] is null);
        Assert.NotEqual(command, (string?)steps[1]["labels"]!["en"]);
        Assert.DoesNotContain(ApprovalHistoryHost.Email, body.ToJsonString(), StringComparison.Ordinal);
    }
}
