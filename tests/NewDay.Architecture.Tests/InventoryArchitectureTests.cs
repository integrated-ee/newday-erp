using System.Reflection;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/inventory.md INV105 (part A1): NewDay.Modules.Inventory is country-neutral core, and Finance references no
/// Inventory type: the account-uses slot is Finance's own, and Inventory depends on Finance, never the other way round.
/// </summary>
public sealed class InventoryArchitectureTests
{
    private const string Inventory = "NewDay.Modules.Inventory";

    private static string Project(string name) => Assert.Single(Repo.ProductProjects, p => Repo.Name(p) == name);

    [Fact]
    public void INV105_the_inventory_module_is_a_core_project_and_its_source_is_scanned_for_country_terms()
    {
        Assert.Contains(Inventory, Repo.CoreProjects.Select(Repo.Name));
        Assert.Contains(Inventory, Repo.NeutralSourceProjects.Select(Repo.Name));

        var violations = Repo.SourceFiles(Project(Inventory))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (file: f, number: i + 1, line)))
            .SelectMany(x => CountryTerms.FindIn(x.line).Select(term => $"{Path.GetRelativePath(Repo.Root, x.file)}:{x.number}: '{term}'"))
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void INV105_inventory_type_and_member_names_mention_no_country()
    {
        var assembly = typeof(InventoryModule).Assembly;
        Assert.Equal(Inventory, assembly.GetName().Name);
        var violations = assembly.GetTypes()
            .SelectMany(t => new[] { t.FullName ?? t.Name }.Concat(t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => $"{t.Name}.{m.Name}")))
            .Where(name => CountryTerms.FindIn(name).Any())
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void INV105_inventory_references_no_localization()
    {
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(Inventory)), r => Repo.IsLocalization(r));
        Assert.DoesNotContain(typeof(InventoryModule).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NewDay.Modules.Finance")]
    [InlineData("NewDay.Modules.Payments")]
    [InlineData("NewDay.Modules.Ledger")]
    [InlineData("NewDay.Kernel")]
    [InlineData("NewDay.Kernel.Abstractions")]
    public void INV105_finance_and_the_modules_below_inventory_never_reference_it(string project) =>
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(project)), r => Repo.Name(r) == Inventory);

    [Fact]
    public void INV105_the_finance_assembly_references_no_inventory_type()
    {
        Assert.DoesNotContain(typeof(FinanceModule).Assembly.GetReferencedAssemblies(), a => a.Name == Inventory);
        Assert.Contains(typeof(FinanceModule).Assembly.GetName().Name, typeof(InventoryModule).Assembly.GetReferencedAssemblies().Select(a => a.Name));
        Assert.Equal(typeof(FinanceModule).Assembly, typeof(FinanceSlots).Assembly);
        Assert.Equal(typeof(FinanceModule).Assembly, typeof(AccountUse).Assembly);
    }
}
