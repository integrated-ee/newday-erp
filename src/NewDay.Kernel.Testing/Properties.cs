using CsCheck;

namespace NewDay.Kernel.Testing;

/// <summary>
/// Property-test helpers built on CsCheck (Apache-2.0): generate random command sequences, run them
/// through an <see cref="InMemoryKernel"/>, and check the invariants every module must keep.
/// On failure CsCheck shrinks to a small failing sequence and prints a seed to reproduce it.
/// </summary>
public static class KernelProperties
{
    /// <summary>
    /// Random sequences of 1 to <paramref name="maxLength"/> plans, each of 1 to <paramref name="maxPlanSize"/>
    /// commands drawn from <paramref name="command"/>.
    /// </summary>
    /// <param name="command">A generator for one command; give it a small key space so commands touch the same streams.</param>
    /// <param name="maxLength">The most plans in a sequence.</param>
    /// <param name="maxPlanSize">The most commands in one plan; 1 runs every command on its own.</param>
    public static Gen<Command[][]> Sequences(Gen<Command> command, int maxLength = 25, int maxPlanSize = 3)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.Array[1, maxPlanSize].Array[1, maxLength];
    }

    /// <summary>
    /// For random sequences of plans (one to three commands each): runs each plan on a fresh kernel,
    /// checking that simulate and execute agree and that a refused plan changes nothing (the in-memory
    /// kernel also validates every committed read set, as phase 2 would). Then checks that every
    /// journal entry balances and the trial balance is zero, that replaying the event log rebuilds
    /// identical state, that every committed step has exactly one audit record (and simulations,
    /// refusals and retries none), and finally <paramref name="invariant"/>. Every refusal that suggests a
    /// command must have a next step in every language of the messages catalogue
    /// (<see cref="NextStepAssert"/>, #281), and every warning must be listed in <paramref name="warnings"/> with args of
    /// their kinds and have its texts (<see cref="WarningAssert"/>, #324).
    /// </summary>
    /// <param name="newKernel">Creates a kernel with the modules and givens under test.</param>
    /// <param name="command">A generator for one command.</param>
    /// <param name="invariant">Extra checks on the final kernel (throw to fail); optional.</param>
    /// <param name="iterations">How many sequences to try.</param>
    /// <param name="maxLength">The most plans in a sequence.</param>
    /// <param name="seed">A CsCheck seed to reproduce a failure; null for random.</param>
    /// <param name="warnings">The warning table every warning must keep (spec command-warnings section 8); null for <see cref="ShippedWarnings.All"/>.</param>
    /// <param name="context">
    /// Who runs each plan, asked just before it; null for <see cref="TestContexts.Default"/>, a person whose sign-in time is
    /// not known. That person is always refused a command with <see cref="RequiresSignedInPersonAttribute"/> or
    /// <see cref="RequiresRecentSignInAttribute"/>, so a property over one fails until it says who runs it, e.g.
    /// <c>kernel => TestContexts.SignedIn(kernel.UtcNow)</c>.
    /// </param>
    public static void Check(
        Func<InMemoryKernel> newKernel,
        Gen<Command> command,
        Action<InMemoryKernel>? invariant = null,
        long iterations = 200,
        int maxLength = 25,
        string? seed = null,
        IReadOnlyList<WarningRule>? warnings = null,
        Func<InMemoryKernel, CommandContext>? context = null)
    {
        ArgumentNullException.ThrowIfNull(newKernel);
        CheckSequences(newKernel, Sequences(command, maxLength), invariant, iterations, seed, warnings, context);
    }

    /// <summary>
    /// <see cref="Check"/> for a generator of whole sequences of plans, e.g. one weighted towards a path that random
    /// commands rarely reach: the same checks per plan (simulate equals execute, a refused plan changes nothing, one
    /// audit record per committed step) and at the end (ledger, audit, replay, <paramref name="invariant"/>).
    /// </summary>
    /// <param name="newKernel">Creates a kernel with the modules and givens under test.</param>
    /// <param name="sequences">A generator for sequences of plans, each plan one or more commands.</param>
    /// <param name="invariant">Extra checks on the final kernel (throw to fail); optional.</param>
    /// <param name="iterations">How many sequences to try.</param>
    /// <param name="seed">A CsCheck seed to reproduce a failure; null for random.</param>
    /// <param name="warnings">The warning table every warning must keep (spec command-warnings section 8); null for <see cref="ShippedWarnings.All"/>.</param>
    /// <param name="context">
    /// Who runs each plan, asked just before it; null for <see cref="TestContexts.Default"/>, a person whose sign-in time is
    /// not known. That person is always refused a command with <see cref="RequiresSignedInPersonAttribute"/> or
    /// <see cref="RequiresRecentSignInAttribute"/>, so a property over one fails until it says who runs it, e.g.
    /// <c>kernel => TestContexts.SignedIn(kernel.UtcNow)</c>.
    /// </param>
    public static void CheckSequences(
        Func<InMemoryKernel> newKernel,
        Gen<Command[][]> sequences,
        Action<InMemoryKernel>? invariant = null,
        long iterations = 200,
        string? seed = null,
        IReadOnlyList<WarningRule>? warnings = null,
        Func<InMemoryKernel, CommandContext>? context = null)
    {
        var table = warnings ?? ShippedWarnings.All;
        ArgumentNullException.ThrowIfNull(newKernel);
        ArgumentNullException.ThrowIfNull(sequences);
        NextStepCatalog? nextSteps = null;
        sequences.Sample(
            plans =>
            {
                var kernel = newKernel();
                nextSteps ??= NextStepCatalog.For(kernel.Catalog);
                foreach (var plan in plans)
                {
                    // Shrinking can make ids collide; a plan needs distinct ids.
                    var commands = plan.DistinctBy(c => c.CommandId).ToArray();
                    var before = ResultText.KernelState(kernel);
                    var audited = kernel.Audit.Count;
                    var (simulated, executed) = Scenario.SimulateThenExecute(kernel, Caller(kernel, commands, context), CommandPlan.Of(commands));
                    NextStepAssert.EveryRefusalWithASuggestionHasANextStep(nextSteps, simulated);
                    NextStepAssert.EveryRefusalWithASuggestionHasANextStep(nextSteps, executed);
                    WarningAssert.EveryWarningIsListedWithItsTexts(nextSteps, table, simulated);
                    WarningAssert.EveryWarningIsListedWithItsTexts(nextSteps, table, executed);
                    if (!executed.Succeeded && ResultText.KernelState(kernel) != before)
                    {
                        throw new ScenarioFailedException($"A refused plan changed the kernel's state: {ResultText.Errors(executed)}");
                    }

                    var expected = executed.Committed && !executed.Duplicate ? executed.Steps.Count : 0;
                    if (kernel.Audit.Count - audited != expected)
                    {
                        throw new ScenarioFailedException($"Expected {expected} new audit records for the plan, found {kernel.Audit.Count - audited}.");
                    }
                }

                AuditAssert.EveryEntryAudited(kernel);
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
                invariant?.Invoke(kernel);
            },
            seed: seed,
            iter: iterations,
            threads: 1,
            print: plans => ResultText.Json(plans));
    }

    /// <summary>
    /// Who runs a plan. Without <paramref name="context"/> that is somebody not signed in, and a command always refused to
    /// them fails the property, which would otherwise pass and never have checked it.
    /// </summary>
    private static CommandContext Caller(InMemoryKernel kernel, Command[] commands, Func<InMemoryKernel, CommandContext>? context)
    {
        if (context is not null)
        {
            return context(kernel);
        }

        var refused = commands.Select(c => c.GetType()).FirstOrDefault(t => RequiresSignedInPersonAttribute.IsOn(t) || RequiresRecentSignInAttribute.IsOn(t));
        return refused is null
            ? TestContexts.Default
            : throw new ScenarioFailedException(
                $"{ContractNameAttribute.Of(refused)} is always refused to a person who is not signed in, and that is who runs the plans of a property without a context, "
                + "so it would never commit here. Pass context, e.g. kernel => TestContexts.SignedIn(kernel.UtcNow).");
    }
}

