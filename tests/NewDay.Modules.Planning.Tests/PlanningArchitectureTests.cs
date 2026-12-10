using System.Text.RegularExpressions;
using System.Xml.Linq;
using NewDay.Architecture.Tests;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// MRP43 and MRP84 (docs/specs/planning.md; design rules 2 and 8): NewDay.Modules.Planning reads no clock, uses no
/// randomness and no LLM provider, with no exemption; it names no country; no other module references it. The module's
/// project is created by the implementation, so until then these fail on its absence.
/// </summary>
public sealed partial class PlanningArchitectureTests
{
    private const string Planning = "NewDay.Modules.Planning";

    private static string Project() =>
        Repo.ProductProjects.SingleOrDefault(p => Repo.Name(p) == Planning)
            ?? throw new Xunit.Sdk.XunitException($"src/{Planning}/{Planning}.csproj does not exist yet (the implementation creates it).");

    private static IEnumerable<(string File, int Number, string Line)> CodeLines() =>
        Repo.SourceFiles(Project())
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (Path.GetRelativePath(Repo.Root, f), i + 1, line)));

    // Clocks, randomness and new ids: DateTime.Now/UtcNow/Today, DateTimeOffset.Now/UtcNow, TimeProvider, Random
    // (System.Random, Random.Shared, RandomNumberGenerator), Guid.NewGuid, Stopwatch, Environment.TickCount.
    [GeneratedRegex(@"\bDateTime\s*\.\s*(Now|UtcNow|Today)\b|\bDateTimeOffset\s*\.\s*(Now|UtcNow)\b|\bTimeProvider\b|\bRandom\b|\bRandomNumberGenerator\b|\bGuid\s*\.\s*NewGuid\b|\bStopwatch\b|\bEnvironment\s*\.\s*TickCount")]
    private static partial Regex Nondeterminism();

    // LLM provider interfaces: Documents' IDocumentModel and the AI client abstractions.
    [GeneratedRegex(@"\bIDocumentModel\b|\bIChatClient\b|\bIEmbeddingGenerator\b|\bNewDay\.Modules\.Documents\b|\bMicrosoft\.Extensions\.AI\b|\bAnthropic\b|\bOpenAI\b")]
    private static partial Regex LlmProvider();

    [Fact]
    public void MRP43_planning_reads_no_clock_and_uses_no_randomness()
    {
        // [SCENARIO] MRP43 (architecture part): no exemption, comments included.
        var violations = CodeLines()
            .Where(x => Nondeterminism().IsMatch(x.Line))
            .Select(x => $"{x.File}:{x.Number}: {x.Line.Trim()}")
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void MRP43_planning_uses_no_LLM_provider()
    {
        // [SCENARIO] MRP43: no LLM provider interface, directly or through a project or package reference.
        var violations = CodeLines()
            .Where(x => LlmProvider().IsMatch(x.Line))
            .Select(x => $"{x.File}:{x.Number}: {x.Line.Trim()}")
            .ToArray();
        Assert.Empty(violations);

        Assert.DoesNotContain(Repo.TransitiveReferences(Project()), r => Repo.Name(r) == "NewDay.Modules.Documents");
        var packages = XDocument.Load(Project()).Descendants("PackageReference").Select(p => p.Attribute("Include")?.Value ?? "").ToArray();
        Assert.DoesNotContain(packages, p => LlmProvider().IsMatch(p) || p.Contains(".AI", StringComparison.Ordinal));
    }

    [Fact]
    public void MRP84_planning_is_a_core_project_that_names_no_country()
    {
        // [SCENARIO] MRP84: "Planning names no country code, authority or format"; it is scanned like every core project.
        Assert.Contains(Planning, Repo.CoreProjects.Select(Repo.Name));
        Assert.Contains(Planning, Repo.NeutralSourceProjects.Select(Repo.Name));

        var violations = Repo.SourceFiles(Project())
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (file: f, number: i + 1, line)))
            .SelectMany(x => CountryTerms.FindIn(x.line).Select(term => $"{Path.GetRelativePath(Repo.Root, x.file)}:{x.number}: '{term}'"))
            .ToArray();
        Assert.Empty(violations);
        Assert.DoesNotContain(Repo.TransitiveReferences(Project()), r => Repo.IsLocalization(r));
    }

    [Fact]
    public void MRP84_no_other_module_references_planning()
    {
        // [SCENARIO] MRP84 and "Module": Inventory, Orders, Manufacturing, Purchasing and Finance do not depend on Planning;
        // nor does any other module or localization. Only the composition roots (and the host, which registers modules) may.
        Project();
        var referencing = Repo.ProductProjects
            .Where(p => Repo.Name(p) != Planning)
            .Where(p => Repo.Name(p).StartsWith("NewDay.Modules.", StringComparison.Ordinal) || Repo.IsLocalization(p) || Repo.Name(p).StartsWith("NewDay.Kernel", StringComparison.Ordinal))
            .Where(p => Repo.ProjectReferences(p).Any(r => Repo.Name(r) == Planning))
            .Select(Repo.Name)
            .ToArray();

        Assert.Empty(referencing);
    }

    [Fact]
    public void MRP84_planning_depends_only_on_the_modules_it_reads()
    {
        // "Module": Planning depends on the contracts of Inventory, Orders, Manufacturing, Purchasing and Finance.
        string[] allowed =
        [
            "NewDay.Kernel.Abstractions", "NewDay.Kernel", "NewDay.Contracts", "NewDay.Modules.Inventory", "NewDay.Modules.Orders", "NewDay.Modules.Manufacturing",
            "NewDay.Modules.Purchasing", "NewDay.Modules.Finance", "NewDay.Modules.Sales", "NewDay.Modules.Ledger", "NewDay.Modules.Payments",
        ];

        var direct = Repo.ProjectReferences(Project()).Select(Repo.Name).ToArray();

        Assert.All(direct, r => Assert.Contains(r, allowed));
    }
}
