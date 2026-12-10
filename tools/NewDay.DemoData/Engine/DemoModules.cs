using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.DemoData;

/// <summary>
/// A building block of a scenario, or an add-on (<c>--modules</c>) (docs/specs/demo-data.md 4.2). It plans through its
/// <see cref="DemoModuleContext"/>; the engine gives the plans their ids, provenance and context and checks their actors.
/// </summary>
public interface IDemoModule
{
    /// <summary>The code, e.g. <c>toy-coffee</c>.</summary>
    string Code { get; }

    /// <summary>The version; a module that changes what it generates raises it.</summary>
    int Version { get; }

    /// <summary>The modules it depends on, as <c>code@version</c>; it runs after them.</summary>
    IReadOnlyList<string> DependsOn { get; }

    /// <summary>The lanes it plans into.</summary>
    IReadOnlyList<string> Lanes { get; }

    /// <summary>The actors of commands the table of 1.4 does not list; a listed command keeps its table actor.</summary>
    IReadOnlyDictionary<string, DemoActorRole> Actors { get; }

    /// <summary>Called once, in the setup stage, after the modules it depends on.</summary>
    /// <param name="context">The module's context.</param>
    void Setup(DemoModuleContext context);

    /// <summary>Called every calendar day from Start to Today, in dependency order.</summary>
    /// <param name="context">The module's context.</param>
    /// <param name="day">The day.</param>
    void PlanDay(DemoModuleContext context, DateOnly day);
}

/// <summary>A scenario: a code and a version and the modules it is built of (docs/specs/demo-data.md 4.2).</summary>
public interface IDemoScenario
{
    /// <summary>The code, e.g. <c>projects-company</c>.</summary>
    string Code { get; }

    /// <summary>The version.</summary>
    int Version { get; }

    /// <summary>The modules as <c>code@version</c>.</summary>
    IReadOnlyList<string> Modules { get; }
}

/// <summary>A customer or vendor the world knows.</summary>
/// <param name="Id">The party's id.</param>
/// <param name="Name">The party's name.</param>
public sealed record DemoParty(Guid Id, string Name);

/// <summary>The facts the modules publish, read by add-ons: the parties created so far and the calendar.</summary>
public sealed class DemoWorld
{
    private readonly List<DemoParty> _customers = [];
    private readonly List<DemoParty> _vendors = [];
    private readonly Func<DateOnly, bool> _workingDay;

    internal DemoWorld(Func<DateOnly, bool> workingDay) => _workingDay = workingDay;

    /// <summary>Every customer created so far (the internal one included), in creation order.</summary>
    public IReadOnlyList<DemoParty> Customers => _customers;

    /// <summary>Every vendor created so far, in creation order.</summary>
    public IReadOnlyList<DemoParty> Vendors => _vendors;

    /// <summary>Whether the day is a working day of the scenario's calendar (weekends and the pack's holidays are not).</summary>
    /// <param name="day">The day.</param>
    public bool IsWorkingDay(DateOnly day) => _workingDay(day);

    /// <summary>Takes the parties a committed plan created.</summary>
    internal void Take(DemoPlan plan)
    {
        foreach (var command in plan.Plan.Commands)
        {
            switch (command)
            {
                case CreateCustomer c:
                    _customers.Add(new DemoParty(c.CustomerId, c.Name));
                    break;
                case CreateVendor v:
                    _vendors.Add(new DemoParty(v.VendorId, v.Name));
                    break;
                default:
                    break;
            }
        }
    }
}

/// <summary>What the engine gives a module: its ids, random streams, the world, and the queue of its plans.</summary>
public sealed class DemoModuleContext
{
    private readonly DemoRun _run;
    private readonly IDemoModule _module;
    private readonly List<(DemoStage Stage, PlanDraft Draft)> _queued = [];
    private bool _setup;

    internal DemoModuleContext(DemoRun run, IDemoModule module, DemoWorld world)
    {
        _run = run;
        _module = module;
        World = world;
    }

    /// <summary>The module as <c>code@version</c>.</summary>
    public string Module => DemoCatalog.Name(_module);

