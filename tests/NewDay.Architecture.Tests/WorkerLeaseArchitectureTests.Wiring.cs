using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using NewDay.Host;
using NewDay.Kernel.Postgres;

namespace NewDay.Architecture.Tests;

/// <summary>
/// WL9, two more cases, written with the code after the review of #946: the worker that a service makes gets the question about the
/// lease, and nobody follows the event log without a lease.
/// </summary>
/// <remarks>
/// A worker class knows no lease. It has a property <c>BeforeStep</c> that the service sets, and one that nobody sets asks nothing:
/// the worker then goes on without its lease, and nothing shows it until a lease is lost.
/// </remarks>
public sealed partial class WorkerLeaseArchitectureTests
{
    private const string Question = "BeforeStep";

    /// <summary>Makes a worker because a person asked for a preview. Nothing is recorded, so every server may do it at any time.</summary>
    private const string Preview = "NewDay.Modules.Documents.DocumentsServer.PreviewAsync";

    /// <summary>The method in the source that the compiler made this one from: a lambda, or the steps of an async method.</summary>
    [GeneratedRegex(@"<(\w+)>")]
    private static partial Regex MadeFrom();

    private static IEnumerable<MethodBase> Methods() =>
        Assemblies()
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)))
            .Where(m => !m.IsAbstract);

    /// <summary>What the method calls, makes or names as a delegate, one entry each time.</summary>
    private static IEnumerable<(OpCode How, MethodBase Method)> Uses(MethodBase method)
    {
        foreach (var instruction in Il.Instructions(method))
        {
            if (instruction.OpCode.OperandType == OperandType.InlineMethod && Resolve(method, instruction.Token) is { } used)
            {
                yield return (instruction.OpCode, used);
            }
        }
    }

    private static string SourceName(MethodBase method)
    {
        var names = new[] { method.Name, method.DeclaringType!.Name }.Select(n => MadeFrom().Match(n)).Where(m => m.Success).Select(m => m.Groups[1].Value);
        return $"{Outermost(method.DeclaringType!).FullName}.{names.FirstOrDefault(method.Name)}";
    }

    /// <summary>The worker classes that have the question.</summary>
    private static HashSet<Type> Askers() => [.. Assemblies().SelectMany(a => a.GetTypes()).Where(t => t.GetProperty(Question) is not null)];

    /// <summary>Every one of these workers that product code makes: its class, where, and whether it gets the question there.</summary>
    private static (Type Worker, string By, bool Asks)[] WorkersMade(HashSet<Type> askers) =>
    [
        .. from method in Methods()
           from use in Uses(method).Where(u => u.Method.DeclaringType is { } type && askers.Contains(type)).GroupBy(u => u.Method.DeclaringType!)
           let made = use.Count(u => u.How == OpCodes.Newobj)
           where made > 0
           select (use.Key, SourceName(method), use.Count(u => u.Method.Name == "set_" + Question) >= made),
    ];

    [Fact]
    public void WL9_every_worker_that_a_service_makes_gets_the_question_about_the_lease()
    {
        // [SCENARIO] WL9
        var askers = Askers();
        var made = WorkersMade(askers);
        var without = made.Where(m => !m.Asks && m.By != Preview).Select(m => $"{m.Worker.Name}, made in {m.By}").Order(StringComparer.Ordinal).ToArray();

        Assert.True(
            without.Length == 0,
            $"These workers never ask whether their server still has the lease, so two servers can work at the same time (#906). Set {Question} "
            + "to what asks SubscriberLease.EnsureHeldAsync:\n" + string.Join("\n", without));

        // The scan sees them all: every class with the question is made somewhere with it, and the one place without is still there.
        Assert.NotEmpty(askers);
        Assert.Equal(askers.Select(t => t.FullName!).Order(StringComparer.Ordinal), made.Where(m => m.Asks).Select(m => m.Worker.FullName!).Distinct().Order(StringComparer.Ordinal));
        Assert.Contains(made, m => !m.Asks && m.By == Preview);
    }

    [Fact]
    public void WL9_whoever_follows_the_event_log_runs_under_a_lease()
    {
        // [SCENARIO] WL9: without a lease every server would follow the log under the same name, and each would do the work.
        var follow = Methods()
            .Where(m => Uses(m).Any(u => u.Method.DeclaringType == typeof(PostgresKernel) && u.Method.Name == nameof(PostgresKernel.Subscriber)))
            .Select(m => Outermost(m.DeclaringType!).FullName!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(follow);
        Assert.Empty(follow.Except(UsersOf(nameof(SubscriberLease.RunWhileHeldAsync)), StringComparer.Ordinal));
    }
}