/// <summary>Ledger invariants: every entry sums to zero, and so does the trial balance.</summary>
public static class LedgerAssert
{
    /// <summary>Account balances over every committed entry, per account (primary ledger).</summary>
    /// <param name="kernel">The kernel.</param>
    public static IReadOnlyDictionary<string, decimal> TrialBalance(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        return kernel.Journal
            .SelectMany(p => p.Entry.Lines)
            .Where(l => l.Ledger is null)
            .GroupBy(l => l.Account, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount), StringComparer.Ordinal);
    }

    /// <summary>Fails unless every committed entry balances and the trial balance sums to zero.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <exception cref="ScenarioFailedException">An invariant is broken.</exception>
    public static void Balanced(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        foreach (var posted in kernel.Journal)
        {
            if (JournalEntry.Check(posted.Entry.Lines) is { } problem)
            {
                throw new ScenarioFailedException($"Journal entry {posted.Sequence} is invalid: {problem}");
            }
        }

        var total = TrialBalance(kernel).Values.Sum();
        if (total != 0)
        {
            throw new ScenarioFailedException(FormattableString.Invariant($"The trial balance sums to {total}, not zero."));
        }
    }
}

/// <summary>Audit invariant: every committed journal entry can be traced to its command's audit record.</summary>
public static class AuditAssert
{
    /// <summary>Fails unless the command of every committed journal entry has exactly one audit record.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <exception cref="ScenarioFailedException">An entry's command has no audit record, or more than one.</exception>
    public static void EveryEntryAudited(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var audited = kernel.Audit.GroupBy(a => a.CommandId).ToDictionary(g => g.Key, g => g.Count());
        foreach (var posted in kernel.Journal)
        {
            var count = audited.GetValueOrDefault(posted.CommandId);
            if (count != 1)
            {
                throw new ScenarioFailedException(
                    $"Journal entry {posted.Sequence} was posted by command {posted.CommandId}, which has {count} audit records instead of one.");
            }
        }
    }
}

/// <summary>Replay invariant: folding the event log from scratch gives the same state.</summary>
public static class ReplayAssert
{
    /// <summary>Fails unless replaying <paramref name="kernel"/>'s log rebuilds every stream's state and version exactly (compared as JSON).</summary>
    /// <param name="kernel">The kernel.</param>
    /// <exception cref="ScenarioFailedException">The replay differs.</exception>
    public static void RebuildsIdenticalState(InMemoryKernel kernel)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        var original = Text(kernel);
        var replayed = Text(kernel.Replay());
        if (original != replayed)
        {
            throw new ScenarioFailedException($"Replaying the event log gives different state.{Environment.NewLine}Live:     {original}{Environment.NewLine}Replayed: {replayed}");
        }
    }

    private static string Text(InMemoryKernel kernel) => ResultText.Json(kernel.Streams()
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { stream = s.Key.ToString(), version = s.Value.Version, state = s.Value.State })
        .ToArray());
}