    /// <summary>The run's seed.</summary>
    public long Seed => _run.Seed;

    /// <summary>The first business day.</summary>
    public DateOnly Start => _run.Start;

    /// <summary>The last business day.</summary>
    public DateOnly Today => _run.Today;

    /// <summary>The world.</summary>
    public DemoWorld World { get; }

    /// <summary>The id of a key in this module's scope (docs/specs/demo-data.md 2.1).</summary>
    /// <param name="key">The key, unique in the module.</param>
    public Guid Id(string key) => _run.Id(Module, key);

    /// <summary>The random stream <c>{code}/{stream}</c> of this run.</summary>
    /// <param name="stream">The stream's name.</param>
    public DemoRandom Random(string stream) => DemoRandom.For(_run.Seed, $"{_module.Code}/{stream}");

    /// <summary>
    /// Queues a plan for the current day (in <see cref="IDemoModule.Setup"/>: the setup stage). The engine builds the
    /// plan, its provenance (source <c>{scenario}@{version}/{code}/{activity}</c>), the plan id and the context, and checks
    /// the actor before sending (<c>demo.actor-not-allowed</c>, field the command). The commands keep their ids.
    /// </summary>
    /// <param name="key">The plan key, unique in the module.</param>
    /// <param name="lane">The lane.</param>
    /// <param name="stage">The stage (ignored in setup).</param>
    /// <param name="actor">The actor of every step.</param>
    /// <param name="activity">The activity of the source id.</param>
    /// <param name="reason">The reason; at most 300 characters are kept.</param>
    /// <param name="commands">The commands.</param>
    public void Plan(string key, string lane, DemoStage stage, DemoActorRole actor, string activity, string reason, IReadOnlyList<Command> commands)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(lane);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentNullException.ThrowIfNull(commands);
        var draft = new PlanDraft($"{_module.Code}/{key}", lane, actor, $"{_module.Code}/{activity}", reason.Length > 300 ? reason[..300] : reason, commands)
        {
            Module = Module,
            KeepIds = true,
            Actors = _module.Actors,
        };
        _queued.Add((_setup ? DemoStage.Setup : stage, draft));
    }

    /// <summary>Runs the module's setup and returns what it queued.</summary>
    internal IReadOnlyList<PlanDraft> RunSetup()
    {
        _setup = true;
        try
        {
            _module.Setup(this);
        }
        finally
        {
            _setup = false;
        }

        return Drain(_ => true);
    }

    /// <summary>Runs the module's day.</summary>
    internal void RunDay(DateOnly day) => _module.PlanDay(this, day);

    /// <summary>Takes the queued plans of a stage.</summary>
    internal IReadOnlyList<PlanDraft> Drain(DemoStage stage) => Drain(s => s == stage);

    private PlanDraft[] Drain(Func<DemoStage, bool> which)
    {
        var taken = _queued.Where(q => which(q.Stage)).Select(q => q.Draft).ToArray();
        _queued.RemoveAll(q => which(q.Stage));
        return taken;
    }
}

/// <summary>The scenarios and modules a run may use (docs/specs/demo-data.md 4.2). Immutable: <c>With</c> makes a new one.</summary>
public sealed class DemoCatalog
{
    private DemoCatalog(IReadOnlyList<IDemoModule> modules, IReadOnlyList<IDemoScenario> scenarios)
    {
        Modules = modules;
        Scenarios = scenarios;
    }

    /// <summary>
    /// <c>projects-company@2</c> (the latest, #508) and <c>projects-company@1</c>, which stays registered (4.2: old
    /// versions stay in the catalog), and their building blocks.
    /// </summary>
    public static DemoCatalog Default { get; } = new(
        ProjectsCompanyModules.All,
        [ProjectsCompanyModules.Scenario1, ProjectsCompanyModules.Scenario, ProjectsCompanyModules.TradingScenario, ProjectsCompanyModules.ManufacturingScenario]);

