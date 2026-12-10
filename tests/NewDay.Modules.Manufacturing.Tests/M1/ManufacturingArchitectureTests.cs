using System.Reflection;
using NewDay.Architecture.Tests;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md MF196: NewDay.Modules.Manufacturing is country-neutral core; Inventory, Orders and Finance do
/// not reference it (decision 2: standard costing is Inventory's, so a reseller runs without Manufacturing). That
/// Localization.EE holds the accounts, groups and series of "Localization" is proved by <see cref="EstonianPackV17Tests"/>.
/// </summary>
public sealed class ManufacturingArchitectureTests
{
    private const string Manufacturing = "NewDay.Modules.Manufacturing";

    private static string Project(string name) => Assert.Single(Repo.ProductProjects, p => Repo.Name(p) == name);

    [Fact]
    public void MF196_the_manufacturing_module_is_a_core_project_and_its_source_names_no_country_authority_or_format()
    {
        Assert.Contains(Manufacturing, Repo.CoreProjects.Select(Repo.Name));
        Assert.Contains(Manufacturing, Repo.NeutralSourceProjects.Select(Repo.Name));

        var violations = Repo.SourceFiles(Project(Manufacturing))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (file: f, number: i + 1, line)))
            .SelectMany(x => CountryTerms.FindIn(x.line).Select(term => $"{Path.GetRelativePath(Repo.Root, x.file)}:{x.number}: '{term}'"))
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void MF196_manufacturing_type_and_member_names_mention_no_country()
    {
        var assembly = typeof(ManufacturingModule).Assembly;
        Assert.Equal(Manufacturing, assembly.GetName().Name);
        var violations = assembly.GetTypes()
            .SelectMany(t => new[] { t.FullName ?? t.Name }.Concat(t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => $"{t.Name}.{m.Name}")))
            .Where(name => CountryTerms.FindIn(name).Any())
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void MF196_manufacturing_references_no_localization()
    {
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(Manufacturing)), r => Repo.IsLocalization(r));
        Assert.DoesNotContain(typeof(ManufacturingModule).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NewDay.Modules.Inventory")]
    [InlineData("NewDay.Modules.Orders")]
    [InlineData("NewDay.Modules.Finance")]
    [InlineData("NewDay.Modules.Purchasing")]
    [InlineData("NewDay.Modules.Sales")]
    [InlineData("NewDay.Modules.Ledger")]
    [InlineData("NewDay.Kernel")]
    [InlineData("NewDay.Kernel.Abstractions")]
    public void MF196_inventory_orders_finance_and_the_modules_below_never_reference_manufacturing(string project) =>
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(project)), r => Repo.Name(r) == Manufacturing);

    [Fact]
    public void MF196_manufacturing_depends_on_inventory_and_finance_not_the_other_way_round()
    {
        var referenced = typeof(ManufacturingModule).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var assembly in new[] { typeof(FinanceModule).Assembly, typeof(InventoryModule).Assembly, typeof(OrdersModule).Assembly })
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name == Manufacturing);
        }

        Assert.Contains(typeof(InventoryModule).Assembly.GetName().Name, referenced);
    }

    [Fact]
    public void Decision2_standard_cost_contracts_live_in_inventory()
    {
        Assert.Equal(typeof(InventoryModule).Assembly, typeof(SetStandardCost).Assembly);
        Assert.Equal(typeof(InventoryModule).Assembly, typeof(ActivateStandardCost).Assembly);
        Assert.Equal(typeof(InventoryModule).Assembly, typeof(CreateCostVersion).Assembly);
        Assert.Equal(typeof(ManufacturingModule).Assembly, typeof(RollUpStandardCost).Assembly);
    }
}
