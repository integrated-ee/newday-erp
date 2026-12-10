using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Review of PR #511 (m1), design rule 2 (deterministic core): no handler, validator, contributor, provider or
/// defaulter of any shipped module names a type of the PostgreSQL kernel (<c>NewDay.Kernel.Postgres</c>), Npgsql or
/// <c>Microsoft.AspNetCore.Http</c> in its fields, properties, constructors or methods. Such a hook could reach the
/// database or the request directly instead of through <see cref="IReadContext"/>. Workers such as the pack update
/// runner are not hooks and are not checked.
/// </summary>
public sealed class PureHookArchitectureTests
{
    private static readonly Type[] HookInterfaces =
    [
        typeof(ICommandHandler<>),
        typeof(ICommandValidator<>),
        typeof(IContributor<>),
        typeof(IProvider<,>),
        typeof(IChainedProvider<,>),
        typeof(ICommandDefaulter<>),
    ];

    private static readonly string[] Forbidden = ["NewDay.Kernel.Postgres", "Npgsql", "Microsoft.AspNetCore.Http"];

    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static Type[] Hooks() =>
        [.. global::NewDay.Server.Distribution.Modules()
            .Select(m => m.GetType().Assembly)
            .Distinct()
            .SelectMany(a => a.GetTypes())
            .Where(t => !t.IsInterface && t.GetInterfaces().Any(i => i.IsGenericType && HookInterfaces.Contains(i.GetGenericTypeDefinition())))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)];

    /// <summary>Every type a member of <paramref name="hook"/> names, with generic arguments, array elements and nullables unwrapped.</summary>
    private static IEnumerable<Type> Referenced(Type hook)
    {
        var direct = new List<Type>();
        direct.AddRange(hook.GetFields(All).Select(f => f.FieldType));
        direct.AddRange(hook.GetProperties(All).Select(p => p.PropertyType));
        foreach (var method in hook.GetMethods(All).Cast<MethodBase>().Concat(hook.GetConstructors(All)))
        {
            direct.AddRange(method.GetParameters().Select(p => p.ParameterType));
            if (method is MethodInfo info)
            {
                direct.Add(info.ReturnType);
            }
        }

        if (hook.BaseType is { } baseType)
        {
            direct.Add(baseType);
        }

        var seen = new HashSet<Type>();
        var queue = new Queue<Type>(direct);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            if (!seen.Add(type))
            {
                continue;
            }

            if (type.HasElementType && type.GetElementType() is { } element)
            {
                queue.Enqueue(element);
            }

            if (type.IsGenericType)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    queue.Enqueue(argument);
                }
            }
        }

        return seen;
    }

    private static bool IsForbidden(Type type) =>
        type.Namespace is { } ns && Forbidden.Any(f => ns == f || ns.StartsWith(f + ".", StringComparison.Ordinal));

    [Fact]
    public void M1_no_hook_names_a_database_or_request_type()
    {
        var wrong = Hooks()
            .SelectMany(hook => Referenced(hook).Where(IsForbidden).Select(type => $"{hook.FullName} -> {type.FullName}"))
            .Distinct()
            .ToArray();

        Assert.True(wrong.Length == 0, "Hooks must read through IReadContext only:\n" + string.Join("\n", wrong));
    }

    [Fact]
    public void M1_the_scan_sees_the_shipped_hooks_including_internal_ones()
    {
        // Guards the test above against an empty or public-only scan.
        var hooks = Hooks();

        Assert.True(hooks.Length > 20, $"Expected the shipped hooks; found {hooks.Length}.");
        Assert.Contains(hooks, t => !t.IsPublic && !t.IsNestedPublic);
        Assert.Contains(hooks, t => t.Assembly == typeof(global::NewDay.Localization.EE.EstonianLocalizationModule).Assembly);
    }

    [Fact]
    public void M1_the_rule_recognises_a_forbidden_type()
    {
        // The control: a field of the PostgreSQL kernel's type is caught, also inside a generic argument.
        Assert.Contains(Referenced(typeof(Offender)), IsForbidden);
        Assert.DoesNotContain(Referenced(typeof(Clean)), IsForbidden);
    }

    private sealed class Offender
    {
        private readonly List<global::NewDay.Kernel.Postgres.PostgresKernel> _kernels = [];

        public int Count => _kernels.Count;
    }

    private sealed class Clean
    {
        private readonly List<string> _names = [];

        public int Count => _names.Count;
    }
}
