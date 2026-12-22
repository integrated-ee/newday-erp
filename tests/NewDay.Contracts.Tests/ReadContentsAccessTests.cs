using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// <see cref="IReadAccessPolicy.CheckContents"/> (spec docs/specs/slice-2/identity.md, I61): each surface asks about exactly what it is
/// about to show, answers a refusal like a record that does not exist, and in a command's answer names a saved record by its category,
/// without its contents (the steps of an answer: <see cref="AnsweredContentsTests"/>). Which contents a caller may not see is
/// identity's to say (its own tests).
/// </summary>
public sealed class ReadContentsAccessTests
{
    private static readonly StreamId Nightly = Schedules.Record(FakeCallerContext.Company, "nightly");

    private static readonly string History = $"/history/{Nightly.Category}/{Nightly.Key}";

    [Fact]
    public async Task The_history_route_asks_once_about_every_state_it_would_show()
    {
        // [SCENARIO] I61: version 1, version 1 again as what version 2 replaced, and version 2.
        var policy = new ContentsPolicy(_ => false);
        await using var app = await StartAsync(policy);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(History, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var (record, states) = Assert.Single(policy.Asked);
        Assert.Equal(Nightly, record);
        Assert.Equal([1, 1, 2], states.Select(s => Assert.IsType<ScheduleState>(s).Steps.Count));
    }

    [Fact]
    public async Task A_history_with_one_version_the_caller_may_not_see_is_answered_like_no_such_record()
    {
        // [SCENARIO] I61: the version now is not the refused one.
        await using var app = await StartAsync(new ContentsPolicy(s => s is ScheduleState { Steps.Count: 1 }));
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(History, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal((ContractErrorCodes.ExplainNotFound, "record-exists"), (error.Code, error.Rule));
    }

    [Fact]
    public async Task The_record_route_asks_about_the_view_and_answers_a_refusal_like_a_record_that_does_not_exist()
    {
        // [SCENARIO] I61
        var policy = new ContentsPolicy(s => s is ScheduleView);
        await using var app = await StartAsync(policy);
        using var client = app.GetTestClient();

        using var refused = await client.GetAsync("/records/schedule/nightly", Ct);
        using var absent = await client.GetAsync("/records/schedule/no-such-schedule", Ct);

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal((absent.StatusCode, await absent.Content.ReadAsStringAsync(Ct)), (refused.StatusCode, await refused.Content.ReadAsStringAsync(Ct)));
        var (record, states) = Assert.Single(policy.Asked);
        Assert.Equal(Nightly, record);
        Assert.Equal(2, Assert.IsType<ScheduleView>(Assert.Single(states)).Steps.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/simulate")]
    public async Task A_command_names_a_saved_record_the_caller_may_not_see_by_its_category_and_none_of_its_contents(string mode)
    {
        // [SCENARIO] I61: the caller sees that a schedule was saved, and which members are kept from it. The key belongs to the contents.
        await using var app = await StartAsync(new ContentsPolicy(s => s is ScheduleState));
        using var client = app.GetTestClient();

        var saved = await PausedAsync(client, mode);

        Assert.Equal((Nightly.Category, 3L), (saved.Record, saved.Version));
        var members = saved.Data.EnumerateObject().ToArray();
        Assert.Contains("steps", members.Select(m => m.Name));
        Assert.All(members, m => Assert.Equal(JsonValueKind.Null, m.Value.ValueKind));
        Assert.Equal(members.Select(m => m.Name), saved.Redacted);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/simulate")]
    public async Task A_command_answers_with_a_saved_record_the_caller_may_see(string mode)
    {
        // [SCENARIO] I61: the control, and what the policy was asked: the step's command, as one of the approval the plan would have,
        // and the record as saved.
        var policy = new ContentsPolicy(_ => false);
        await using var app = await StartAsync(policy);
        using var client = app.GetTestClient();

        var saved = await PausedAsync(client, mode);

        Assert.Equal(Nightly.ToString(), saved.Record);
        Assert.Equal(2, saved.Data.GetProperty("steps").GetArrayLength());
        Assert.False(saved.Data.GetProperty("enabled").GetBoolean());
        Assert.Null(saved.Redacted);
        Assert.Equal(2, policy.Asked.Count);
        var command = Assert.IsType<PauseSchedule>(Assert.Single(policy.Asked[0].States));
        Assert.Equal(Approvals.Stream(FakeCallerContext.Company, Approvals.Id(FakeCallerContext.Tenant, FakeCallerContext.Company, command.CommandId)), policy.Asked[0].Record);
        Assert.Equal(Nightly, policy.Asked[1].Record);
        Assert.False(Assert.IsType<ScheduleState>(Assert.Single(policy.Asked[1].States)).Enabled);
    }

    [Fact]
    public void A_policy_that_says_nothing_about_contents_hides_none()
    {
        // [SCENARIO] I61: the member has a default, so a policy written before it reads as it did.
        IReadAccessPolicy policy = RecordingReadPolicy.Allowing();

        Assert.Null(policy.CheckContents(ExplainBooks.PersonCaller, Nightly, []));
    }

    private static async Task<RecordOutcome> PausedAsync(HttpClient client, string mode)
    {
        using var response = await PostAsync(client, "/commands/schedule.pause" + mode, new JsonObject { ["commandId"] = Guid.NewGuid(), ["code"] = "nightly" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.Single(Assert.Single((await ResultAsync(response)).Steps).Records);
    }

    /// <summary>The host over a kernel with the schedule <c>nightly</c>: one step in version 1, two in version 2.</summary>
    private static async Task<WebApplication> StartAsync(IReadAccessPolicy policy)
    {
        IModule[] modules = [new ToyModule(), new SchedulerModule()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        var step = new ScheduledStep("toy.deposit", JsonElement.Parse("""{"accountNo":"A-1","amount":10}"""));
        var mornings = new Recurrence("0 6 * * *", "Europe/Berlin");
        foreach (var command in new Command[]
        {
            new CreateSchedule(Guid.NewGuid(), "nightly", "Nightly", [step], mornings),
            new UpdateSchedule(Guid.NewGuid(), "nightly", "Nightly", [step, step], mornings),
        })
        {
            var given = kernel.Execute(ExplainBooks.PersonContext, CommandPlan.Of(command));
            Assert.True(given.Committed && given.Succeeded, KernelJson.Canonical(given.Errors));
        }

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICallerContext>(FakeCallerContext.AgentForPerson());
        builder.Services.AddSingleton(policy);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>Lets everybody read, but refuses contents with a state that <paramref name="hides"/> names; keeps what it was asked.</summary>
    private sealed class ContentsPolicy(Func<object, bool> hides) : IReadAccessPolicy
    {
        public List<(StreamId Record, IReadOnlyCollection<object> States)> Asked { get; } = [];

        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states)
        {
            Asked.Add((record, states));
            return states.Any(hides) ? new TypedError("test.hidden", "Hidden by the test policy.") : null;
        }
    }
}
