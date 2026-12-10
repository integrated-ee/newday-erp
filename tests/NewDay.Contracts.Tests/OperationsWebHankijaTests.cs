using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/operations-web.md decision 11, widened by the review of #512 (m1): no Estonian Label, Hint, Text or
/// NextStep of any shipped assembly says <i>tarnija</i> in any case; the vendor is <i>hankija</i> everywhere. The shipped
/// assemblies are every <c>NewDay.*</c> assembly the distribution's modules reach (test kits excluded). Vendor names are
/// data and are not attributes, so they are not swept.
/// </summary>
public sealed class OperationsWebHankijaTests
{
    private static IReadOnlyList<Assembly> ShippedAssemblies()
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>(global::NewDay.Server.Distribution.Modules().Select(m => m.GetType().Assembly).Append(typeof(ModuleCatalog).Assembly).Append(typeof(LabelAttribute).Assembly));
        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            var name = assembly.GetName().Name ?? string.Empty;
            if (!name.StartsWith("NewDay.", StringComparison.Ordinal) || name.Contains("Test", StringComparison.Ordinal) || !found.TryAdd(name, assembly))
            {
                continue;
            }

            foreach (var reference in assembly.GetReferencedAssemblies().Where(r => r.Name?.StartsWith("NewDay.", StringComparison.Ordinal) == true))
            {
                queue.Enqueue(Assembly.Load(reference));
            }
        }

        return [.. found.Values.OrderBy(a => a.GetName().Name, StringComparer.Ordinal)];
    }

    [Fact]
    public void The_sweep_reaches_the_modules_that_name_vendors()
    {
        var names = ShippedAssemblies().Select(a => a.GetName().Name).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("NewDay.Modules.Orders", names);
        Assert.Contains("NewDay.Modules.Purchasing", names);
        Assert.Contains("NewDay.Modules.Manufacturing", names);
        Assert.Contains("NewDay.Modules.Payments", names);
    }

    [Fact]
    public void M1_no_Estonian_label_or_text_of_any_shipped_assembly_says_tarnija()
    {
        var offenders = new List<string>();
        foreach (var assembly in ShippedAssemblies())
        {
            foreach (var type in assembly.GetTypes())
            {
                Collect(type, type.FullName ?? type.Name);
                foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    Collect(member, $"{type.FullName}.{member.Name}");
                    if (member is MethodBase method)
                    {
                        foreach (var parameter in method.GetParameters())
                        {
                            Collect(parameter, $"{type.FullName}.{member.Name}({parameter.Name})");
                        }
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, "Estonian texts that say tarnija (decision 11, m1: hankija everywhere):\n" + string.Join('\n', offenders.Distinct()));

        void Collect(ICustomAttributeProvider provider, string where)
        {
            foreach (var attribute in provider.GetCustomAttributes(false))
            {
                var (language, text) = attribute switch
                {
                    LabelAttribute l => (l.Language, l.Text),
                    HintAttribute h => (h.Language, h.Text),
                    TextAttribute t => (t.Language, t.Text),
                    NextStepAttribute n => (n.Language, n.Text),
                    _ => ((string?)null, (string?)null),
                };
                if (language == "et" && text is not null && text.Contains("tarnija", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{where}: {text}");
                }
            }
        }
    }
}
