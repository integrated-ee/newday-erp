using System.Reflection;
using NewDay.Architecture.Tests;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md OR206 and ADR 0033 item 1: NewDay.Modules.Orders is country-neutral core; it depends on Finance,
/// Purchasing, Sales and Inventory, and none of them depends on it, so a service company runs without stock. That
/// Localization.EE holds the GOODS order setup is proved by <see cref="PostingSetupTests"/> (Decision9).
/// </summary>
public sealed class OrdersArchitectureTests
{
    private const string Orders = "NewDay.Modules.Orders";

    private static string Project(string name) => Assert.Single(Repo.ProductProjects, p => Repo.Name(p) == name);

    [Fact]
    public void OR206_the_orders_module_is_a_core_project_and_its_source_names_no_country_authority_or_format()
    {
        Assert.Contains(Orders, Repo.CoreProjects.Select(Repo.Name));
        Assert.Contains(Orders, Repo.NeutralSourceProjects.Select(Repo.Name));

        var violations = Repo.SourceFiles(Project(Orders))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (file: f, number: i + 1, line)))
            .SelectMany(x => CountryTerms.FindIn(x.line).Select(term => $"{Path.GetRelativePath(Repo.Root, x.file)}:{x.number}: '{term}'"))
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void OR206_orders_type_and_member_names_mention_no_country()
    {
        var assembly = typeof(OrdersModule).Assembly;
        Assert.Equal(Orders, assembly.GetName().Name);
        var violations = assembly.GetTypes()
            .SelectMany(t => new[] { t.FullName ?? t.Name }.Concat(t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => $"{t.Name}.{m.Name}")))
            .Where(name => CountryTerms.FindIn(name).Any())
            .ToArray();
        Assert.Empty(violations);
    }

    [Fact]
    public void OR206_orders_references_no_localization()
    {
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(Orders)), r => Repo.IsLocalization(r));
        Assert.DoesNotContain(typeof(OrdersModule).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NewDay.Modules.Purchasing")]
    [InlineData("NewDay.Modules.Sales")]
    [InlineData("NewDay.Modules.Finance")]
    [InlineData("NewDay.Modules.Inventory")]
    [InlineData("NewDay.Modules.Ledger")]
    [InlineData("NewDay.Kernel")]
    [InlineData("NewDay.Kernel.Abstractions")]
    public void OR206_purchasing_sales_and_the_modules_below_never_reference_orders(string project) =>
        Assert.DoesNotContain(Repo.TransitiveReferences(Project(project)), r => Repo.Name(r) == Orders);

    [Fact]
    public void OR206_orders_depends_on_finance_purchasing_sales_and_inventory_not_the_other_way_round()
    {
        var referenced = typeof(OrdersModule).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        foreach (var assembly in new[] { typeof(FinanceModule).Assembly, typeof(PurchasingModule).Assembly, typeof(SalesModule).Assembly, typeof(InventoryModule).Assembly })
        {
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name == Orders);
        }

        Assert.Contains(typeof(InventoryModule).Assembly.GetName().Name, referenced);
        Assert.Contains(typeof(PurchasingModule).Assembly.GetName().Name, referenced);
    }

    [Fact]
    public void ADR0033_the_receipt_match_slot_is_purchasings_own()
    {
        // Purchasing declares the slot; Orders only provides it (ADR 0033 item 3).
        Assert.Equal(typeof(PurchasingModule).Assembly, typeof(PurchasingSlots).Assembly);
        Assert.Equal("purchase.receipt-match", PurchasingSlots.ReceiptMatch.Name);
    }
}
