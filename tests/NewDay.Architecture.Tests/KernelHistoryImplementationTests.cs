using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;

namespace NewDay.Architecture.Tests;

/// <summary>
/// #270 (spec docs/specs/kernel-ids-audit.md §3): <see cref="IKernelHistory.FindPlanLogPositionsAsync"/> has a default
/// that finds no plan, for test doubles. A kernel history that kept that default would make explain fall back to a
/// posting's commit time unseen, so every implementation in the product's <c>NewDay.*</c> assemblies declares it itself.
/// </summary>
public sealed class KernelHistoryImplementationTests
{
    private static readonly MethodInfo PlanLogPositions = typeof(IKernelHistory).GetMethod(nameof(IKernelHistory.FindPlanLogPositionsAsync))!;

    [Fact]
    public void Every_kernel_history_declares_where_its_plans_sit_in_the_log()
    {
        var histories = Implementations().ToArray();

        // The detector must see the two kernels, or it checks nothing.
        Assert.Contains(typeof(PostgresKernel), histories);
        Assert.Contains(typeof(InMemoryKernel), histories);
        var inheriting = histories
            .Where(t => t.GetInterfaceMap(typeof(IKernelHistory)) is var map
                && map.TargetMethods[Array.IndexOf(map.InterfaceMethods, PlanLogPositions)].DeclaringType is not { IsInterface: false })
            .Select(t => t.FullName)
            .ToArray();
        Assert.True(
            inheriting.Length == 0,
            "These kernel histories keep the interface default of FindPlanLogPositionsAsync, so explain would name accounts at commit time; implement it:\n"
            + string.Join("\n", inheriting));
    }

    /// <summary>The concrete <see cref="IKernelHistory"/> types of every <c>NewDay.*</c> assembly next to the tests, test assemblies left out.</summary>
    private static IEnumerable<Type> Implementations() =>
        Directory.GetFiles(AppContext.BaseDirectory, "NewDay.*.dll")
            .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith(".Tests", StringComparison.Ordinal))
            .Select(f => Assembly.Load(AssemblyName.GetAssemblyName(f)))
            .SelectMany(Types)
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IKernelHistory).IsAssignableFrom(t))
            .Distinct();

    private static IEnumerable<Type> Types(Assembly assembly)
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
}
