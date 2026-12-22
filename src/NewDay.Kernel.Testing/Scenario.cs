using System.Text.Json;

namespace NewDay.Kernel.Testing;

/// <summary>Contexts for tests: a fixed tenant, company and actor.</summary>
public static class TestContexts
{
    /// <summary>The reason the shared test contexts give (spec docs/specs/provenance-and-activity-log.md, open question 7).</summary>
    public const string Reason = "test";

    /// <summary>
    /// A person in a fixed tenant and company, giving the reason <see cref="Reason"/>: agents and commands marked
    /// <see cref="RequiresReasonAttribute"/> need one (#368). A test of behaviour without a reason builds its own context
    /// (<see cref="WithoutReason"/>).
    /// </summary>
    public static CommandContext Default { get; } = new(
        new TenantId(new Guid("00000000-0000-0000-0000-0000000000a1")),
        new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c1")),
        new Actor("test-user", ActorKind.Person),
        Provenance: new Provenance(Reason));

    /// <summary>The context without any provenance: for tests of what happens when no reason is given.</summary>
    /// <param name="context">The context; null for <see cref="Default"/>.</param>
    public static CommandContext WithoutReason(CommandContext? context = null) => (context ?? Default) with { Provenance = null };

    /// <summary>
    /// The person of <see cref="Default"/> signed in at <paramref name="at"/>, for commands that need a recent sign-in
    /// (step-up); pass the kernel's clock (<see cref="InMemoryKernel.UtcNow"/>).
    /// </summary>
    /// <param name="at">The sign-in time.</param>
    /// <param name="context">The context to sign in; null for <see cref="Default"/>.</param>
    public static CommandContext SignedIn(DateTimeOffset at, CommandContext? context = null) => (context ?? Default) with { SignedInAt = at };

    /// <summary>The person of <see cref="Default"/> signed in now by the system clock (kernels without their own clock).</summary>
    public static CommandContext SignedInNow => SignedIn(DateTimeOffset.UtcNow);

    /// <summary>An agent acting for the person of <see cref="Default"/>, in the same tenant and company, giving the reason <see cref="Reason"/>.</summary>
    public static CommandContext AgentForUser { get; } = Default with
    {
        Actor = new Actor("test-agent", ActorKind.Agent),
        OnBehalfOf = new Actor("test-user", ActorKind.Person),
    };
}

/// <summary>
/// The given/when/then DSL for module tests. Each <see cref="When(Command[])"/> builds a fresh
/// <see cref="InMemoryKernel"/>, applies the givens, then <b>simulates and executes</b> the plan and
/// fails if the two disagree or if the simulation changed anything (design rule 3), so every scenario
/// also proves its command can be simulated.
/// <code>
/// Scenario.For(new FinanceModule())
///     .Given(account, new AccountOpened("1200", "Receivables"))
///     .GivenNumberSeries("sales-invoice", "SI-", 6)
///     .When(new PostInvoice(id, ...))
///     .ThenEvents(new InvoicePosted("SI-000001", ...))
///     .ThenLines(("1200", 120m), ("3000", -100m), ("2400", -20m));
/// </code>
/// Assertions throw <see cref="ScenarioFailedException"/>, which any test framework reports as a failure.
/// </summary>
public sealed class Scenario
{
    private readonly IModule[] _modules;
    private readonly List<Action<InMemoryKernel, CommandContext>> _givens = [];
    private CommandContext _context = TestContexts.Default;

    private Scenario(IModule[] modules) => _modules = modules;

    /// <summary>Starts a scenario with these modules installed.</summary>
    /// <param name="modules">The modules, in hook order.</param>
    public static Scenario For(params IModule[] modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _ = ModuleCatalog.Build(modules); // fail fast on bad registrations
        return new Scenario(modules);
    }

    /// <summary>Given these events already happened in a stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="events">The events, in order.</param>
    public Scenario Given(StreamId stream, params Event[] events)
    {
        _givens.Add((k, _) => k.Seed(stream, events));
        return this;
    }

    /// <summary>Given a number series exists.</summary>
    /// <param name="code">The series code.</param>
    /// <param name="prefix">Text before the sequence.</param>
    /// <param name="width">Zero-padding width; 0 for none.</param>
    /// <param name="lastSequence">The last sequence already used.</param>
    public Scenario GivenNumberSeries(string code, string prefix = "", int width = 0, long lastSequence = 0)
    {
        _givens.Add((k, context) => k.DefineNumberSeries(new NumberSeriesDefinition(code, prefix, width), lastSequence, context.Company));
        return this;
    }