    /// <summary>The company name a scenario generates without <c>--company-name</c> (section 8, DD97).</summary>
    /// <param name="scenario">The scenario, <c>code@version</c> or a code.</param>
    public static string DefaultCompanyName(string scenario) =>
        scenario.StartsWith("trading-company", StringComparison.Ordinal) ? "Tähesaju Kontorikaup OÜ"
        : scenario.StartsWith("manufacturing-company", StringComparison.Ordinal) ? "Tähesaju Mööblitehas OÜ"
        : "Põhjatäht Konsultatsioonid OÜ";

    /// <summary>The modules.</summary>
    public IReadOnlyList<IDemoModule> Modules { get; }

    /// <summary>The scenarios.</summary>
    public IReadOnlyList<IDemoScenario> Scenarios { get; }

    /// <summary>A new catalog with the module added (registering is not validating).</summary>
    /// <param name="module">The module.</param>
    public DemoCatalog With(IDemoModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return new([.. Modules, module], Scenarios);
    }

    /// <summary>A new catalog with the scenario added.</summary>
    /// <param name="scenario">The scenario.</param>
    public DemoCatalog With(IDemoScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return new(Modules, [.. Scenarios, scenario]);
    }

    /// <summary>The scenario of a <c>code@version</c>.</summary>
    /// <param name="codeAtVersion">E.g. <c>projects-company@1</c>.</param>
    /// <exception cref="KeyNotFoundException">The catalog has no such scenario.</exception>
    public IDemoScenario Scenario(string codeAtVersion) =>
        FindScenario(codeAtVersion) ?? throw new KeyNotFoundException($"The catalog has no scenario {codeAtVersion}.");

    internal IDemoScenario? FindScenario(string codeAtVersion) =>
        Scenarios.LastOrDefault(s => Name(s.Code, s.Version) == codeAtVersion);

    /// <summary>The latest version of a scenario code; the code with <c>@1</c> when none (refused later).</summary>
    internal string Latest(string code) =>
        Scenarios.Where(s => s.Code == code).OrderByDescending(s => s.Version).Select(s => Name(s.Code, s.Version)).FirstOrDefault() ?? code + "@1";

    internal static string Name(IDemoModule module) => Name(module.Code, module.Version);

    internal static string Name(string code, int version) => string.Create(CultureInfo.InvariantCulture, $"{code}@{version}");

    /// <summary>
    /// The run's modules (the scenario's, then the add-ons), each after the modules it depends on: <c>demo.unknown-module</c>,
    /// <c>demo.duplicate-module</c>, <c>demo.unknown-dependency</c> or <c>demo.dependency-cycle</c> before anything is sent.
    /// </summary>
    internal (IReadOnlyList<IDemoModule> Scenario, IReadOnlyList<IDemoModule> AddOns, TypedError? Error) Resolve(IDemoScenario scenario, IReadOnlyList<string> addOns)
    {
        var chosen = new List<(IDemoModule Module, bool AddOn)>();
        foreach (var (name, addOn) in scenario.Modules.Select(m => (m, false)).Concat(addOns.Select(m => (m, true))))
        {
            if (Modules.LastOrDefault(m => Name(m) == name) is not { } module)
            {
                return ([], [], new TypedError(
                    "demo.unknown-module",
                    $"No module {name} is known; see the scenarios and modules the catalog has.",
                    addOn ? "--modules" : "--scenario",
                    "known-module",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["module"] = name }));
            }

            // A scenario's own module that is not one of the built-in blocks plans through its context, as an add-on does.
            chosen.Add((module, addOn || !ProjectsCompanyModules.IsBuiltIn(module)));
        }

        foreach (var group in chosen.GroupBy(c => c.Module.Code, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            return ([], [], new TypedError(
                "demo.duplicate-module",
                $"Two modules have the code {group.Key}; a run takes one version of each module.",
                group.Key,
                "one-version-per-module",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["modules"] = string.Join(", ", group.Select(g => Name(g.Module))) }));
        }

        var names = chosen.Select(c => Name(c.Module)).ToHashSet(StringComparer.Ordinal);

