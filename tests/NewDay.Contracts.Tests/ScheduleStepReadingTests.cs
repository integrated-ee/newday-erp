using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md erratum 8.11: a schedule's step is read as strictly as a command over REST and MCP, when it is
/// saved and when it runs. Each case is asked of both.
/// </summary>
public sealed class ScheduleStepReadingTests
{
    private const string Code = "daily";
    private const string Take = "toy-reading.take";
    private const string Move = "toy-reading.move";
    private const string Stamp = "toy-reading.stamp";
    private const string Unread = "arguments-read-as-command";
    private const string Incomplete = "arguments-complete";
    private const string Unfit = "The arguments of a step do not fit its command toy-reading.take";
    private const string Lacks = "A step is missing a value its command requires: toy-reading.move needs ";

    private static readonly DateTimeOffset Monday10 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private static readonly Recurrence At17Berlin = new("0 17 * * 1-5", "Europe/Berlin");

    private static readonly StreamId Record = Schedules.Record(TestContexts.Default.Company, Code);

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Build([new SchedulerModule(), new ReadingToys()]);

    private static readonly ContractSet Contracts = ContractSet.Generate(Catalog);

    private static readonly ErrorTexts Texts = ErrorTexts.For(Catalog);

    /// <summary>
    /// Arguments that REST and MCP refuse as the command's input, and the member they name; with the rule a schedule names, and what the
    /// catalogue says of its error, which is all a person reads of a stored run.
    /// </summary>
    public static TheoryData<string, string, string, string, string> Refused { get; } = new()
    {
        { Take, """{"name":"A","keyHash":"x"}""", "keyHash", "server-filled", Unfit + ": keyHash." },
        { Take, """{"name":"A","keyHash":null}""", "keyHash", "server-filled", Unfit + ": keyHash." },
        { Take, """{"name":"A","KeyHash":"x"}""", "keyHash", "server-filled", Unfit + ": keyHash." },
        { Take, """{"name":"A","fee":1.005}""", "fee", "scale", Unfit + ": fee." },
        { Take, """{"name":"A","fee":1e-3}""", "fee", "scale", Unfit + ": fee." },
        { Take, """{"name":"A","lines":[{"amount":1},{"amount":1.005}]}""", "lines[1].amount", "scale", Unfit + ": lines[1].amount." },
        { Take, """{"name":"A","fee":"1.00"}""", "fee", Unread, Unfit + ": fee." },
        { Take, """{"name":"A","kind":1}""", "kind", Unread, Unfit + ": kind." },
        { Take, """{"name":"A","lines":[{"amount":1},{}]}""", "lines[1].amount", Unread, Unfit + ": lines[1].amount." },
        { Take, """{"name":"A","lines":[{"amount":null}]}""", "lines[0].amount", Unread, Unfit + ": lines[0].amount." },
        { Take, """{"name":"A","note":"n","note":"m"}""", "note", Unread, Unfit + ": note." },
        { Take, """{"name":"A","Note":"n"}""", "Note", Unread, Unfit + ": Note must be written note." },
        { Take, """{"name":"A","note":"n","Note":"m"}""", "Note", Unread, Unfit + ": Note." },
        { Take, """{"name":"A","lines":[{"AMOUNT":1}]}""", "lines[0].AMOUNT", Unread, Unfit + ": lines[0].AMOUNT must be written amount." },
        { Take, """{"name":"A","other":1}""", "other", Unread, Unfit + "." },
        { Take, """{"name":"A","it's":1}""", "['it's']", Unread, Unfit + "." },
        { Take, """{"name":"A","lines":[{"amount":1,"other":1}]}""", "lines[0].other", Unread, Unfit + "." },
        { Take, """{"name":"A","labels":{"en":5}}""", "labels.en", Unread, Unfit + "." },
        { Move, """{"name":"A","validFrom":"2026-11-01"}""", "place", Incomplete, Lacks + "place." },
        { Move, """{"name":null,"place":null,"validFrom":null}""", "name", Incomplete, Lacks + "name, validFrom." },
    };