    /// <summary>Given these commands already executed, each as its own plan; each must succeed.</summary>
    /// <param name="commands">The commands, in order.</param>
    public Scenario GivenExecuted(params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var command in commands)
        {
            _givens.Add((k, context) =>
            {
                var result = k.Execute(context, CommandPlan.Of(command));
                if (!result.Succeeded)
                {
                    throw new ScenarioFailedException($"Given command {command.GetType().Name} was refused: {ResultText.Errors(result)}");
                }
            });
        }

        return this;
    }

    /// <summary>Given these commands committed, each as its own plan, run as <paramref name="context"/> whatever <see cref="As"/> sets later.</summary>
    /// <param name="context">The context the givens run in.</param>
    /// <param name="commands">The commands.</param>
    public Scenario GivenExecutedAs(CommandContext context, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var command in commands)
        {
            _givens.Add((k, _) =>
            {
                var result = k.Execute(context, CommandPlan.Of(command));
                if (!result.Succeeded)
                {
                    throw new ScenarioFailedException($"Given command {command.GetType().Name} was refused: {ResultText.Errors(result)}");
                }
            });
        }

        return this;
    }

    /// <summary>Runs the givens and the plan as another tenant, company or actor.</summary>
    /// <param name="context">The context.</param>
    public Scenario As(CommandContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        return this;
    }

    /// <summary>When these commands run as one plan.</summary>
    /// <param name="commands">The commands, in order.</param>
    public ScenarioResult When(params Command[] commands) => When(CommandPlan.Of(commands));

    /// <summary>When this plan runs.</summary>
    /// <param name="plan">The plan.</param>
    public ScenarioResult When(CommandPlan plan)
    {
        var kernel = new InMemoryKernel(_modules);
        foreach (var given in _givens)
        {
            given(kernel, _context);
        }

        var (simulated, executed) = SimulateThenExecute(kernel, _context, plan);
        return new ScenarioResult(kernel, simulated, executed);
    }

    /// <summary>Simulates, checks nothing changed, executes, and checks both results agree.</summary>
    internal static (ExecutionResult Simulated, ExecutionResult Executed) SimulateThenExecute(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var before = ResultText.KernelState(kernel);
        var simulated = kernel.Simulate(context, plan);
        if (ResultText.KernelState(kernel) != before)
        {
            throw new ScenarioFailedException("Simulation changed the kernel's state; simulate must never commit.");
        }

        var executed = kernel.Execute(context, plan);
        var s = ResultText.Describe(simulated);
        var e = ResultText.Describe(executed);
        if (s != e)
        {
            throw new ScenarioFailedException($"Simulate and execute disagree.{Environment.NewLine}Simulated: {s}{Environment.NewLine}Executed:  {e}");
        }

        return (simulated, executed);
    }
}

/// <summary>The outcome of a scenario's <c>When</c>; chain <c>Then…</c> assertions on it.</summary>
public sealed class ScenarioResult
{
    internal ScenarioResult(InMemoryKernel kernel, ExecutionResult simulated, ExecutionResult executed)
    {
        Kernel = kernel;
        Simulated = simulated;
        Executed = executed;
    }

    /// <summary>The kernel after execution, for custom assertions.</summary>
    public InMemoryKernel Kernel { get; }

    /// <summary>The simulation's result.</summary>
    public ExecutionResult Simulated { get; }

    /// <summary>The execution's result.</summary>
    public ExecutionResult Executed { get; }

    /// <summary>Then the plan succeeded and emitted exactly these events, in order (compared as JSON).</summary>
    /// <param name="expected">The events.</param>
    public ScenarioResult ThenEvents(params Event[] expected)
    {
        EnsureSucceeded();
        return Compare("events", expected, Executed.Events.Select(e => e.Event).ToArray());
    }

    /// <summary>Then the plan succeeded and emitted exactly these events to <paramref name="stream"/>, in order.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="expected">The events.</param>
    public ScenarioResult ThenEventsIn(StreamId stream, params Event[] expected)
    {
        EnsureSucceeded();
        return Compare($"events in {stream}", expected, Executed.Events.Where(e => e.Stream == stream).Select(e => e.Event).ToArray());
    }

    /// <summary>Then the plan succeeded and emitted no events.</summary>
    public ScenarioResult ThenNoEvents() => ThenEvents();

