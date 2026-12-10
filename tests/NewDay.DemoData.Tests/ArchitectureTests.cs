using NewDay.Architecture.Tests;

namespace NewDay.DemoData.Tests;

/// <summary>docs/specs/demo-data.md 1.1: the generator is a tool; nothing in src/ references it.</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void No_product_project_references_the_demo_data_tool()
    {
        Assert.NotEmpty(Repo.ProductProjects);
        Assert.All(Repo.ProductProjects, project =>
            Assert.DoesNotContain("NewDay.DemoData", File.ReadAllText(project), StringComparison.Ordinal));
    }

    [Fact]
    public void The_tool_lives_in_tools_and_is_in_the_solution()
    {
        Assert.True(File.Exists(Path.Combine(Repo.Root, "tools", "NewDay.DemoData", "NewDay.DemoData.csproj")));
        Assert.Contains("tools/NewDay.DemoData/NewDay.DemoData.csproj", File.ReadAllText(Path.Combine(Repo.Root, "NewDay.slnx")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_tool_s_output_carries_no_container_or_test_infrastructure_package()
    {
        // Spec 11: Testcontainers stays in tests. The tool's deps.json (next to newday-demo.dll in its own output folder,
        // built in the same configuration as this test) names every package it loads.
        var testOutput = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = testOutput.Name;
        var configuration = testOutput.Parent!.Name;
        var deps = Path.Combine(Repo.Root, "tools", "NewDay.DemoData", "bin", configuration, framework, "newday-demo.deps.json");
        Assert.True(File.Exists(deps), $"{deps} does not exist; build tools/NewDay.DemoData in {configuration}.");

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(deps));
        var names = json.RootElement.GetProperty("libraries").EnumerateObject().Select(p => p.Name.Split('/')[0])
            .Concat(json.RootElement.GetProperty("targets").EnumerateObject()
                .SelectMany(t => t.Value.EnumerateObject())
                .SelectMany(lib => new[] { lib.Name.Split('/')[0] }
                    .Concat(lib.Value.TryGetProperty("dependencies", out var d) ? d.EnumerateObject().Select(x => x.Name) : [])))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Contains(names, n => n.Equals("newday-demo", StringComparison.OrdinalIgnoreCase));
        string[] forbidden = ["Testcontainers", "Docker.DotNet", "SSH.NET", "SharpZipLib"];
        Assert.All(names, n => Assert.DoesNotContain(forbidden, f => n.StartsWith(f, StringComparison.OrdinalIgnoreCase)));
    }
}
