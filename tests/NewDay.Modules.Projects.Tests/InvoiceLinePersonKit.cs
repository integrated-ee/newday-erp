using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// The givens of docs/specs/invoice-line-person-names.md (#508) on top of the services givens (<see cref="ProjectsTestData"/>):
/// roles ANALYST "Analüütik" and DEV "Arendaja", R1 with ANALYST and R2 with DEV, project APP-2 with entry E9, person Ann and
/// agent Bot giving the reason "privacy policy", and the line-text table of "invoice WEB-1" by effective value.
/// </summary>
public static class Il
{
    public const string RoleAnalyst = "ANALYST";

    public const string AnalystName = "Analüütik";

    public const string RoleDev = "DEV";

    public const string DevName = "Arendaja";

    public const string App2 = "APP-2";

    public static readonly Guid E9 = new("00000000-0000-4000-8000-0000000e0009");

    public const string Reason = "privacy policy";

    public const string Slot = ProjectSlots.InvoiceLineTextSlot;

    /// <summary>Person Ann (the spec's actor), giving the reason "privacy policy".</summary>
    public static CommandContext Ann => TestContexts.Default with { Actor = new Actor("ann", ActorKind.Person), Provenance = new Provenance(Reason) };

    /// <summary>Agent Bot acting for Ann, giving the same reason.</summary>
    public static CommandContext Bot => TestContexts.Default with
    {
        Actor = new Actor("bot", ActorKind.Agent),
        OnBehalfOf = new Actor("ann", ActorKind.Person),
        Provenance = new Provenance(Reason),
    };

    public static CreateResourceRole Analyst() => new(Id(), RoleAnalyst, AnalystName);

    public static CreateResourceRole DevRole() => new(Id(), RoleDev, DevName);

    public static UpdateResource GiveRole(Guid resource, string? role) => new(Id(), resource, RoleCode: Optional.Of(role));

    /// <summary>Roles ANALYST and DEV; R1 gets ANALYST and R2 DEV (unless <paramref name="r2Role"/> is false).</summary>
    public static Command[] Roles(bool r2Role = true) =>
        r2Role
            ? [Analyst(), DevRole(), GiveRole(R1, RoleAnalyst), GiveRole(R2, RoleDev)]
            : [Analyst(), DevRole(), GiveRole(R1, RoleAnalyst)];

    public static SetProjectBillingSettings Settings(InvoiceLinePerson value) => new(Id(), value);

    public static SetProjectInvoiceLinePerson Override(string project, InvoiceLinePerson? value, long? expectedVersion = null) => new(Id(), project, value, expectedVersion);

    /// <summary>APP-2: customer C, time and materials like WEB-1, with E9 (R2, DEV task, 2 Nov, 4 h "API design" at 65.00) approved.</summary>
    public static Command[] App2WithE9() =>
    [
        NewWeb1(code: App2),
        Time(E9, R2, Dev, Nov2, 4m, "API design", project: App2),
        Approve(E9),
    ];

    /// <summary>
    /// A kernel with the services givens, the month approved on WEB-1, the roles (<see cref="Roles"/>), and the company
    /// setting <paramref name="company"/> set by Ann when given; then <paramref name="more"/>, each as Ann.
    /// </summary>
    public static InMemoryKernel Kernel(InvoiceLinePerson? company = null, bool r2Role = true, params Command[] more) =>
        Kernel(AllModules(), company, r2Role, more);

