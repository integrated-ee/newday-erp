using System.Xml.Linq;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Issue #685: the server could not be published because six module projects copied their <c>skill.md</c> to the
/// same path in the output directory (NETSDK1152); in a plain build the copies silently overwrote one another.
/// P1: no two projects of the server copy a file to the same output path. P2: a module's skill goes to the output
/// as <c>skills/&lt;project name&gt;/skill.md</c>, through the <c>Link</c> metadata. P3 (a real publish) is proved
/// by building the container image, not here. These tests read the project files as XML; they build nothing.
/// </summary>
public sealed class OutputFileCollisionTests
{
    private const string ServerProject = "src/NewDay.Server/NewDay.Server.csproj";

    /// <summary>The modules that had a skill when #685 was found; each must keep shipping it.</summary>
    private static readonly string[] ModulesWithSkills =
    [
        "NewDay.Modules.Banking",
        "NewDay.Modules.Manufacturing",
        "NewDay.Modules.Orders",
        "NewDay.Modules.Planning",
        "NewDay.Modules.Purchasing",
        "NewDay.Modules.Sales",
    ];

    // ---- P1 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void P1_no_two_projects_of_the_server_copy_a_file_to_the_same_output_path()
    {
        var copies = ServerClosure()
            .SelectMany(project => CopiedItems.Read(project).Select(item => (Project: Repo.Name(project), Item: item)))
            .ToArray();

        var collisions = Collisions(copies);

        if (collisions.Length > 0)
        {
            Assert.Fail(
                "Projects of the server copy files to the same output path; dotnet publish fails with NETSDK1152 and a "
                + "build keeps only one of them. Give each a distinct Link.\n" + string.Join("\n", collisions));
        }
    }

    [Fact]
    public void P1_the_server_closure_covers_the_server_and_every_module_with_a_skill()
    {
        // Guards P1 against passing vacuously: the reference walk must reach the projects that collided in #685.
        var names = ServerClosure().Select(Repo.Name).ToArray();

        Assert.Contains("NewDay.Server", names);
        Assert.Contains("NewDay.Host", names);
        Assert.Contains("NewDay.Modules.Documents", names);
        foreach (var module in ModulesWithSkills)
        {
            Assert.Contains(module, names);
        }
    }

    [Fact]
    public void P1_the_reader_sees_every_skill_and_the_font_licence_the_server_copies()
    {
        // Guards P1 against passing vacuously: the item reader must see the copy items that exist today,
        // whatever Link they end up with.
        foreach (var module in ModulesWithSkills)
        {
            var items = CopiedItems.Read(ProjectFile(module));
            Assert.True(
                items.Any(i => string.Equals(CopiedItems.Normalize(i.Source), "skill.md", StringComparison.OrdinalIgnoreCase)),
                $"{module} copies its skill.md to the output directory.");
        }

        // The one real item with a Link that is not a skill: it shows the reader honours Link on an actual project
        // file, not only on the synthetic XML of the reader tests below (which cover Link too).
        var documents = CopiedItems.Read(ProjectFile("NewDay.Modules.Documents"));
        Assert.Contains(documents, i => CopiedItems.Normalize(i.OutputPath) == "licenses/LICENSE-Roboto.txt");
    }

