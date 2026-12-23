using System.Reflection;
using NewDay.Host;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md WL40 (#1061): every worker that runs under a lease says in the log when it waits long for one
/// event (<see cref="LongWait"/>). Written with the code.
/// </summary>
public sealed partial class WorkerLeaseArchitectureTests
{
    [Fact]
    public void WL40_every_worker_under_a_lease_says_when_one_event_waits_long()
    {
        // [SCENARIO] WL40: a wait that nobody sees holds up every tenant.
        var tell = Assemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)).Any(MakesOne))
            .Select(t => Outermost(t).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        Assert.Equal(UsersOf(nameof(SubscriberLease.RunWhileHeldAsync)), tell);

        static bool MakesOne(MethodBase method) =>
            !method.IsAbstract && Il.Instructions(method).Any(i => i.Token != 0 && Resolve(method, i.Token) is ConstructorInfo made && made.DeclaringType == typeof(LongWait));
    }
}