    public static InMemoryKernel Kernel(IModule[] modules, InvoiceLinePerson? company, bool r2Role, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. Roles(r2Role)]);
        if (company is { } value)
        {
            Given(kernel, Ann, Settings(value));
        }

        Given(kernel, Ann, more);
        return kernel;
    }

    /// <summary>Invoice WEB-1: up to 30 Nov, posting 30 Nov (services J32).</summary>
    public static InvoiceProjectTimeAndExpenses InvoiceWeb1(Guid? commandId = null) => InvoiceTm(Nov30, Nov30, commandId: commandId);

    public static InvoiceProjectTimeAndExpenses InvoiceApp2(Guid? commandId = null) => InvoiceTm(Nov30, Nov30, project: App2, commandId: commandId);

    // ---- the line texts of "invoice WEB-1" (Givens table), as (description, personText.text) ----------------------------

    public static readonly (string Description, string? Person)[] NoneColumn =
    [
        ("2026-11-02 Requirements workshop", null),
        ("2026-11-02 Taxi to client", null),
        ("2026-11-03 Checkout page", null),
        ("2026-11-04 Checkout page", null),
    ];

    public static readonly (string Description, string? Person)[] RoleColumn =
    [
        ("2026-11-02 Analüütik: Requirements workshop", null),
        ("2026-11-02 Taxi to client", null),
        ("2026-11-03 Arendaja: Checkout page", null),
        ("2026-11-04 Arendaja: Checkout page", null),
    ];

    public static readonly (string Description, string? Person)[] NameColumn =
    [
        ("2026-11-02 Analüütik: Requirements workshop", "2026-11-02 Mari Maasikas: Requirements workshop"),
        ("2026-11-02 Taxi to client", null),
        ("2026-11-03 Arendaja: Checkout page", "2026-11-03 Jaan Tamm: Checkout page"),
        ("2026-11-04 Arendaja: Checkout page", "2026-11-04 Jaan Tamm: Checkout page"),
    ];

    /// <summary>What the SI-1 record, PDF model and BT-153 show under <c>name</c> (IL13c).</summary>
    public static readonly string[] NameDisplay =
    [
        "2026-11-02 Mari Maasikas: Requirements workshop",
        "2026-11-02 Taxi to client",
        "2026-11-03 Jaan Tamm: Checkout page",
        "2026-11-04 Jaan Tamm: Checkout page",
    ];

    /// <summary>The subjects of the person texts under <c>name</c>: E1 R1, X1 none, E2 and E3 R2.</summary>
    public static readonly Guid?[] NameSubjects = [R1, null, R2, R2];

    public static (string Description, string? Person)[] Texts(IEnumerable<PostedSalesLine> lines) =>
        [.. lines.Select(l => (l.Description, l.PersonText?.Text))];

    public static (string Description, string? Person)[] Texts(IEnumerable<SalesLine> lines) =>
        [.. lines.Select(l => (l.Description, l.PersonText?.Text))];

    /// <summary>Fails unless every person text is ("resource", subject, …) as <paramref name="subjects"/> says, in line order.</summary>
    public static void AssertSubjects(IReadOnlyList<PostedSalesLine> lines, IReadOnlyList<Guid?> subjects)
    {
        Assert.Equal(subjects.Count, lines.Count);
        for (var i = 0; i < lines.Count; i++)
        {
            if (subjects[i] is { } subject)
            {
                Assert.NotNull(lines[i].PersonText);
                Assert.Equal((ProjectReadNames.Resource, subject), (lines[i].PersonText!.SubjectKind, lines[i].PersonText!.SubjectId));
            }
            else
            {
                Assert.Null(lines[i].PersonText);
            }
        }
    }

    /// <summary>The one <c>project.billing-requested</c> of a plan.</summary>
    public static ProjectBillingRequested Request(ExecutionResult result) => Assert.Single(Events<ProjectBillingRequested>(result));

    /// <summary>The step of a plan whose command is <typeparamref name="TCommand"/>.</summary>
    public static StepResult Step<TCommand>(ExecutionResult result)
        where TCommand : Command => Assert.Single(result.Steps, s => s.Command is TCommand);

    /// <summary>The streams a step read, as text.</summary>
    public static string[] ReadStreams(StepResult step) => [.. step.Reads.Select(r => r.Stream.ToString()).Distinct()];

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Everything a plan could have written: events, journal, record versions, numbers and the audit trail.</summary>
    public static string Everything(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        Numbers = kernel.NumberSeries(),
    });

    /// <summary>What simulate and execute must agree on (as the scenario DSL compares them).</summary>
    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        errors = s.Errors,
        warnings = s.Warnings,
        reads = s.Reads.Select(r => r.ToString()).ToArray(),
    }).ToArray());

    /// <summary>The kernel's streams, record versions, journal, numbers and audit: what a simulation must not change.</summary>
    public static string State(InMemoryKernel kernel) => Json(new
    {
        Streams = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version }).ToArray(),
        All = Everything(kernel),
    });

    /// <summary>
    /// Simulates <paramref name="command"/>, checks the simulation changed nothing, executes it and checks both agree
    /// (design rule 3, IL33). Returns both results.
    /// </summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) SimulateThenExecute(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var before = State(kernel);
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(before, State(kernel));
        var executed = kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Describe(simulated), Describe(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates and executes; the plan must commit.</summary>
    public static ExecutionResult Bill(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var (_, executed) = SimulateThenExecute(kernel, context ?? Ann, command);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>30 Nov 2026, 09:00 UTC: the clock of the givens.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    /// <summary>1 Feb 2027, 09:00 UTC: an erasure during SI-1's retention (IL21).</summary>
    public static readonly DateTimeOffset Feb2027 = new(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// As <see cref="Kernel(InvoiceLinePerson?, bool, Command[])"/>, on a kernel with personal-data keys, an erasure log
    /// and <paramref name="clock"/>, so subjects can be erased and exported (personal-data spec).
    /// </summary>
    public static InMemoryKernel Erasable(IlClock clock, IModule[] modules, InvoiceLinePerson? company = null, bool r2Role = true, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. Roles(r2Role)]);
        if (company is { } value)
        {
            Given(kernel, Ann, Settings(value));
        }

        Given(kernel, Ann, more);
        return kernel;
    }

    /// <summary>A data protection officer (a person) signed in now, giving a reason.</summary>
    public static CommandContext Dpo(IlClock clock) => TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    /// <summary><c>person-data.erase</c> of resource <paramref name="resource"/>.</summary>
    public static ErasePersonalData EraseResource(Guid resource) => new(Id(), [new PersonalDataSubjectRef(ProjectReadNames.Resource, resource)]);

    /// <summary>Erases <paramref name="resource"/> now; must commit.</summary>
    public static PersonalDataErased Erase(InMemoryKernel kernel, IlClock clock, Guid resource)
    {
        var result = kernel.Execute(Dpo(clock), CommandPlan.Of(EraseResource(resource)));
        Assert.True(result.Committed, $"person-data.erase must commit, but got {Json(result.Errors)}");
        return Assert.IsType<PersonalDataErased>(Assert.Single(result.Events).Event);
    }
}

/// <summary>A settable clock.</summary>
public sealed class IlClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}
