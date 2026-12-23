using System.Reflection;
using System.Text.RegularExpressions;
using NewDay.Host;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL9: a worker that takes a lease
/// takes it the shared way, <see cref="SubscriberLease.RunWhileHeldAsync"/> with <see cref="SubscriberLease.EnsureHeldAsync"/>.
/// One that calls <see cref="SubscriberLease.AcquireAsync"/> once at its start never learns that the lease is lost.
/// </summary>
/// <remarks>Every method of every product assembly that references <c>NewDay.Host</c> is scanned, compiler-made ones included.</remarks>
public sealed partial class WorkerLeaseArchitectureTests
{
    private const string Host = "NewDay.Host";

    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>The one user of a lease that is no worker: the register sync, a short job that asks once and goes away.</summary>
    private const string RegisterSync = "NewDay.Modules.EInvoicing.PostgresEInvoiceReceiverStore";

    /// <summary>Where a session lock is taken without <see cref="SubscriberLease"/>: the shared way itself, and the two start-up locks.</summary>
    private static readonly string[] SessionLockFiles =
        ["NewDay.Host/Identity/IdentityStartup.cs", "NewDay.Host/NewDayDatabase.cs", "NewDay.Host/SubscriberLease.cs"];

    [GeneratedRegex(@"pg_(try_)?advisory_lock(_shared)?\s*\(")]
    private static partial Regex SessionLock();

    private static IEnumerable<Assembly> Assemblies() =>
        Repo.ProductProjects
            .Where(p => Repo.Name(p) != "NewDay.AppHost" && (Repo.Name(p) == Host || Repo.TransitiveReferences(p).Any(r => Repo.Name(r) == Host)))
            .Select(p => Assembly.Load(new AssemblyName(Repo.Name(p))));

    /// <summary>The outermost types whose code names the lease's method <paramref name="method"/>, by a call or as a delegate.</summary>
    private static string[] UsersOf(string method) =>
    [
        .. Assemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => Outermost(t) != typeof(SubscriberLease))
            .Where(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)).Any(m => Names(m, method)))
            .Select(t => Outermost(t).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    private static Type Outermost(Type type)
    {
        while (type.DeclaringType is { } outer)
        {
            type = outer;
        }

        return type;
    }

    private static bool Names(MethodBase method, string wanted) =>
        !method.IsAbstract && Il.Instructions(method).Any(i => i.Token != 0 && Resolve(method, i.Token) is { } called && called.DeclaringType == typeof(SubscriberLease) && called.Name == wanted);

    private static MethodBase? Resolve(MethodBase method, int token)
    {
        try
        {
            var owner = method.DeclaringType;
            return method.Module.ResolveMethod(
                token,
                owner is { IsGenericType: true } ? owner.GetGenericArguments() : null,
                method is MethodInfo { IsGenericMethod: true } ? method.GetGenericArguments() : null);
        }
        catch (Exception e) when (e is ArgumentException or BadImageFormatException)
        {
            return null; // not a method: a field, a type or a plain number
        }
    }

    [Fact]
    public void WL9_no_worker_takes_its_lease_once_at_the_start()
    {
        // [SCENARIO] WL9
        var once = UsersOf(nameof(SubscriberLease.AcquireAsync));

        Assert.True(
            once.Length == 0,
            "These take a lease once and never learn that it is lost, so two servers work at the same time (#906). Use "
            + "SubscriberLease.RunWhileHeldAsync, and ask EnsureHeldAsync before each step:\n" + string.Join("\n", once));
    }

    [Fact]
    public void WL9_only_the_register_sync_takes_a_lease_without_waiting()
    {
        // [SCENARIO] WL9: TryAcquireAsync in a loop would be the same fault under another name.
        Assert.Equal([RegisterSync], UsersOf(nameof(SubscriberLease.TryAcquireAsync)));
    }

    [Fact]
    public void WL9_whoever_runs_under_a_lease_also_asks_whether_it_is_still_held()
    {
        // [SCENARIO] WL9: RunWhileHeldAsync alone notices nothing. The e-invoicing worker shows that the scan finds both.
        var run = UsersOf(nameof(SubscriberLease.RunWhileHeldAsync));
        var ask = UsersOf(nameof(SubscriberLease.EnsureHeldAsync));

        Assert.NotEmpty(run);
        Assert.Empty(run.Except(ask, StringComparer.Ordinal));
    }

    [Fact]
    public void WL9_no_code_takes_a_session_lock_of_its_own()
    {
        // [SCENARIO] WL9: a lock taken with SQL is a lease without the shared way. Locks of a transaction are another matter.
        var source = Path.Combine(Repo.Root, "src");
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => SessionLock().IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(source, f).Replace('\\', '/'))
            .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

        Assert.Equal(SessionLockFiles, files);
    }
}
