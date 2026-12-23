using System.Reflection;
using System.Xml.Linq;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Contracts;
using NewDay.Modules.Crm;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;
using NewDay.ServiceDefaults;

namespace NewDay.Architecture.Tests;

/// <summary>Issue #166: the core references no country. Countries live only in NewDay.Localization.* projects.</summary>
public sealed class CountryNeutralityTests
{
    private static readonly Assembly[] CoreAssemblies =
    [
        typeof(IKernel).Assembly,
        typeof(ModuleCatalog).Assembly,
        typeof(InMemoryKernel).Assembly,
        typeof(NewDayHost).Assembly,
        typeof(ContractSet).Assembly,
        typeof(FinanceModule).Assembly,
        typeof(DocumentsModule).Assembly,
        typeof(SalesModule).Assembly,
        typeof(ContractsModule).Assembly,
        typeof(CrmModule).Assembly,
        typeof(EInvoicingModule).Assembly,
        typeof(PaymentsModule).Assembly,
        typeof(LedgerModule).Assembly,
        typeof(PurchasingModule).Assembly,
        typeof(ProjectsModule).Assembly,
        typeof(NewDay.Modules.Banking.BankModule).Assembly,
        typeof(TaxReturnsModule).Assembly, // spec slice-3/tax-returns K63
        typeof(ReportingModule).Assembly,
        typeof(NewDay.Modules.Inventory.InventoryModule).Assembly, // spec inventory
        typeof(NewDay.Modules.Orders.OrdersModule).Assembly, // spec orders
        typeof(NewDay.Modules.Manufacturing.ManufacturingModule).Assembly, // spec manufacturing (MF196)
        typeof(NewDay.Modules.Planning.PlanningModule).Assembly, // spec planning (MRP84)
        typeof(NewDay.Modules.SalesAssistant.SalesAssistantModule).Assembly, // spec sales-assistant (decision 1)
        typeof(NewDay.Plugins.WasmPluginHost).Assembly, // spec wasm-plugin-host (#35)
        typeof(ServiceDefaultsExtensions).Assembly,
    ];

