using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61, beside the histories (<see cref="ApprovalHistoryAccessTests"/>): what a command that saves a
/// schedule answers with, the histories of the personal-data records, and what the policy says of contents it cannot judge. What any
/// other command answers with: <see cref="GuardedAnswersTests"/>. Needs Docker.
/// </summary>
public sealed class GuardedContentsTests(ApprovalHistoryHost given) : IClassFixture<ApprovalHistoryHost>
{
    private static readonly Caller Member = With("customer.write", "setup.admin");

    private static readonly Caller Administrator = With("setup.admin", NewDayScopes.IdentityAdmin);

    private static readonly StreamId Approval = Approvals.Stream(new CompanyId(Demo), Guid.NewGuid());

    private IReadAccessPolicy Policy => given.Host.App.Services.GetRequiredService<IReadAccessPolicy>();

    [Fact]
    public async Task I61_a_command_that_saves_a_schedule_answers_with_its_steps_only_to_who_may_read_them()
    {
        // [SCENARIO] I61: simulated, so the fixture stays as it is; execute answers from the same place.
        var (hidden, body) = await ResumedAsync(given.AdminWithoutScope, "invite");
        var (shown, _) = await ResumedAsync(given.Admin, "invite");
        var (ordinary, _) = await ResumedAsync(given.AdminWithoutScope, "rates");

        Assert.DoesNotContain(ApprovalHistoryHost.Email, body, StringComparison.OrdinalIgnoreCase);
        Assert.All(hidden.Data.EnumerateObject(), m => Assert.Equal(JsonValueKind.Null, m.Value.ValueKind));
        Assert.Contains("steps", hidden.Redacted ?? []);
        Assert.Contains(ApprovalHistoryHost.Email, shown.Data.GetRawText(), StringComparison.Ordinal);
        Assert.Null(shown.Redacted);
        Assert.Equal((Schedules.Category, shown.Version), (hidden.Record, hidden.Version));
        Assert.Equal(Schedules.Record(new CompanyId(Demo), "invite").ToString(), shown.Record);
        Assert.Equal("currency.set-exchange-rate", Assert.Single(ordinary.Data.GetProperty("steps").EnumerateArray()).GetProperty("command").GetString());
    }

    [Theory]
    [InlineData("identity.role")]
    [InlineData("person-data.subject")]
    [InlineData("person-data.ledger")]
    public async Task I61_the_history_of_a_record_about_access_or_personal_data_needs_the_scope(string category)
    {
        // [SCENARIO] I61: "those commands' own history" is one right for both families, also for a record that does not exist.
        var record = new StreamId(category, "no-such-record");

        Assert.Equal(NewDayScopes.IdentityAdmin, (await Policy.CheckHistoryAsync(Member, record, Ct))?.Rule);
        Assert.Null(await Policy.CheckHistoryAsync(Administrator, record, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await given.GetAsync($"/history/{category}/no-such-record", given.Accountant)).Status);
        Assert.Equal(HttpStatusCode.OK, (await given.GetAsync($"/history/{category}/no-such-record", given.Admin)).Status);
    }

    [Fact]
    public void I61_contents_are_refused_unless_every_state_is_known_to_carry_only_ordinary_commands()
    {
        // [SCENARIO] I61: no state (the record does not exist) and a state that cannot be told are refused as a guarded one is.
        var ordinary = State("customer.create");
        var guarded = State("identity.assign-role");
        var unknown = new { Steps = new[] { "customer.create" } };

        Assert.Null(Policy.CheckContents(Member, Approval, [ordinary]));
        Assert.Null(Policy.CheckContents(Member, Approval, [ordinary, ordinary]));
        foreach (var states in new object[][] { [guarded], [ordinary, guarded], [guarded, ordinary], [ordinary, unknown], [] })
        {
            Assert.Equal(NewDayScopes.IdentityAdmin, Policy.CheckContents(Member, Approval, states)?.Rule);
            Assert.Null(Policy.CheckContents(Administrator, Approval, states));
        }
    }

    [Fact]
    public void I61_a_guarded_records_state_is_refused_wherever_it_is_shown_and_any_other_records_is_not()
    {
        // [SCENARIO] I61
        foreach (var category in new[] { "identity.invitation", "person-data.subject" })
        {
            Assert.Equal(NewDayScopes.IdentityAdmin, Policy.CheckContents(Member, new StreamId(category, "x"), [new object()])?.Rule);
            Assert.Null(Policy.CheckContents(Administrator, new StreamId(category, "x"), [new object()]));
        }

        Assert.Null(Policy.CheckContents(Member, new StreamId("currency", "x"), [new object()]));
        Assert.Null(Policy.CheckContents(Member, new StreamId("currency", "x"), []));
    }

    private static Caller With(params string[] scopes) =>
        new(new CommandContext(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new Actor("somebody", ActorKind.Person)), scopes.ToHashSet(StringComparer.Ordinal));

    private static ApprovalState State(string command) => new(
        Guid.NewGuid(), Guid.NewGuid(), [new ProposedStep(command, JsonElement.Parse("{}"))], new Actor("asker", ActorKind.Person), null, null, null,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, null, null, false, null, null),
        ApprovalStatus.Pending, null, null, null);

    /// <summary>The schedule as <c>schedule.resume</c> would save it, as its simulation answers, and the whole answer.</summary>
    private async Task<(RecordOutcome Saved, string Body)> ResumedAsync(string token, string code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/schedule.resume/simulate");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        request.Content = new StringContent(
            Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["code"] = code }).ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        using var response = await given.Host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        var result = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        return (Assert.Single(Assert.Single(result.Steps).Records), body);
    }
}