        // A built-in block's dependency on another built-in block is met by the version the scenario runs (#508: people
        // and projects have @1 and @2, the blocks that depend on them have one version). month-end@1's dependency on the
        // domain block is met by the run's domain block: projects in projects-company, trading in trading-company (4.2).
        var builtIn = chosen.Where(c => ProjectsCompanyModules.IsBuiltIn(c.Module)).ToDictionary(c => c.Module.Code, c => Name(c.Module), StringComparer.Ordinal);
        string Met(IDemoModule module, string dependency)
        {
            if (!ProjectsCompanyModules.IsBuiltIn(module) || names.Contains(dependency))
            {
                return dependency;
            }

            var code = dependency.Split('@')[0];
            return builtIn.TryGetValue(code, out var run) ? run
                : code == "projects" && builtIn.TryGetValue("trading", out var domain) ? domain
                : dependency;
        }

        chosen = [.. chosen.Select(c => (ProjectsCompanyModules.IsBuiltIn(c.Module) ? ProjectsCompanyModules.WithDependencies(c.Module, [.. c.Module.DependsOn.Select(d => Met(c.Module, d))]) : c.Module, c.AddOn))];
        foreach (var (module, _) in chosen)
        {
            if (module.DependsOn.FirstOrDefault(d => !names.Contains(d)) is { } missing)
            {
                return ([], [], new TypedError(
                    "demo.unknown-dependency",
                    $"{Name(module)} depends on {missing}, which is not in this run.",
                    Name(module),
                    "dependency-present",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["dependency"] = missing }));
            }
        }

        // Dependency order, stable: the scenario's modules first, then the add-ons as given.
        var ordered = new List<(IDemoModule Module, bool AddOn)>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        var pending = chosen.ToList();
        while (pending.Count > 0)
        {
            var next = pending.FirstOrDefault(p => p.Module.DependsOn.All(done.Contains));
            if (next.Module is null)
            {
                var stuck = pending[0].Module;
                return ([], [], new TypedError(
                    "demo.dependency-cycle",
                    $"The modules {string.Join(", ", pending.Select(p => Name(p.Module)))} depend on each other.",
                    Name(stuck),
                    "no-cycles",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["modules"] = string.Join(", ", pending.Select(p => Name(p.Module))) }));
            }

            ordered.Add(next);
            done.Add(Name(next.Module));
            pending.Remove(next);
        }

        return ([.. ordered.Where(o => !o.AddOn).Select(o => o.Module)], [.. ordered.Where(o => o.AddOn).Select(o => o.Module)], null);
    }
}

/// <summary>
/// The nine building blocks of <c>projects-company@2</c> (and of <c>@1</c>, which has <c>people@1</c> and
/// <c>projects@1</c>). The scenario's planner (<see cref="ProjectsCompany"/>) plans for all of them together and names
/// each plan's module; the modules themselves declare the code, version, dependencies and lanes, so add-ons can depend on
/// them and the catalog can be checked.
/// </summary>
internal static class ProjectsCompanyModules
{
    public const string Company = "company@1";
    public const string Parties = "parties@1";
    public const string People1 = "people@1";
    public const string Crm = "crm@1";
    public const string Projects1 = "projects@1";
    public const string Contracts = "contracts@1";
    public const string Bank = "bank@1";
    public const string Payroll = "payroll@1";
    public const string MonthEnd = "month-end@1";

    /// <summary>#508: the six resource roles (3.2).</summary>
    public const string People = "people@2";

    /// <summary>#508: the name override of the first time-and-materials project with billed time (3.x).</summary>
    public const string Projects = "projects@2";

    /// <summary>D2 (#583): items, stock, orders, returns and costing of the trading company (4).</summary>
    public const string Trading = "trading@1";

    /// <summary>D3 (#583): the plant, its master data, planning and production (4b); depends on <c>trading@1</c>.</summary>
    public const string Manufacturing = "manufacturing@1";

