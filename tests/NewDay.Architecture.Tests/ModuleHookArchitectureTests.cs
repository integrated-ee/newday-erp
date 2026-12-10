using System.Text.RegularExpressions;
using NewDay.Host;

namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/platform-hooks-invites.md W1, W2 (#263): the host and the platform projects know no business module.
/// Modules reach the host only through <see cref="IHostedModule"/>; the composition root (NewDay.Server) is the one
/// product project that names them.
/// </summary>
public sealed class ModuleHookArchitectureTests
{
    private const string ModulePrefix = "NewDay.Modules.";

    /// <summary>Platform projects: they serve every module and may reference none.</summary>
    private static readonly string[] Platform =
        ["NewDay.Kernel.Abstractions", "NewDay.Kernel", "NewDay.Kernel.Testing", "NewDay.Contracts", "NewDay.Host", "NewDay.Plugins", "NewDay.ServiceDefaults"];

    /// <summary>The platform projects as theory data.</summary>
    public static TheoryData<string> PlatformProjects() => new(Platform);

    private static string Project(string name) =>
        Repo.ProductProjects.SingleOrDefault(p => Repo.Name(p) == name)
        ?? throw new InvalidOperationException($"No product project {name} under src/.");

    [Fact]
    public void W1_the_host_project_references_no_business_module_even_transitively()
    {
        var modules = Repo.TransitiveReferences(Project("NewDay.Host"))
            .Select(Repo.Name)
            .Where(n => n.StartsWith(ModulePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        // [SCENARIO] Today the host references NewDay.Modules.Documents and, through it, Sales, Finance and Payments.
        Assert.True(modules.Length == 0, "NewDay.Host must reach modules only through IHostedModule; it references " + string.Join(", ", modules));
    }

    [Fact]
    public void W1_the_host_assembly_references_no_business_module_assembly()
    {
        var modules = typeof(NewDayHost).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => n.StartsWith(ModulePrefix, StringComparison.Ordinal))
            .ToArray();

        Assert.True(modules.Length == 0, "The NewDay.Host assembly must not reference " + string.Join(", ", modules));
    }

    [Fact]
    public void W1_no_host_source_names_a_module_namespace()
    {
        // Catches a by-name back door too (Type.GetType("NewDay.Modules.…"), a string in a using alias).
        var folder = Path.GetDirectoryName(Project("NewDay.Host"))!;
        var violations = Repo.SourceFiles(Project("NewDay.Host"))
            .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, line, number: i + 1)))
            .Where(x => x.line.Contains(ModulePrefix, StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(folder, x.f)}:{x.number}: {x.line.Trim()}")
            .ToArray();

        Assert.True(violations.Length == 0, "Host source must not name a module namespace:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [MemberData(nameof(PlatformProjects))]
    public void W2_platform_projects_reference_no_business_module(string project)
    {
        var modules = Repo.TransitiveReferences(Project(project))
            .Select(Repo.Name)
            .Where(n => n.StartsWith(ModulePrefix, StringComparison.Ordinal))
            .ToArray();

        Assert.True(modules.Length == 0, $"{project} must not reference {string.Join(", ", modules)}");
    }

    [Fact]
    public void W2_the_platform_list_is_every_core_project_that_is_not_a_module()
    {
        // Guards the theory above: a new platform project must be added to it on purpose.
        var core = Repo.CoreProjects.Select(Repo.Name)
            .Where(n => !n.StartsWith(ModulePrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(core, Platform.Order(StringComparer.Ordinal).ToArray());
    }
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q3 (#264): invite link keys come from the CSPRNG and are compared in constant
/// time. Timing cannot be measured reliably in a test, so this checks the source: the one comparison point uses
/// <c>CryptographicOperations.FixedTimeEquals</c> and nothing else compares a link key hash by value.
/// </summary>
public sealed partial class InviteKeySourceTests
{
    private static string HostFolder => Path.Combine(Repo.Root, "src", "NewDay.Host");

    private static string IdentityFolder => Path.Combine(HostFolder, "Identity");

    /// <summary>The code of a C# file without its comments, so a doc comment naming an API does not count as using it.</summary>
    private static string Code(string file) =>
        string.Join('\n', BlockComment().Replace(File.ReadAllText(file), " ").Split('\n').Select(line => LineComment().Replace(line, "")));

    [Fact]
    public void Q3_invite_link_keys_draw_from_the_CSPRNG_and_compare_with_FixedTimeEquals()
    {
        var file = Path.Combine(IdentityFolder, "InviteLinkKeys.cs");
        Assert.True(File.Exists(file), "InviteLinkKeys lives in src/NewDay.Host/Identity/InviteLinkKeys.cs (spec Q3).");
        var code = Code(file);

        Assert.Contains("FixedTimeEquals(", code, StringComparison.Ordinal);
        Assert.Contains("RandomNumberGenerator", code, StringComparison.Ordinal);
    }

    [Fact]
    public void Q3_no_identity_source_compares_a_link_key_hash_by_value()
    {
        var violations = Directory.GetFiles(IdentityFolder, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => Code(f).Split('\n').Select((line, i) => (f, line, number: i + 1)))
            .Where(x => HashEquality().IsMatch(x.line) || HashOnRight().IsMatch(x.line) || HashEquals().IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.number}: {x.line.Trim()}")
            .ToArray();

        Assert.True(violations.Length == 0, "Compare link key hashes only through InviteLinkKeys.Matches:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Q3_nothing_in_the_host_uses_System_Random()
    {
        var violations = Directory.GetFiles(HostFolder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(f => Code(f).Split('\n').Select((line, i) => (f, line, number: i + 1)))
            .Where(x => SystemRandom().IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(HostFolder, x.f)}:{x.number}: {x.line.Trim()}")
            .ToArray();

        Assert.True(violations.Length == 0, "Use RandomNumberGenerator, never System.Random:" + Environment.NewLine + string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("if (invitation.LinkKeyHash == Hash(c.LinkKey))", true)]
    [InlineData("return hash != state.LinkKeyHash;", true)]
    [InlineData("ok = string.Equals(state.LinkKeyHash, computed, StringComparison.Ordinal);", true)]
    [InlineData("ok = computed.SequenceEqual(state.LinkKeyHash);", true)]
    [InlineData("if (invitation.LinkKeyHash == null) return;", false)]
    [InlineData("if (c.LinkKeyHash != null && !InviteLinkKeys.IsWellFormedHash(c.LinkKeyHash))", false)]
    [InlineData("var matches = InviteLinkKeys.Matches(invitation.LinkKeyHash, c.LinkKey);", false)]
    [InlineData("state = state with { LinkKeyHash = c.LinkKeyHash };", false)]
    public void Q3_the_scan_finds_value_comparisons_and_ignores_null_checks(string line, bool flagged) =>
        Assert.Equal(flagged, HashEquality().IsMatch(line) || HashOnRight().IsMatch(line) || HashEquals().IsMatch(line));

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"//.*$")]
    private static partial Regex LineComment();

    // x.LinkKeyHash == y / x.LinkKeyHash != y, unless y is null.
    [GeneratedRegex(@"LinkKeyHash\s*(==|!=)(?!\s*null\b)")]
    private static partial Regex HashEquality();

    // y == x.LinkKeyHash / y != x.LinkKeyHash, unless y is null.
    [GeneratedRegex(@"(?<!\bnull\s*)(==|!=)\s*[\w.?!]*LinkKeyHash\b")]
    private static partial Regex HashOnRight();

    // Equals(…LinkKeyHash…), x.LinkKeyHash.Equals(…), SequenceEqual(…LinkKeyHash…).
    [GeneratedRegex(@"\b(Equals|SequenceEqual)\s*\([^;\n]*LinkKeyHash\b|LinkKeyHash\??\.(Equals|SequenceEqual)\s*\(")]
    private static partial Regex HashEquals();

    [GeneratedRegex(@"\bnew\s+(System\.)?Random\s*\(|\bRandom\.Shared\b|\bSystem\.Random\b")]
    private static partial Regex SystemRandom();
}