    [Fact]
    public void The_core_project_list_covers_the_kernel_host_and_modules()
    {
        var names = Repo.CoreProjects.Select(Repo.Name).ToArray();

        Assert.Contains("NewDay.Kernel.Abstractions", names);
        Assert.Contains("NewDay.Kernel", names);
        Assert.Contains("NewDay.Kernel.Testing", names);
        Assert.Contains("NewDay.Host", names);
        Assert.Contains("NewDay.Modules.Finance", names);
        Assert.DoesNotContain(names, n => n.StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal));
        Assert.Contains("NewDay.AppHost", Repo.NeutralSourceProjects.Select(Repo.Name));
        // The reflection checks cover every core project: a new core project must be added to CoreAssemblies.
        Assert.Equal(names.Order(StringComparer.Ordinal), CoreAssemblies.Select(a => a.GetName().Name!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Core_projects_do_not_reference_localization_projects_even_transitively()
    {
        var violations = Repo.CoreProjects
            .SelectMany(p => Repo.TransitiveReferences(p)
                .Where(r => Repo.Name(r).StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal))
                .Select(r => $"{Repo.Name(p)} -> {Repo.Name(r)}"))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Core_assemblies_do_not_reference_localization_assemblies()
    {
        var violations = CoreAssemblies
            .SelectMany(a => a.GetReferencedAssemblies()
                .Where(r => r.Name!.StartsWith(Repo.LocalizationPrefix, StringComparison.Ordinal))
                .Select(r => $"{a.GetName().Name} -> {r.Name}"))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Core_source_mentions_no_country_authority_or_format()
    {
        var violations = Repo.NeutralSourceProjects
            .SelectMany(Repo.SourceFiles)
            .SelectMany(file => File.ReadLines(file).Select((line, i) => (file, line, number: i + 1)))
            .SelectMany(x => CountryTerms.FindIn(x.line).Select(term => $"{Path.GetRelativePath(Repo.Root, x.file)}:{x.number}: '{term}'"))
            .ToArray();

        Assert.Empty(violations);
    }

    /// <summary>
    /// The one file of the core that holds country codes: the list of all countries. It is data, not a rule: no code in it is
    /// treated specially (docs/adr/0065-country-codes-are-data.md, #903). Any other exception needs a decision of its own.
    /// </summary>
    private const string AllCountries = "src/NewDay.Modules.Finance/country-codes.txt";

    [Fact]
    public void Core_text_data_mentions_no_country_except_the_list_of_all_countries()
    {
        var files = Repo.NeutralSourceProjects
            .Select(p => Path.GetDirectoryName(p)!)
            .SelectMany(folder => Directory.GetFiles(folder, "*.txt", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj")))
            .Where(f => File.ReadLines(f).Any(line => CountryTerms.FindIn(line).Any()))
            .Select(f => Path.GetRelativePath(Repo.Root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .ToArray();

        Assert.Equal([AllCountries], files);
        // Codes alone, in one form: nothing in the file says anything about a country but its code.
        Assert.All(File.ReadLines(Path.Combine(Repo.Root, AllCountries)).Where(l => l[0] != '#'), l => Assert.Matches("^[A-Z]{2}( = [A-Z]{2})?$", l));
    }

    [Fact]
    public void Core_type_and_member_names_mention_no_country()
    {
        var violations = CoreAssemblies
            .SelectMany(a => a.GetTypes())
            .SelectMany(t => new[] { t.FullName ?? t.Name }.Concat(t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => $"{t.Name}.{m.Name}")))
            .Where(name => CountryTerms.FindIn(name).Any())
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Core_projects_reference_no_country_specific_packages()
    {
        var violations = Repo.NeutralSourceProjects
            .SelectMany(p => XDocument.Load(p).Descendants("PackageReference").Select(r => (project: Repo.Name(p), package: r.Attribute("Include")!.Value)))
            .Where(x => CountryTerms.FindIn(x.package).Any())
            .Select(x => $"{x.project} -> {x.package}")
            .ToArray();

        Assert.Empty(violations);
    }

    [Theory]
    [InlineData("Send the e-arve to EMTA", "e-arve", "EMTA")]
    [InlineData("var kmd = Build(KMD INF);", "KMD INF")]
    [InlineData("Country = \"EE\"", "EE")]
    [InlineData("query the Äriregister over X-tee", "Äriregister", "X-tee")]
    [InlineData("An Estonian company", "Estonia")]
    [InlineData("Import the ECB rates except on TARGET closing days", "ECB", "TARGET")]
    [InlineData("new XbrlNamespace(\"et-gaap\", \"http://xbrl.eesti.ee/taxonomy/\")", "et-gaap", "xbrl.eesti.ee")]
    public void The_scanner_finds_country_terms(string text, params string[] expected) =>
        Assert.Equal(expected, CountryTerms.FindIn(text));

    [Theory]
    [InlineData("var fee = estimate.Feed();")]
    [InlineData("ESTIMATED total; Freestyle; Eerie; KMDX; RIKS")]
    [InlineData("the EU VAT directive and ISO 3166 codes")]
    [InlineData("var target = TargetFramework; ECBX; Target date")]
    public void The_scanner_ignores_ordinary_words(string text) =>
        Assert.Empty(CountryTerms.FindIn(text));
}

/// <summary>Issue #157: nothing in the product needs Azure to start; Azure is a deployment target, not a dependency.</summary>
public sealed class NoAzureDependencyTests
{
    [Fact]
    public void No_product_project_references_an_Azure_package()
    {
        var packages = Repo.ProductProjects
            .SelectMany(p => XDocument.Load(p).Descendants("PackageReference").Select(r => $"{Repo.Name(p)} -> {r.Attribute("Include")!.Value}"))
            .Concat(XDocument.Load(Path.Combine(Repo.Root, "Directory.Packages.props")).Descendants("PackageVersion").Select(r => "central -> " + r.Attribute("Include")!.Value));

        Assert.DoesNotContain(packages, p => p.Contains("Azure", StringComparison.OrdinalIgnoreCase));
    }
}