    public static IReadOnlyList<IDemoModule> All { get; } =
    [
        new BuiltIn("company", 1, [], ["setup"]),
        new BuiltIn("parties", 1, [Company], ["setup", "purchases"]),
        new BuiltIn("people", 1, [Company], ["setup", "close"]),
        new BuiltIn("people", 2, [Company], ["setup", "close"]),
        new BuiltIn("crm", 1, [Parties], ["crm"]),
        new BuiltIn("projects", 1, [Parties, People1], ["setup", "people/1", "people/2", "people/3", "people/4", "approve", "sales", "close"]),
        new BuiltIn("projects", 2, [Parties, People], ["setup", "people/1", "people/2", "people/3", "people/4", "approve", "sales", "close"]),
        new BuiltIn("contracts", 1, [Projects], ["sales"]),
        new BuiltIn("bank", 1, [Company, Parties], ["setup", "bank", "close"]),
        new BuiltIn("payroll", 1, [People, Bank], ["close"]),
        new BuiltIn("month-end", 1, [Projects, Bank, Payroll], ["close"]),
        new BuiltIn("trading", 1, [Parties, People], ["setup", "stock"]),
        new BuiltIn("manufacturing", 1, [Trading], ["setup", "stock"]),
    ];

    /// <summary>The scenario before #508: no resource roles, no name override.</summary>
    public static IDemoScenario Scenario1 { get; } = new BuiltInScenario(
        "projects-company", 1, [Company, Parties, People1, Crm, Projects1, Contracts, Bank, Payroll, MonthEnd]);

    public static IDemoScenario Scenario { get; } = new BuiltInScenario(
        "projects-company", 2, [Company, Parties, People, Crm, Projects, Contracts, Bank, Payroll, MonthEnd]);

    /// <summary>D2 (#583): the wholesaler of 4, without crm, projects or contracts (decision 30).</summary>
    public static IDemoScenario TradingScenario { get; } = new BuiltInScenario(
        "trading-company", 1, [Company, Parties, People, Trading, Bank, Payroll, MonthEnd]);

    /// <summary>D3 (#583): the furniture maker of 4b, <c>manufacturing@1</c> after <c>trading@1</c>.</summary>
    public static IDemoScenario ManufacturingScenario { get; } = new BuiltInScenario(
        "manufacturing-company", 1, [Company, Parties, People, Trading, Manufacturing, Bank, Payroll, MonthEnd]);

    /// <summary>The same built-in block with the dependencies the run meets it with.</summary>
    public static IDemoModule WithDependencies(IDemoModule module, IReadOnlyList<string> dependsOn) =>
        module is BuiltIn b ? new BuiltIn(b.Code, b.Version, dependsOn, b.Lanes) : module;

    /// <summary>The module a plan of the scenario's planner belongs to, from its key and activity and the run's versions of people and projects.</summary>
    public static string Of(string key, string activity, string people, string projects) => activity switch
    {
        "setup?manifest" => Company,
        "setup" => key switch
        {
            "setup/bank" => Bank,
            "setup/people" or "setup/roles" => people,
            "setup/internal" or "setup/customers" or "setup/vendors" or "setup/checks" or "setup/confirm" => Parties,
            "setup/work" => projects,
            _ => Company,
        },
        "bank" or "rates" => Bank,
        "people" => people,
        "purchases" => Parties,
        "crm" => Crm,
        "time" or "approvals" or "sales" or "wip" => projects,
        "contracts" => Contracts,
        "payroll" => Payroll,
        _ => MonthEnd,
    };

    /// <summary>Whether the module is one of the nine blocks <see cref="ProjectsCompany"/> plans for.</summary>
    public static bool IsBuiltIn(IDemoModule module) => module is BuiltIn;

    private sealed class BuiltIn(string code, int version, IReadOnlyList<string> dependsOn, IReadOnlyList<string> lanes) : IDemoModule
    {
        public string Code { get; } = code;

        public int Version { get; } = version;

        public IReadOnlyList<string> DependsOn { get; } = dependsOn;

        public IReadOnlyList<string> Lanes { get; } = lanes;

        public IReadOnlyDictionary<string, DemoActorRole> Actors { get; } = new Dictionary<string, DemoActorRole>();

        // The scenario's planner plans for this module (see the class summary).
        public void Setup(DemoModuleContext context)
        {
        }

        public void PlanDay(DemoModuleContext context, DateOnly day)
        {
        }
    }

    private sealed record BuiltInScenario(string Code, int Version, IReadOnlyList<string> Modules) : IDemoScenario;
}
