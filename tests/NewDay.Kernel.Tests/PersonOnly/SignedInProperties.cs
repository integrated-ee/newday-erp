using CsCheck;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests.PersonOnly;

/// <summary>
/// <see cref="KernelProperties.Check"/> for a person who is signed in now. The library's check runs every plan as
/// <see cref="TestContexts.Default"/>, a person whose sign-in time is not known: a command only a signed-in person may run
/// (#859) is always refused there, so a property over it would pass without ever seeing it commit. The checks are the
/// library's, per plan and at the end.
/// </summary>
public static class SignedInProperties
{
    private static CommandContext Person(InMemoryKernel kernel) => TestContexts.SignedIn(kernel.UtcNow);

    /// <summary>
    /// Fails unless the person of <see cref="Check"/> commits these commands on a new kernel. Random sequences may miss a
    /// rare path in one run; this says that they can reach it, so the property is not vacuous for want of a right.
    /// </summary>
    /// <param name="newKernel">The property's kernel.</param>
    /// <param name="commands">The path, as one plan.</param>
    public static void AssertCanCommit(Func<InMemoryKernel> newKernel, params Command[] commands)
    {
        ArgumentNullException.ThrowIfNull(newKernel);
        var kernel = newKernel();
        PersonOnlyKit.Commit(kernel, Person(kernel), commands);
    }

    /// <summary>Runs random sequences of plans of one to three commands as the default person, signed in by the kernel's clock.</summary>
    /// <param name="newKernel">Creates a kernel with the modules and givens under test.</param>
    /// <param name="command">A generator for one command.</param>
    /// <param name="invariant">Extra checks on the final kernel (throw to fail).</param>
    /// <param name="iterations">How many sequences to try.</param>
    /// <param name="maxLength">The most plans in a sequence.</param>
    public static void Check(Func<InMemoryKernel> newKernel, Gen<Command> command, Action<InMemoryKernel> invariant, long iterations = 200, int maxLength = 25)
    {
        ArgumentNullException.ThrowIfNull(newKernel);
        ArgumentNullException.ThrowIfNull(invariant);
        NextStepCatalog? nextSteps = null;
        KernelProperties.Sequences(command, maxLength).Sample(
            plans =>
            {
                var kernel = newKernel();
                nextSteps ??= NextStepCatalog.For(kernel.Catalog);
                foreach (var commands in plans)
                {
                    // Shrinking can make ids collide; a plan needs distinct ids.
                    var plan = CommandPlan.Of([.. commands.DistinctBy(c => c.CommandId)]);
                    var context = Person(kernel);
                    var before = PersonOnlyKit.Snapshot(kernel);
                    var audited = kernel.Audit.Count;

                    var simulated = kernel.Simulate(context, plan);
                    Assert.Equal(before, PersonOnlyKit.Snapshot(kernel));
                    var executed = kernel.Execute(context, plan);

                    Assert.Equal(PersonOnlyKit.Steps(simulated), PersonOnlyKit.Steps(executed));
                    foreach (var result in new[] { simulated, executed })
                    {
                        NextStepAssert.EveryRefusalWithASuggestionHasANextStep(nextSteps, result);
                        WarningAssert.EveryWarningIsListedWithItsTexts(nextSteps, ShippedWarnings.All, result);
                    }

                    if (!executed.Succeeded)
                    {
                        Assert.Equal(before, PersonOnlyKit.Snapshot(kernel));
                    }

                    Assert.Equal(executed.Committed && !executed.Duplicate ? executed.Steps.Count : 0, kernel.Audit.Count - audited);
                }

                AuditAssert.EveryEntryAudited(kernel);
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
                invariant(kernel);
            },
            iter: iterations,
            threads: 1,
            print: plans => KernelJson.Canonical(plans));
    }
}