    private static ScheduledStep Step(string command, string arguments) => new(command, JsonElement.Parse(arguments));

    private static CreateSchedule Create(string command, string arguments) => new(Guid.NewGuid(), Code, "Daily", [Step(command, arguments)], At17Berlin);

    /// <summary>The arguments as the input of the command itself.</summary>
    private static CommandReadResult OverRest(string command, string arguments) =>
        CommandReader.Read(Contracts.FindCommand(command)!, JsonElement.Parse(arguments.Insert(1, $"\"commandId\":\"{Guid.NewGuid()}\",")));

    /// <summary>What a schedule says of such a step: the code, the rule, the field and the catalogue's text.</summary>
    private static (string Code, string? Rule, string? Field, string Text) Refusal(string member, string rule, string text) => rule == Incomplete
        ? (ScheduleErrorCodes.StepInvalid, rule, "steps[0].arguments", text)
        : (ScheduleErrorCodes.InvalidArguments, rule, "steps[0].arguments" + (member.StartsWith('[') ? member : "." + member), text);

    private static (string Code, string? Rule, string? Field, string Text) Refusal(TypedError error) =>
        (error.Code, error.Rule, error.Field, Texts.Fill(error.Code, error.Args));

    [Theory]
    [MemberData(nameof(Refused))]
    public void X93_a_step_is_not_saved_with_what_rest_and_mcp_refuse(string command, string arguments, string member, string rule, string text)
    {
        // [SCENARIO] X93: schedule.create and schedule.update, simulated and executed; the saved schedule keeps its step.
        Assert.Equal(member, Assert.Single(OverRest(command, arguments).Errors).Field);
        var refusal = Refusal(member, rule, text);

        var create = Scenario.For(new SchedulerModule(), new ReadingToys()).When(Create(command, arguments)).ThenRefused(refusal.Code);
        Assert.Equal(refusal, Refusal(Assert.Single(create.Executed.Errors)));
        Assert.Null(create.Kernel.State<ScheduleState>(Record));

        var update = Scenario.For(new SchedulerModule(), new ReadingToys())
            .GivenExecuted(Create(Take, """{"name":"A"}"""))
            .When(new UpdateSchedule(Guid.NewGuid(), Code, "Daily", [Step(command, arguments)], At17Berlin))
            .ThenRefused(refusal.Code);
        Assert.Equal(refusal, Refusal(Assert.Single(update.Executed.Errors)));
        Assert.Equal("""{"name":"A"}""", Assert.Single(update.Kernel.State<ScheduleState>(Record)!.Steps).Arguments.GetRawText());
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task X93_a_step_saved_before_is_refused_when_it_is_due_and_the_work_queue_says_what_to_correct(string command, string arguments, string member, string rule, string text)
    {
        // [SCENARIO] X93, §8.4: the occurrence is recorded as refused, with the same error, and its command does not run.
        var (kernel, report) = await RunAsync(command, arguments);

        Assert.Equal((ScheduleRunOutcome.Refused, Refusal(member, rule, text)), (report.Outcome, Refusal(Assert.Single(report.Errors))));
        Assert.DoesNotContain(kernel.Log, e => e.Event is ReadingTaken);

        var scope = new ReadScope(TestContexts.Default.Tenant, TestContexts.Default.Company, kernel, kernel, kernel.Explainer());
        var item = Assert.Single(await new ScheduleQueueSource(Texts).ItemsAsync(scope, TestContext.Current.CancellationToken));
        Assert.Equal(("Schedule Daily did not run: " + text, "schedule.update"), (item.Title, item.Command));
    }

    [Theory]
    [InlineData(Take, """{"name":"A"}""")]
    [InlineData(Take, """{"name":"A","note":null,"lines":[]}""")]
    [InlineData(Take, """{"lines":[{"amount":0.10},{"amount":1.500}],"kind":"very-large","fee":1.00,"name":"A","note":"n"}""")]
    [InlineData(Move, """{"name":"A","place":null,"validFrom":"2026-11-01"}""")]
    public async Task X93_what_rest_and_mcp_take_is_saved_and_runs(string command, string arguments)
    {
        // [SCENARIO] X93: the command that runs is the one REST and MCP read from the same members.
        var expected = OverRest(command, arguments).Command;
        Assert.NotNull(expected);
        Assert.True(Scenario.For(new SchedulerModule(), new ReadingToys()).When(Create(command, arguments)).Executed.Committed);

        var (kernel, report) = await RunAsync(command, arguments);

        Assert.Equal((ScheduleRunOutcome.Succeeded, "[]"), (report.Outcome, KernelJson.Serialize(report.Errors)));
        Assert.Equal(ReadingTaken.By(expected), Assert.Single(kernel.Log.Select(e => e.Event).OfType<ReadingTaken>()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"day":"2020-01-01","keyHash":"x"}""")]
    [InlineData("""{"keyHash":null}""")]
    public async Task X93_what_the_steps_input_fills_may_be_given_and_is_written_over(string arguments)
    {
        // [SCENARIO] X93: also a member only the server fills; contracts C60 (f) is such a schedule.
        Assert.True(Scenario.For(new SchedulerModule(), new ReadingToys()).When(Create(Stamp, arguments)).Executed.Committed);

        var (kernel, report) = await RunAsync(Stamp, arguments, new StampInput("by the input"));

        Assert.Equal((ScheduleRunOutcome.Succeeded, "[]"), (report.Outcome, KernelJson.Serialize(report.Errors)));
        Assert.Equal(ReadingTaken.By(new StampReading(Guid.Empty, new DateOnly(2026, 11, 9), "by the input")), Assert.Single(kernel.Log.Select(e => e.Event).OfType<ReadingTaken>()));
    }

    [Fact]
    public async Task X93_what_a_step_says_of_a_member_only_the_server_fills_is_never_sent()
    {
        // [SCENARIO] X93: this input leaves the member as it gets it.
        var (kernel, report) = await RunAsync(Stamp, """{"keyHash":"x"}""", new StampInput(null));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(ReadingTaken.By(new StampReading(Guid.Empty, new DateOnly(2026, 11, 9))), Assert.Single(kernel.Log.Select(e => e.Event).OfType<ReadingTaken>()));
    }

    [Theory]
    [InlineData("{}", "day", Incomplete, "A step is missing a value its command requires: toy-reading.stamp needs day.")]
    [InlineData("""{"day":"2026-11-09","keyHash":"x"}""", "keyHash", "server-filled", "The arguments of a step do not fit its command toy-reading.stamp: keyHash.")]
    public async Task X93_without_an_input_the_step_is_refused_with_the_name_of_the_member_nobody_gives(string arguments, string member, string rule, string text)
    {
        // [SCENARIO] X93
        var (kernel, report) = await RunAsync(Stamp, arguments, input: null);

        Assert.Equal((ScheduleRunOutcome.Refused, Refusal(member, rule, text)), (report.Outcome, Refusal(Assert.Single(report.Errors))));
        Assert.DoesNotContain(kernel.Log, e => e.Event is ReadingTaken);
    }

    [Fact]
    public void X93_a_member_only_the_server_fills_is_refused_beside_one_the_input_fills()
    {
        // [SCENARIO] X93
        var error = Assert.Single(Scenario.For(new SchedulerModule(), new ReadingToys())
            .When(Create(Stamp, """{"keyHash":"x","seal":"x"}"""))
            .ThenRefused(ScheduleErrorCodes.InvalidArguments).Executed.Errors);

        Assert.Equal(("steps[0].arguments.seal", "server-filled"), (error.Field, error.Rule));
    }

    /// <summary>The first occurrence of a schedule stored with this step, whatever the kernel says of it when it is saved.</summary>
    private static async Task<(InMemoryKernel Kernel, ScheduleRunReport Report)> RunAsync(string command, string arguments, IScheduledInput? input = null)
    {
        var clock = new ManualClock(Monday10);
        var kernel = new InMemoryKernel(Catalog, clock);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(Create(Take, """{"name":"A"}"""))).Committed);
        kernel.SeedRecord(Record, kernel.State<ScheduleState>(Record)! with { Steps = [Step(command, arguments)] });

        clock.Now = new DateTimeOffset(2026, 11, 9, 16, 0, 30, TimeSpan.Zero);
        var runner = new ScheduleRunner(kernel, Catalog, kernel, kernel, new AllowAll(), clock, input is null ? null : [input]);
        return (kernel, Assert.Single(await runner.RunDueAsync(TestContexts.Default.Tenant, TestContext.Current.CancellationToken)));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Gives the day, and the key hash unless it is null.</summary>
    private sealed class StampInput(string? keyHash) : IScheduledInput
    {
        public string Command => Stamp;

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            var command = (StampReading)request.Command with { Day = request.OccurrenceDate };
            return Task.FromResult(new ScheduledInputResult(keyHash is null ? command : command with { KeyHash = keyHash }, []));
        }
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}

public enum ReadingKind
{
    Small,
    VeryLarge,
}

public sealed record ReadingLine([Scale(2)] decimal Amount);

[ContractName("toy-reading.take")]
[Label("en", "Take reading")]
[Label("et", "Võta näit")]
public sealed record TakeReading(
    Guid CommandId,
    string Name,
    [Scale(2)] decimal Fee = 0m,
    ReadingKind Kind = ReadingKind.Small,
    IReadOnlyList<ReadingLine>? Lines = null,
    string? Note = null,
    IReadOnlyDictionary<string, string>? Labels = null,
    [ServerFilled] string? KeyHash = null) : Command(CommandId);

/// <summary>A command with a required member that may be null.</summary>
[ContractName("toy-reading.move")]
[Label("en", "Move meter")]
[Label("et", "Paiguta arvesti")]
public sealed record MoveReading(Guid CommandId, string Name, string? Place, DateOnly ValidFrom) : Command(CommandId);

/// <summary>A command whose scheduled input fills the day and one of the two members only the server fills.</summary>
[ContractName("toy-reading.stamp")]
[Label("en", "Stamp reading")]
[Label("et", "Tembelda näit")]
public sealed record StampReading(Guid CommandId, DateOnly Day, [ServerFilled] string? KeyHash = null, [ServerFilled] string? Seal = null) : Command(CommandId);

/// <summary>What ran.</summary>
/// <param name="Command">The command's JSON, without the id of its occurrence.</param>
[ContractName("toy-reading.taken")]
public sealed record ReadingTaken(string Command) : Event
{
    public static ReadingTaken By(Command command) => new(KernelJson.Canonical(command with { CommandId = Guid.Empty }));
}

/// <summary>A command with amounts, an enum, a list and a member the server fills, one with a member that is null only when it says so, and one with a scheduled input.</summary>
public sealed class ReadingToys : IModule
{
    private static readonly StreamId Log = StreamId.For("toy-reading.log", "all");

    public string Name => "toy-reading";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Event<ReadingTaken>()
            .Projection<string>("toy-reading.log", (_, _) => "taken")
            .Handle<TakeReading>((c, _) => Decision.Emit(Log, ReadingTaken.By(c)))
            .Handle<MoveReading>((c, _) => Decision.Emit(Log, ReadingTaken.By(c)))
            .Handle<StampReading>((c, _) => Decision.Emit(Log, ReadingTaken.By(c)))
            .ScheduledInput<StampReading>(nameof(StampReading.Day), nameof(StampReading.KeyHash));
    }
}