    /// <summary>Then the plan succeeded and posted exactly these entries (compared as JSON).</summary>
    /// <param name="expected">The entries.</param>
    public ScenarioResult ThenJournal(params JournalEntry[] expected)
    {
        EnsureSucceeded();
        return Compare("journal entries", expected, Executed.JournalEntries.ToArray());
    }

    /// <summary>Then the plan succeeded and its journal lines, across all entries and in order, have these accounts and amounts (debit positive).</summary>
    /// <param name="expected">Account and amount per line.</param>
    public ScenarioResult ThenLines(params (string Account, decimal Amount)[] expected)
    {
        EnsureSucceeded();
        var actual = Executed.JournalEntries.SelectMany(e => e.Lines).Select(l => new { l.Account, l.Amount.Amount }).ToArray();
        return Compare("journal lines", expected.Select(x => new { x.Account, x.Amount }).ToArray(), actual);
    }

    /// <summary>Then the plan succeeded and drew exactly these numbers, in order.</summary>
    /// <param name="expected">Formatted numbers.</param>
    public ScenarioResult ThenNumbers(params string[] expected)
    {
        EnsureSucceeded();
        return Compare("numbers", expected, Executed.Numbers.Select(n => n.Value).ToArray());
    }

    /// <summary>Then the plan was refused with an error of this code (and field, when given), and nothing committed.</summary>
    /// <param name="code">The expected error code.</param>
    /// <param name="field">The expected field, or null to ignore it.</param>
    public ScenarioResult ThenRefused(string code, string? field = null)
    {
        if (Executed.Succeeded || Executed.Committed)
        {
            throw new ScenarioFailedException($"Expected refusal '{code}', but the plan succeeded with events {ResultText.Json(Executed.Events.Select(e => e.Event).ToArray())}.");
        }

        if (!Executed.Errors.Any(e => e.Code == code && (field is null || e.Field == field)))
        {
            throw new ScenarioFailedException($"Expected error '{code}'{(field is null ? "" : $" on '{field}'")}, got {ResultText.Errors(Executed)}.");
        }

        return this;
    }

    /// <summary>Then a stream's state equals <paramref name="expected"/> (compared as JSON).</summary>
    /// <typeparam name="TState">The state type.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="expected">The expected state; null for "no events".</param>
    public ScenarioResult ThenState<TState>(StreamId stream, TState? expected)
        where TState : class => Compare($"state of {stream}", expected, Kernel.State<TState>(stream));

    /// <summary>Then every committed entry balances and the trial balance is zero.</summary>
    public ScenarioResult ThenLedgerBalances()
    {
        LedgerAssert.Balanced(Kernel);
        return this;
    }

    private void EnsureSucceeded()
    {
        if (!Executed.Succeeded)
        {
            throw new ScenarioFailedException($"The plan was refused: {ResultText.Errors(Executed)}");
        }
    }

    private ScenarioResult Compare(string what, object? expected, object? actual)
    {
        var e = ResultText.Json(expected);
        var a = ResultText.Json(actual);
        return e == a ? this : throw new ScenarioFailedException($"Unexpected {what}.{Environment.NewLine}Expected: {e}{Environment.NewLine}Actual:   {a}");
    }
}

/// <summary>A scenario assertion failed.</summary>
public sealed class ScenarioFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ScenarioFailedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What differed.</param>
    public ScenarioFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What differed.</param>
    /// <param name="innerException">The cause.</param>
    public ScenarioFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Text forms of results for comparison and messages.</summary>
internal static class ResultText
{
    public static string Json(object? value) => KernelJson.Canonical(value);

    public static string Errors(ExecutionResult result) => Json(result.Errors);

    /// <summary>Everything about a result except its mode and commit flag: what simulate and execute must agree on.</summary>
    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
        warnings = s.Warnings,
        reads = s.Reads.Select(r => r.ToString()).ToArray(),
    }).ToArray());

    public static string KernelState(InMemoryKernel kernel)
    {
        try
        {
            return KernelStateText(kernel);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new ScenarioFailedException(
                "A stream state cannot be serialized with KernelJson; state types must be immutable records System.Text.Json can write (the PostgreSQL kernel stores them).", e);
        }
    }

    private static string KernelStateText(InMemoryKernel kernel) =>
        JsonSerializer.Serialize(new
        {
            log = kernel.Log.Count,
            journal = kernel.Journal.Count,
            audit = kernel.Audit.Count,
            records = kernel.RecordVersions.Count,
            numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
            streams = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key}@{s.Value.Version}={Json(s.Value.State)}").ToArray(),
        });
}
