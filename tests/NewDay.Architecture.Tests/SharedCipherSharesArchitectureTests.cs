using System.Reflection;
using System.Reflection.Emit;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md (#811), "Invariants": an architecture test (a lint) finds the internal overload
/// of <see cref="PersonalDataSharedCipher"/>'s <c>Seal</c> that takes the shares called from tests only. The shares of a
/// stored text are drawn in the kernel's commit (decisions 4 and 7); the overload with given shares exists for the pinned
/// vectors (PSK1), and no product code may seal with shares of its own. The IL of every method of every product assembly
/// (lambdas, iterators and async state machines included) is searched for a call, a delegate or a reference to it.
/// </summary>
public sealed class SharedCipherSharesArchitectureTests
{
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <summary>The overload with given shares: every <c>Seal</c> that is not public (the spec makes it internal).</summary>
    private static MethodInfo[] SharesOverloads() =>
        [.. typeof(PersonalDataSharedCipher).GetMethods(Declared).Where(m => m.Name == "Seal" && !m.IsPublic)];

    /// <summary>The product assemblies built from src/ that this test project has beside it.</summary>
    private static Assembly[] ProductAssemblies() =>
    [
        .. Repo.ProductProjects
            .Select(Repo.Name)
            .Where(name => File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll")))
            .Select(name => Assembly.Load(new AssemblyName(name))),
    ];

    /// <summary>Every method of the assembly that has a body and references one of <paramref name="targets"/>, as text.</summary>
    private static IEnumerable<string> CallersOf(Assembly assembly, IReadOnlyCollection<MethodBase> targets)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = [.. e.Types.OfType<Type>()];
        }

        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            {
                if (method.GetMethodBody() is null || targets.Contains(method))
                {
                    continue;
                }

                foreach (var instruction in Il.Instructions(method))
                {
                    if (instruction.OpCode.OperandType == OperandType.InlineMethod
                        && Resolve(method, instruction.Token) is { } called
                        && targets.Contains(Definition(called)))
                    {
                        yield return $"{assembly.GetName().Name}: {type.FullName}.{method.Name} ({instruction.OpCode.Name})";
                    }
                }
            }
        }
    }

    private static MethodBase? Resolve(MethodBase method, int token)
    {
        try
        {
            var owner = method.DeclaringType;
            return method.Module.ResolveMethod(
                token,
                owner is { IsGenericType: true } ? owner.GetGenericArguments() : null,
                method is MethodInfo { IsGenericMethod: true } generic ? generic.GetGenericArguments() : null);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static MethodBase Definition(MethodBase method) =>
        method is MethodInfo { IsGenericMethod: true, IsGenericMethodDefinition: false } generic ? generic.GetGenericMethodDefinition() : method;

    [Fact]
    public void The_seal_with_given_shares_is_internal_and_the_public_seal_takes_no_shares()
    {
        // [SCENARIO] "Public surface": Seal(memberPath, plaintext, people) is public; the overload that also takes the shares
        // is internal, for the vectors.
        var overloads = SharesOverloads();
        var shares = Assert.Single(overloads);
        Assert.True(shares.IsAssembly, $"The overload with given shares is internal: {shares}");
        Assert.True(shares.IsStatic);
        Assert.Equal(4, shares.GetParameters().Length);

        var published = Assert.Single(typeof(PersonalDataSharedCipher).GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name == "Seal");
        Assert.Equal(
            [typeof(string), typeof(string), typeof(IReadOnlyList<SharedKeyHolder>)],
            published.GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    public void No_product_code_seals_with_shares_of_its_own()
    {
        // [SCENARIO] "Invariants", the lint: the overload with given shares is called from tests only.
        var targets = SharesOverloads().Cast<MethodBase>().ToArray();
        Assert.NotEmpty(targets);
        var assemblies = ProductAssemblies();
        Assert.Contains(assemblies, a => a == typeof(PersonalDataSharedCipher).Assembly);
        Assert.Contains(assemblies, a => a.GetName().Name == "NewDay.Host");
        Assert.Contains(assemblies, a => a.GetName().Name == "NewDay.Kernel.Testing");

        var callers = assemblies.SelectMany(a => CallersOf(a, targets)).Order(StringComparer.Ordinal).ToArray();

        Assert.True(callers.Length == 0, "Product code calls the Seal overload with given shares:\n" + string.Join("\n", callers));
    }

    [Fact]
    public void The_lint_finds_a_call_it_is_shown()
    {
        // [UNIT] Control: the same search finds the kernel's calls of PersonalDataCipher.Seal (the pd1 seal), so an empty
        // answer above means no call, not a search that sees nothing.
        var pd1Seal = typeof(PersonalDataCipher).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "Seal").Cast<MethodBase>().ToArray();

        var callers = CallersOf(typeof(PersonalDataCipher).Assembly, pd1Seal).ToArray();

        Assert.NotEmpty(callers);
    }
}
