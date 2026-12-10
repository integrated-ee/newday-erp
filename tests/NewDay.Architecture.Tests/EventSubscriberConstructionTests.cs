using System.Reflection;
using System.Reflection.Emit;
using NewDay.Kernel.Postgres;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/migration-off.md MO7 (#643), decision 3: no code under <c>src/</c> outside <c>NewDay.Kernel</c> constructs
/// <see cref="EventSubscriber"/>; every host worker asks the kernel (<c>PostgresKernel.Subscriber(name)</c>) so its
/// subscriber follows <see cref="PostgresKernelOptions.MigrateOnFirstUse"/>. A subscriber constructed elsewhere would
/// migrate the kernel schema on first poll whatever the setting.
/// </summary>
/// <remarks>
/// Scope: the assembly of every product project under <c>src/</c> that references <c>NewDay.Kernel</c> (directly or
/// transitively): only those can name the type. Every method and constructor of every type, including compiler-made
/// ones (lambdas, async state machines, local functions), is scanned for a <c>newobj</c> of an
/// <see cref="EventSubscriber"/> constructor.
/// </remarks>
public sealed class EventSubscriberConstructionTests
{
    private const string Kernel = "NewDay.Kernel";

    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>
    /// The Aspire app host: its ProjectReference to the server is an Aspire resource (it starts the server as a
    /// process), not a code reference, so it cannot construct a kernel type and is not in this project's output.
    /// </summary>
    private const string AppHost = "NewDay.AppHost";

    /// <summary>The product projects that can construct the subscriber: every one that references the kernel.</summary>
    private static IEnumerable<string> ProjectsReferencingTheKernel() =>
        Repo.ProductProjects.Where(p => Repo.Name(p) != AppHost && (Repo.Name(p) == Kernel || Repo.TransitiveReferences(p).Any(r => Repo.Name(r) == Kernel)));

    private static Assembly Load(string project)
    {
        var name = Repo.Name(project);
        try
        {
            return Assembly.Load(new AssemblyName(name));
        }
        catch (FileNotFoundException e)
        {
            throw new InvalidOperationException(
                $"{name} references NewDay.Kernel but its assembly is not in the architecture tests' output: add a ProjectReference to it in NewDay.Architecture.Tests.csproj so MO7 scans it.",
                e);
        }
    }

    private static IEnumerable<Type> AllTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }

    /// <summary>"Type.Method" for every method of the assembly whose IL constructs an <see cref="EventSubscriber"/>.</summary>
    private static IEnumerable<string> Constructions(Assembly assembly) =>
        AllTypes(assembly)
            .SelectMany(t => t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)))
            .Where(ConstructsSubscriber)
            .Select(m => $"{m.DeclaringType!.FullName}.{m.Name}");

    private static bool ConstructsSubscriber(MethodBase method)
    {
        if (method.IsAbstract)
        {
            return false;
        }

        foreach (var instruction in Il.Instructions(method))
        {
            if (instruction.OpCode == OpCodes.Newobj && Resolve(method, instruction.Token) is ConstructorInfo { DeclaringType: var type } && type == typeof(EventSubscriber))
            {
                return true;
            }
        }

        return false;
    }

    private static MethodBase? Resolve(MethodBase method, int token)
    {
        try
        {
            var owner = method.DeclaringType;
            var typeArguments = owner is { IsGenericType: true } ? owner.GetGenericArguments() : null;
            var methodArguments = method is MethodInfo { IsGenericMethod: true } ? method.GetGenericArguments() : null;
            return method.Module.ResolveMethod(token, typeArguments, methodArguments);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    [Fact]
    public void MO7_only_NewDay_Kernel_constructs_EventSubscriber()
    {
        // [SCENARIO] MO7: the workers (inventory and manufacturing costing, documents, email, inbox hand-on,
        // e-invoicing, tax filing) used to construct their own subscriber, which migrated whatever the setting.
        var outside = ProjectsReferencingTheKernel()
            .Where(p => Repo.Name(p) != Kernel)
            .Select(Load)
            .SelectMany(a => Constructions(a).Select(m => $"{a.GetName().Name}: {m}"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(
            outside.Length == 0,
            "Only NewDay.Kernel may construct EventSubscriber (#643): call kernel.Subscriber(name) instead, so the subscriber follows "
            + "Database:MigrateOnStartup. Constructed in:\n" + string.Join("\n", outside));
    }

    [Fact]
    public void MO7_the_scan_finds_the_kernels_own_construction_and_covers_every_worker_assembly()
    {
        // [SCENARIO] MO7 detector check: the kernel itself constructs the subscriber (PostgresKernel.Subscriber), so the
        // scan must find a construction there; if it does not, the detector is broken, not the rule kept. And the
        // assemblies of the modules whose workers follow events must be among those scanned.
        Assert.NotEmpty(Constructions(typeof(EventSubscriber).Assembly));
        Assert.Equal(Kernel, typeof(EventSubscriber).Assembly.GetName().Name);

        var scanned = ProjectsReferencingTheKernel().Select(Repo.Name).ToHashSet(StringComparer.Ordinal);
        string[] workers =
        [
            "NewDay.Modules.Inventory", "NewDay.Modules.Manufacturing", "NewDay.Modules.Documents", "NewDay.Modules.EInvoicing",
            "NewDay.Modules.TaxReturns", "NewDay.Host", "NewDay.Server",
        ];
        Assert.All(workers, w => Assert.Contains(w, scanned));
    }
}
