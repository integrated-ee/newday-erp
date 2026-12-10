using System.Reflection;
using System.Runtime.CompilerServices;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md RDN95 (review m3): product code can only draw a number with a
/// <c>ChosenSeries</c>, and only <c>SeriesFor</c> makes one, so a site that skips <c>numbering.series</c> does not compile.
/// Checked by reflection on NewDay.Kernel.Abstractions: the type, its constructors, the public <c>Decision.WithNumber</c> and
/// <c>WithNumbers</c> overloads, <c>SeriesFor</c>, and who may see the internal string overloads. The types are found by
/// name, so this compiles before they exist.
/// </summary>
public sealed class ChosenSeriesArchitectureTests
{
    private static readonly Assembly Abstractions = typeof(Decision).Assembly;

    private static Type ChosenSeries =>
        Abstractions.GetType("NewDay.Kernel.ChosenSeries") ?? throw new Xunit.Sdk.XunitException("NewDay.Kernel.ChosenSeries does not exist (Model §3).");

    private static Type Request =>
        Abstractions.GetType("NewDay.Kernel.NumberSeriesRequest") ?? throw new Xunit.Sdk.XunitException("NewDay.Kernel.NumberSeriesRequest does not exist (Model §3).");

    [Fact]
    public void RDN95_ChosenSeries_is_a_readonly_struct_with_a_get_only_code_and_no_public_constructor_taking_a_code()
    {
        // [SCENARIO] RDN95: "only SeriesFor creates one".
        var type = ChosenSeries;

        Assert.True(type.IsValueType && type.IsPublic);
        var code = type.GetProperty("Code", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(code);
        Assert.Equal(typeof(string), code.PropertyType);
        Assert.Null(code.GetSetMethod(nonPublic: false));
        Assert.DoesNotContain(type.GetConstructors(BindingFlags.Public | BindingFlags.Instance), c => c.GetParameters().Length > 0);
        Assert.DoesNotContain(type.GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.ReturnType == type && m.Name != "op_Implicit" && m.Name != "op_Explicit" && m.GetParameters().Any(p => p.ParameterType == typeof(string)));
        Assert.DoesNotContain(type.GetMethods(BindingFlags.Public | BindingFlags.Static), m => m.Name is "op_Implicit" or "op_Explicit");
    }

    [Fact]
    public void RDN95_Decision_draws_numbers_only_with_ChosenSeries_in_its_public_overloads()
    {
        // [SCENARIO] RDN95: WithNumber(ChosenSeries, …) and WithNumbers(IReadOnlyList<ChosenSeries>, …) are the public
        // overloads; the string overloads are internal.
        var chosen = ChosenSeries;
        var list = typeof(IReadOnlyList<>).MakeGenericType(chosen);
        var methods = typeof(Decision).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);

        var withNumber = methods.Where(m => m.Name == nameof(Decision.WithNumber)).ToArray();
        var withNumbers = methods.Where(m => m.Name == nameof(Decision.WithNumbers)).ToArray();

        Assert.NotEmpty(withNumber);
        Assert.NotEmpty(withNumbers);
        Assert.All(withNumber, m => Assert.Equal(chosen, m.GetParameters()[0].ParameterType));
        Assert.All(withNumbers, m => Assert.Equal(list, m.GetParameters()[0].ParameterType));
    }

    [Fact]
    public void RDN95_SeriesFor_is_the_public_extension_on_IReadContext_that_returns_ChosenSeries()
    {
        // [SCENARIO] RDN95: public static ChosenSeries SeriesFor(this IReadContext reads, NumberSeriesRequest request).
        var seriesFor = Abstractions.GetExportedTypes()
            .Where(t => t is { IsAbstract: true, IsSealed: true })
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.Name == "SeriesFor")
            .ToArray();

        var method = Assert.Single(seriesFor);
        Assert.True(method.IsDefined(typeof(ExtensionAttribute), inherit: false));
        Assert.Equal([typeof(IReadContext), Request], method.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(ChosenSeries, method.ReturnType);
    }

    [Fact]
    public void RDN95_the_internal_string_overloads_are_visible_to_the_kernel_and_its_testing_kit_only()
    {
        // [SCENARIO] RDN95: "The string overloads become internal, visible to the kernel and NewDay.Kernel.Testing only."
        var friends = Abstractions.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(a => a.AssemblyName.Split(',')[0].Trim())
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["NewDay.Kernel", "NewDay.Kernel.Testing"], friends);
        Assert.NotNull(typeof(Decision).GetMethod(
            nameof(Decision.WithNumber),
            BindingFlags.NonPublic | BindingFlags.Static,
            [typeof(string), typeof(Func<DrawnNumber, Decision>)]));
    }

    [Fact]
    public void RDN95_no_product_module_names_a_number_series_by_a_string_in_WithNumber()
    {
        // [SCENARIO] RDN95, a source check next to the compiler's: no product project outside the kernel calls
        // WithNumber or WithNumbers with a string literal or a string constant of a NumberSeries class.
        var offenders = Directory.GetFiles(Path.Combine(Repo.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => !IsKernel(f))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.line, @"WithNumbers?\(\s*(""|\w*NumberSeries\.\w+\s*,|\[\s*\w*NumberSeries\.)"))
            .Select(x => $"{Path.GetRelativePath(Repo.Root, x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToArray();

        Assert.True(offenders.Length == 0, "Draw through SeriesFor (RDN95):\n" + string.Join("\n", offenders));
    }

    private static bool IsKernel(string file)
    {
        var relative = Path.GetRelativePath(Path.Combine(Repo.Root, "src"), file).Split(Path.DirectorySeparatorChar)[0];
        return relative is "NewDay.Kernel" or "NewDay.Kernel.Abstractions" or "NewDay.Kernel.Testing" or "NewDay.Kernel.Postgres";
    }
}
