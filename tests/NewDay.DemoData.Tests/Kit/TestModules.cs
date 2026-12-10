using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Purchasing;

namespace NewDay.DemoData.Tests;

/// <summary>A scenario defined by a test (DD21's <c>projects-company@3</c>, DD77's version with a late callback; #508 made @2 the shipped one).</summary>
internal sealed record TestScenario(string Code, int Version, IReadOnlyList<string> Modules) : IDemoScenario
{
    /// <summary>The modules of <c>projects-company@2</c> as the default catalog has them, plus <paramref name="extra"/>.</summary>
    public static TestScenario LikeProjectsCompany(string code, int version, params string[] extra) =>
        new(code, version, [.. DemoCatalog.Default.Scenario("projects-company@2").Modules, .. extra]);
}

/// <summary>A module that plans nothing, for the catalog's own rules (DD71).</summary>
internal class EmptyModule(string code, int version, params string[] dependsOn) : IDemoModule
{
    public string Code { get; } = code;

    public int Version { get; } = version;

    public IReadOnlyList<string> DependsOn { get; } = dependsOn;

    public virtual IReadOnlyList<string> Lanes { get; } = [code];

    public virtual IReadOnlyDictionary<string, DemoActorRole> Actors { get; } = new Dictionary<string, DemoActorRole>();

    public virtual void Setup(DemoModuleContext context)
    {
    }

    public virtual void PlanDay(DemoModuleContext context, DateOnly day)
    {
    }
}

/// <summary>
/// DD70's add-on <c>toy-coffee@1</c>, after <c>projects@2</c>: in setup a dimension <c>TOYCOFFEE</c> with one value per
/// customer the world knows then; on each month's first working day a value <c>M{yyyyMM}</c>. It declares the actor of
/// the two dimension commands, which the table of 1.4 does not list (SCENARIOS.md, choice 3).
/// </summary>
internal sealed class ToyCoffeeModule() : EmptyModule("toy-coffee", 1, "projects@2")
{
    public const string Dimension = "TOYCOFFEE";

    private readonly List<DemoParty> _customers = [];
    private readonly List<string> _months = [];

    public IReadOnlyList<DemoParty> CustomersAtSetup => _customers;

    public IReadOnlyList<string> MonthValues => _months;

    public override IReadOnlyDictionary<string, DemoActorRole> Actors { get; } = new Dictionary<string, DemoActorRole>
    {
        ["dimension.create"] = DemoActorRole.Owner,
        ["dimension.create-value"] = DemoActorRole.Owner,
    };

    public static string CustomerValue(int index) => $"C{index:D4}";

    public override void Setup(DemoModuleContext context)
    {
        _customers.Clear();
        _customers.AddRange(context.World.Customers);
        List<Command> commands = [new CreateDimension(context.Id("dimension"), Dimension, "Coffee preference")];
        commands.AddRange(_customers.Select((c, i) => new CreateDimensionValue(context.Id($"customer/{c.Id:N}"), Dimension, CustomerValue(i + 1), c.Name.Length > 50 ? c.Name[..50] : c.Name)));
        context.Plan("setup", "toy-coffee", DemoStage.Setup, DemoActorRole.Owner, "setup", "Coffee preferences of our customers", commands);
    }

    public override void PlanDay(DemoModuleContext context, DateOnly day)
    {
        var first = new DateOnly(day.Year, day.Month, 1);
        while (!context.World.IsWorkingDay(first))
        {
            first = first.AddDays(1);
        }

        if (day != first)
        {
            return;
        }

        var code = $"M{day:yyyyMM}";
        _months.Add(code);
        context.Plan($"month/{day:yyyyMM}", "toy-coffee", DemoStage.Business, DemoActorRole.Owner, "monthly", $"Coffee order of {day:MMM yyyy}", [new CreateDimensionValue(context.Id($"month/{day:yyyyMM}"), Dimension, code, $"Coffee {day:yyyy-MM}")]);
    }
}

/// <summary>DD72: a module that sends <c>journal.post</c> as the agent on 15 Oct 2026; the table gives it to the accountant.</summary>
internal sealed class AgentJournalModule() : EmptyModule("agent-journal", 1, "projects@2")
{
    public static readonly DateOnly Day = new(2026, 10, 15);

    public Guid? PlannedCommand { get; private set; }

    public override void PlanDay(DemoModuleContext context, DateOnly day)
    {
        if (day != Day)
        {
            return;
        }

        var command = new PostJournal(context.Id("journal"), day, "Coffee machine", []);
        PlannedCommand = command.CommandId;
        context.Plan("journal", "agent-journal", DemoStage.Business, DemoActorRole.Agent, "journal", "Coffee machine bought", [command]);
    }
}

/// <summary>
/// DD77's addition: in the run's second month (first working day of October 2026 for the small run) the accountant sets
/// a setup vendor's callback phone, a command that needs a sign-in within 15 minutes.
/// </summary>
internal sealed class LateCallbackModule() : EmptyModule("late-callback", 1, "parties@1")
{
    public static readonly DateOnly Day = new(2026, 10, 1);

    public Guid? PlannedCommand { get; private set; }

    public override void PlanDay(DemoModuleContext context, DateOnly day)
    {
        if (day != Day)
        {
            return;
        }

        var vendor = context.World.Vendors[0];
        var command = new SetVendorCallbackPhone(context.Id("callback"), vendor.Id, "+999 0000 0077");
        PlannedCommand = command.CommandId;
        context.Plan("callback", "late-callback", DemoStage.Business, DemoActorRole.Accountant, "callback", "New callback number after the vendor's office moved", [command]);
    }
}
