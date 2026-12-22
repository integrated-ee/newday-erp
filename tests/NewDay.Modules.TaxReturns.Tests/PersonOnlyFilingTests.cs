using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Issue #813 with the real VAT commands (the orchestrator's scenarios on #813): <c>vat.file-return</c>,
/// <c>vat.amend-return</c> and <c>vat.set-first-period</c> are declared person-only and keep their code
/// <c>vat.person-required</c> and rule <c>file-by-person</c>. They run for a person signed in now (any time ago: there is
/// no window), in simulate and execute; they are refused for a person whose sign-in time is not known (the hole of #813:
/// a schedule or a follow-up runs as a person without one), for an agent, a plugin or the system even with a sign-in time,
/// and nothing is written. A schedule that would file a return cannot be saved. Times are fixed.
/// </summary>
public sealed class PersonOnlyFilingTests
{
    /// <summary>When the person of the positive cases signed in (a fixed time; long before the commands run).</summary>
    private static readonly DateTimeOffset SignedInAt = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static CommandContext SignedInPerson => TestContexts.SignedIn(SignedInAt);

    private static readonly string[] Commands = ["vat.file-return", "vat.amend-return", "vat.set-first-period"];

    private static readonly string[] Routes = ["person-without-sign-in", "agent-for-person-with-sign-in-time", "plugin-with-sign-in-time", "system"];

    public static TheoryData<string, string> CommandsAndRoutes()
    {
        var data = new TheoryData<string, string>();
        foreach (var command in Commands)
        {
            foreach (var route in Routes)
            {
                data.Add(command, route);
            }
        }

        return data;
    }

    private static CommandContext Route(string route) => route switch
    {
        "person-without-sign-in" => TestContexts.Default,
        "agent-for-person-with-sign-in-time" => TestContexts.AgentForUser with { SignedInAt = SignedInAt },
        "plugin-with-sign-in-time" => As(ActorKind.Plugin) with { SignedInAt = SignedInAt },
        "system" => As(ActorKind.System),
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route."),
    };

    /// <summary>
    /// November's documents posted; for <c>vat.amend-return</c> a signed-in person has filed November, so only the person
    /// check stands between the command and a commit.
    /// </summary>
    private static (InMemoryKernel Kernel, Command Command) Given(string command)
    {
        var kernel = NovemberKernel();
        switch (command)
        {
            case "vat.file-return":
                return (kernel, File(Test, November));
            case "vat.amend-return":
                Run(kernel, File(Test, November), SignedInPerson);
                return (kernel, Amend(Test, November));
            case "vat.set-first-period":
                return (kernel, new SetTaxFirstPeriod(Id(), Test, November));
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, "Unknown command.");
        }
    }

    [Theory]
    [MemberData(nameof(CommandsAndRoutes))]
    public void Whoever_is_not_a_person_signed_in_now_is_refused_with_vat_person_required_and_nothing_is_written(string command, string route)
    {
        // [SCENARIO] Routes person without a sign-in time (a schedule's or a follow-up's), agent, plugin, system.
        var (kernel, when) = Given(command);
        Assert.Equal(command, ContractNameAttribute.Of(when.GetType()));
        var context = Route(route);
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);

        var simulated = Simulate(kernel, when, context);
        var executed = Try(kernel, when, context);

        Assert.False(executed.Committed);
        foreach (var result in new[] { simulated, executed })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.PersonRequired, "file-by-person"), (error.Code, error.Rule));
            Assert.Empty(result.Events);
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
    }

    [Theory]
    [InlineData("vat.file-return")]
    [InlineData("vat.amend-return")]
    [InlineData("vat.set-first-period")]
    public void A_person_signed_in_now_runs_it_in_simulate_and_execute(string command)
    {
        // [SCENARIO] The positive case: a known sign-in time, however long ago, is "signed in now".
        var (kernel, when) = Given(command);

        var simulated = Simulate(kernel, when, SignedInPerson);
        Assert.True(simulated.Succeeded, Json(simulated.Errors));

        var executed = Try(kernel, when, SignedInPerson);
        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
    }

    [Fact]
    public void A_schedule_that_files_the_return_cannot_be_saved()
    {
        // [SCENARIO] The bug of #813 with the real command: a signed-in person saves a monthly schedule filing VAT; it would
        // file with nobody signed in. Refused with schedule.command-not-schedulable on steps[0].command, rule signed-in-person.
        var kernel = NewKernel([.. CoreModules(), new SchedulerModule()], NovemberDocuments());
        using var arguments = JsonDocument.Parse("""{"returnCode":"TEST","periodStart":"2026-11-01"}""");
        var save = new CreateSchedule(Id(), "monthly-vat", "Monthly VAT return", [new ScheduledStep("vat.file-return", arguments.RootElement.Clone())], new Recurrence("0 9 20 * *", "UTC"));
        var states = StatesJson(kernel);

        var simulated = Simulate(kernel, save, SignedInPerson);
        var executed = Try(kernel, save, SignedInPerson);

        Assert.False(executed.Committed);
        foreach (var result in new[] { simulated, executed })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command", "signed-in-person"), (error.Code, error.Field, error.Rule));
        }

        Assert.Equal(states, StatesJson(kernel));
        Assert.Null(kernel.State<ScheduleState>(Schedules.Record(Company, "monthly-vat")));
    }
}