    [Fact]
    public void P1_reader_takes_the_link_when_present_and_the_include_otherwise()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="a.txt" CopyToOutputDirectory="PreserveNewest" />
                <None Include="b.txt" CopyToOutputDirectory="Always" Link="docs\b.txt" />
                <Content Include="data\c.json" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Equal(new[] { "a.txt", "docs/b.txt", "data/c.json" }, items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_reader_reads_copy_metadata_written_as_child_elements()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="a.txt">
                  <CopyToOutputDirectory>PreserveNewest</CopyToOutputDirectory>
                  <Link>x\a.txt</Link>
                </None>
                <EmbeddedResource Include="b.txt">
                  <CopyToOutputDirectory>Always</CopyToOutputDirectory>
                </EmbeddedResource>
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Equal(new[] { "x/a.txt", "b.txt" }, items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_reader_ignores_items_that_are_not_copied()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="never.txt" CopyToOutputDirectory="Never" />
                <None Include="plain.txt" />
                <None Include="pack-only.md" Pack="true" PackagePath="" />
                <Compile Include="Code.cs" />
                <None Include="copied.txt" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Equal(new[] { "copied.txt" }, items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_reader_counts_if_different_items()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="a.txt" CopyToOutputDirectory="IfDifferent" />
                <None Include="b.txt">
                  <CopyToOutputDirectory>IfDifferent</CopyToOutputDirectory>
                </None>
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Equal(new[] { "a.txt", "b.txt" }, items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_reader_counts_publish_only_items()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="a.txt" CopyToPublishDirectory="PreserveNewest" />
                <Content Include="b.txt" CopyToPublishDirectory="Always" Link="pub\b.txt" />
                <None Include="c.txt">
                  <CopyToPublishDirectory>IfDifferent</CopyToPublishDirectory>
                </None>
                <None Include="d.txt" CopyToOutputDirectory="Never" CopyToPublishDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Equal(new[] { "a.txt", "pub/b.txt", "c.txt", "d.txt" }, items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_publish_only_items_of_two_projects_collide()
    {
        const string Project = """
            <Project>
              <ItemGroup>
                <None Include="skill.md" CopyToPublishDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """;
        var copies = CopiedItems.Read(Xml(Project), "Project.A").Select(i => (Project: "Project.A", Item: i))
            .Concat(CopiedItems.Read(Xml(Project), "Project.B").Select(i => (Project: "Project.B", Item: i)));

        var collision = Assert.Single(Collisions(copies));
        Assert.Equal("Output path 'skill.md' is copied by Project.A (skill.md), Project.B (skill.md)", collision);
    }

    [Fact]
    public void P1_reader_ignores_never_without_a_publish_setting()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="never.txt" CopyToOutputDirectory="Never" />
                <None Include="never-both.txt" CopyToOutputDirectory="Never" CopyToPublishDirectory="Never" />
                <None Include="never-child.txt">
                  <CopyToOutputDirectory>Never</CopyToOutputDirectory>
                </None>
                <None Include="empty.txt" CopyToOutputDirectory="" CopyToPublishDirectory="" />
              </ItemGroup>
            </Project>
            """), "My.Project");

        Assert.Empty(items);
    }

    [Fact]
    public void P1_reader_expands_the_project_name_and_counts_update_items()
    {
        var items = CopiedItems.Read(Xml("""
            <Project>
              <ItemGroup>
                <None Include="skill.md" CopyToOutputDirectory="PreserveNewest" Link="skills/$(MSBuildProjectName)/skill.md" />
                <None Update="appsettings.json" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>
            </Project>
            """), "NewDay.Modules.Sample");

        Assert.Equal(
            new[] { "skills/NewDay.Modules.Sample/skill.md", "appsettings.json" },
            items.Select(i => CopiedItems.Normalize(i.OutputPath)));
    }

    [Fact]
    public void P1_paths_collide_without_regard_to_case_or_slash_direction()
    {
        var collisions = Collisions(
        [
            Copy("Project.A", "skill.md", @"Skills\Shared\SKILL.md"),
            Copy("Project.B", "skill.md", "skills/shared/skill.md"),
            Copy("Project.C", "notes.txt", @".\notes.txt"),
            Copy("Project.D", "notes.txt", "Notes.TXT"),
            Copy("Project.E", "own.txt", "own.txt"),
            Copy("Project.F", "own2.txt", "other/own.txt"),
        ]);

        Assert.Equal(2, collisions.Length);
        Assert.Contains(collisions, c => c.Contains("Project.A", StringComparison.Ordinal) && c.Contains("Project.B", StringComparison.Ordinal)
            && c.StartsWith("Output path 'Skills/Shared/SKILL.md'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(collisions, c => c.Contains("Project.C", StringComparison.Ordinal) && c.Contains("Project.D", StringComparison.Ordinal)
            && c.StartsWith("Output path 'notes.txt'", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(collisions, c => c.Contains("Project.E", StringComparison.Ordinal) || c.Contains("Project.F", StringComparison.Ordinal));
    }

    [Fact]
    public void P1_paths_in_distinct_folders_do_not_collide()
    {
        var collisions = Collisions(
        [
            Copy("NewDay.Modules.Sales", "skill.md", "skills/NewDay.Modules.Sales/skill.md"),
            Copy("NewDay.Modules.Banking", "skill.md", @"skills\NewDay.Modules.Banking\skill.md"),
        ]);

        Assert.Empty(collisions);
    }

    private static (string Project, CopiedItem Item) Copy(string project, string source, string output) =>
        (project, new CopiedItem(source, output, new XElement("None")));

    // ---- P2 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void P2_every_skill_is_copied_to_skills_project_name_skill_md()
    {
        var withSkill = Repo.ProductProjects
            .Where(p => File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "skill.md")))
            .ToArray();

        // Guards against passing vacuously: the six modules of #685 have a skill.
        foreach (var module in ModulesWithSkills)
        {
            Assert.Contains(module, withSkill.Select(Repo.Name));
        }

        var violations = withSkill.SelectMany(SkillItemViolations).ToArray();

        if (violations.Length > 0)
        {
            Assert.Fail(
                "A project's skill.md must be <None Include=\"skill.md\" CopyToOutputDirectory=\"PreserveNewest\" Pack=\"true\" "
                + "PackagePath=\"\" Link=\"skills\\$(MSBuildProjectName)\\skill.md\" />.\n" + string.Join("\n", violations));
        }
    }

    private static IEnumerable<string> SkillItemViolations(string csproj)
    {
        var name = Repo.Name(csproj);
        var project = XDocument.Load(csproj);
        var items = project.Root!.Descendants()
            .Where(e => e.Name.LocalName == "None"
                && string.Equals(CopiedItems.Normalize(e.Attribute("Include")?.Value ?? ""), "skill.md", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (items.Length != 1)
        {
            yield return $"{name}: expected one <None Include=\"skill.md\"> item, found {items.Length}.";
            yield break;
        }

        var item = items[0];
        var copy = CopiedItems.Metadata(item, "CopyToOutputDirectory");
        if (copy != "PreserveNewest")
        {
            yield return $"{name}: CopyToOutputDirectory is {Show(copy)}, expected \"PreserveNewest\".";
        }

        var pack = CopiedItems.Metadata(item, "Pack");
        if (!string.Equals(pack, "true", StringComparison.OrdinalIgnoreCase))
        {
            yield return $"{name}: Pack is {Show(pack)}, expected \"true\".";
        }

        var packagePath = CopiedItems.Metadata(item, "PackagePath");
        if (packagePath != "")
        {
            yield return $"{name}: PackagePath is {Show(packagePath)}, expected \"\" (the package root).";
        }

        var link = CopiedItems.Metadata(item, "Link");
        if (link is null || CopiedItems.Normalize(link) != "skills/$(MSBuildProjectName)/skill.md")
        {
            yield return $"{name}: Link is {Show(link)}, expected \"skills\\$(MSBuildProjectName)\\skill.md\".";
        }

        var output = CopiedItems.Read(project, name).Where(i => i.Element == item).Select(i => CopiedItems.Normalize(i.OutputPath)).SingleOrDefault();
        if (!string.Equals(output, $"skills/{name}/skill.md", StringComparison.OrdinalIgnoreCase))
        {
            yield return $"{name}: the skill lands at {Show(output)} in the output, expected \"skills/{name}/skill.md\".";
        }
    }

    private static string Show(string? value) => value is null ? "missing" : $"\"{value}\"";

    // ---- helpers ----------------------------------------------------------------------------------------------

    /// <summary>
    /// One line per output path that two or more distinct projects copy to, naming the path and the projects.
    /// Paths compare without regard to case or slash direction.
    /// </summary>
    private static string[] Collisions(IEnumerable<(string Project, CopiedItem Item)> copies) => copies
        .GroupBy(c => CopiedItems.Normalize(c.Item.OutputPath), StringComparer.OrdinalIgnoreCase)
        .Where(g => g.Select(c => c.Project).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
        .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => $"Output path '{g.Key}' is copied by "
            + string.Join(", ", g.OrderBy(c => c.Project, StringComparer.Ordinal).Select(c => $"{c.Project} ({c.Item.Source})")))
        .ToArray();

    /// <summary>The server project and every project it references, directly or through other projects.</summary>
    private static IReadOnlyList<string> ServerClosure()
    {
        var server = Path.GetFullPath(Path.Combine(Repo.Root, ServerProject));
        return [server, .. Repo.TransitiveReferences(server).Order(StringComparer.OrdinalIgnoreCase)];
    }

    private static string ProjectFile(string name) => Path.Combine(Repo.Root, "src", name, name + ".csproj");

    private static XDocument Xml(string text) => XDocument.Parse(text);

    /// <summary>An item a project copies to its output directory, with the path the file gets there.</summary>
    private sealed record CopiedItem(string Source, string OutputPath, XElement Element);

    /// <summary>
    /// Reads the items a project file copies to its output or publish directory. Any item type counts (None, Content,
    /// EmbeddedResource, ...) when its CopyToOutputDirectory or CopyToPublishDirectory, as an attribute or a child
    /// element, has any value but empty or Never (PreserveNewest, Always, IfDifferent, ...): a publish-only item takes
    /// part in the NETSDK1152 check too. Its output path is its Link when present, otherwise its Include (or Update).
    /// Conditions are ignored: a conditioned item counts as copied, which can only over-report. Wildcards and unknown
    /// properties are refused rather than guessed, so a new pattern makes the test fail loudly instead of passing silently.
    /// It does not read items inside Choose/When or a Target, ItemDefinitionGroup defaults, items from imported
    /// props/targets, the SDK's implicit items, NuGet contentFiles or an explicit TargetPath metadata, so a green P1 is
    /// not complete proof: a real publish (the image build, P3) covers those.
    /// </summary>
    private static class CopiedItems
    {
        public static IReadOnlyList<CopiedItem> Read(string csproj) => Read(XDocument.Load(csproj), Repo.Name(csproj));

        public static IReadOnlyList<CopiedItem> Read(XDocument project, string projectName)
        {
            var result = new List<CopiedItem>();
            var items = project.Root!.Elements()
                .Where(g => g.Name.LocalName == "ItemGroup")
                .SelectMany(g => g.Elements());

            foreach (var item in items)
            {
                if (!Copies(Metadata(item, "CopyToOutputDirectory")) && !Copies(Metadata(item, "CopyToPublishDirectory")))
                {
                    continue;
                }

                var spec = item.Attribute("Include")?.Value ?? item.Attribute("Update")?.Value;
                if (spec is null)
                {
                    continue;
                }

                var link = Metadata(item, "Link");
                foreach (var source in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (link is null && (source.Contains('*', StringComparison.Ordinal) || source.Contains('?', StringComparison.Ordinal)))
                    {
                        throw new InvalidOperationException(
                            $"{projectName}: the copy item '{source}' uses a wildcard; this test does not expand wildcards. "
                            + "List the files or extend OutputFileCollisionTests.");
                    }

                    var output = Expand(link ?? OutputPathOf(source), projectName);
                    result.Add(new CopiedItem(source, output, item));
                }
            }

            return result;
        }

        /// <summary>True when a copy setting makes MSBuild copy the file: any value but empty or Never.</summary>
        private static bool Copies(string? setting) =>
            !string.IsNullOrWhiteSpace(setting) && !string.Equals(setting.Trim(), "Never", StringComparison.OrdinalIgnoreCase);

        /// <summary>Item metadata written as an attribute or as a child element; null when absent.</summary>
        public static string? Metadata(XElement item, string name) =>
            item.Attribute(name)?.Value ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        /// <summary>Forward slashes, no leading "./", so paths compare without regard to slash direction.</summary>
        public static string Normalize(string path)
        {
            var normalized = path.Trim().Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
            {
                normalized = normalized[2..];
            }

            return normalized;
        }

        /// <summary>
        /// MSBuild (AssignTargetPath) keeps the relative path of a file inside the project folder and only the file name
        /// of one outside it.
        /// </summary>
        private static string OutputPathOf(string include)
        {
            var normalized = Normalize(include);
            return Path.IsPathRooted(include) || normalized.StartsWith("../", StringComparison.Ordinal)
                ? normalized[(normalized.LastIndexOf('/') + 1)..]
                : normalized;
        }

        private static string Expand(string path, string projectName)
        {
            var expanded = path.Replace("$(MSBuildProjectName)", projectName, StringComparison.OrdinalIgnoreCase);
            if (expanded.Contains("$(", StringComparison.Ordinal) || expanded.Contains("%(", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{projectName}: the copy path '{path}' uses a property or metadata this test does not expand. "
                    + "Extend OutputFileCollisionTests.");
            }

            return expanded;
        }
    }
}
