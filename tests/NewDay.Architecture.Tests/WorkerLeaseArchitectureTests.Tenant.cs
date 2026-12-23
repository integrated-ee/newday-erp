using System.Reflection;
using Microsoft.Extensions.Hosting;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "Whose event it is" (#998), WL29: a worker finds the tenant of an event
/// without restoring the command behind it, and nobody but the workers can ask that. Written with the code.
/// </summary>
/// <remarks>
/// The event log is one for every tenant, so a stored command that cannot be restored would stop the worker for all of them. The
/// question itself takes no tenant. It is on the list of TN10 (<see cref="KernelTenantReadAuditTests"/>) because of what is checked here.
/// <para>
/// The scan reads the code of a class and follows no call into another one. So it does not see that production costing restores commands
/// through the kernel's explain service; the spec states that limit.
/// </para>
/// </remarks>
public sealed partial class WorkerLeaseArchitectureTests
{
    private const string Kernel = "NewDay.Kernel";

    /// <summary>Goes over the companies of every tenant once, when the server starts and before its workers do. It is no hosted service of its own.</summary>
    private const string UpgradeAtTheStart = "NewDay.Modules.Documents.SellerDetailsUpgradeHost";

    /// <summary>
    /// Every product assembly that can name the kernel: the contracts with REST and MCP, the plugins, all modules, the country packs and
    /// the server. The app host is none: it starts the server as a process.
    /// </summary>
    private static Assembly[] AssembliesWithTheKernel() =>
    [
        .. Repo.ProductProjects
            .Where(p => Repo.Name(p) != "NewDay.AppHost" && (Repo.Name(p) == Kernel || Repo.TransitiveReferences(p).Any(r => Repo.Name(r) == Kernel)))
            .Select(p => Assembly.Load(new AssemblyName(Repo.Name(p)))),
    ];

    /// <summary>The outermost types whose code names this method of the kernel, by a call or as a delegate.</summary>
    private static Type[] AskersOf(string method, IEnumerable<Assembly> assemblies) =>
    [
        .. assemblies
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)))
            .Where(m => !m.IsAbstract && Uses(m).Any(u => u.Method.Name == method && (u.Method.DeclaringType == typeof(PostgresKernel) || u.Method.DeclaringType == typeof(IKernelHistory))))
            .Select(m => Outermost(m.DeclaringType!))
            .Distinct()
            .OrderBy(t => t.FullName, StringComparer.Ordinal),
    ];

    /// <summary>
    /// The classes that work on an event: each has a method that takes one. The fold of a read model takes one too, with the rows it fills;
    /// it can ask nobody, and its class may hold the query that shows those rows to people.
    /// </summary>
    private static Type[] WorkingOnEvents() => [.. Methods().Where(TakesAnEvent).Select(m => Outermost(m.DeclaringType!)).Distinct()];

    private static bool TakesAnEvent(MethodBase method)
    {
        var types = method.GetParameters().Select(p => p.ParameterType).ToArray();
        return !method.Name.StartsWith('<') // a lambda: whoever reads a stream has one
            && types.Contains(typeof(RecordedEvent))
            && !types.Any(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadModelRows<>));
    }

    [Fact]
    public void WL29_whoever_follows_the_event_log_restores_no_stored_command()
    {
        // [SCENARIO] WL29: the service that opens the log, and the classes that get its events.
        var follow = AskersOf(nameof(PostgresKernel.Subscriber), Assemblies());
        var work = WorkingOnEvents();
        var restore = follow.Union(work).Intersect(AskersOf(nameof(IKernelHistory.FindAuditAsync), Assemblies())).ToArray();

        Assert.True(
            restore.Length == 0,
            "These follow the event log of every tenant, or work on its events, and restore stored commands. One that this version cannot "
            + "restore stops them for everybody (#998). Ask PostgresKernel.FindTenantAsync whose event it is:\n" + string.Join("\n", restore.Select(t => t.FullName)));

        // The scan sees who opens the log, how each of them asks instead, and every worker class behind them.
        Assert.NotEmpty(follow);
        Assert.Empty(follow.Except(AskersOf(nameof(PostgresKernel.FindTenantAsync), Assemblies())));
        Assert.NotEmpty(Askers());
        Assert.Empty(Askers().Except(work));
    }

    [Fact]
    public void WL29_only_the_workers_can_ask_whose_a_command_is()
    {
        // [SCENARIO] WL29: the question crosses tenants. REST, the MCP tools, the modules' queries and the plugins get the kernel as one
        // of its interfaces, so it is on none of them; and product code that has the kernel itself is a worker.
        var question = typeof(PostgresKernel).GetMethod(nameof(PostgresKernel.FindTenantAsync))!;
        Assert.DoesNotContain(question, typeof(PostgresKernel).GetInterfaces().SelectMany(i => typeof(PostgresKernel).GetInterfaceMap(i).TargetMethods));

        var assemblies = AssembliesWithTheKernel();
        var ask = AskersOf(question.Name, assemblies);
        var others = ask.Where(t => !typeof(IHostedService).IsAssignableFrom(t) && t.FullName != UpgradeAtTheStart).ToArray();
        Assert.True(
            others.Length == 0,
            "These ask whose a command is and are no worker of the host. The answer may be another tenant's id (TN10), so whoever works for a "
            + "person, an agent or a plugin takes the tenant from the caller's context:\n" + string.Join("\n", others.Select(t => t.FullName)));

        // The scan covers REST and MCP, and the plugins; and the one exception still asks.
        Assert.Contains(assemblies, a => a.GetName().Name == "NewDay.Contracts");
        Assert.Contains(assemblies, a => a.GetName().Name == "NewDay.Plugins");
        Assert.Contains(ask, t => t.FullName == UpgradeAtTheStart);
    }
}
