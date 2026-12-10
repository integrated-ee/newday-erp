using NewDay.Architecture.Tests;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md MRP86 (the module skill): <c>Planning/skill.md</c> ships with the module
/// (<c>src/NewDay.Modules.Planning/skill.md</c>, erratum PE39) and says how to read the plan, improve a cut plan, check it
/// by simulating <c>planning.save-proposals</c>, save it for a person to accept, and never to try to accept.
/// </summary>
public sealed class PlanningSkillTests
{
    private static string Skill()
    {
        var path = Path.Combine(Repo.Root, "src", "NewDay.Modules.Planning", "skill.md");
        Assert.True(File.Exists(path), $"The module skill must ship at {path} (MRP86).");
        return File.ReadAllText(path);
    }

    [Theory]
    [InlineData("planning.requirements")]
    [InlineData("planning.proposals")]
    [InlineData("planning.save-proposals")]
    [InlineData("simulat")]
    [InlineData("planning.accept-proposals")]
    public void MRP86_the_skill_names_the_reads_the_save_its_simulation_and_the_accept_it_must_not_run(string text)
    {
        // [SCENARIO] MRP86
        Assert.Contains(text, Skill(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MRP86_the_skill_says_never_to_accept()
    {
        // [SCENARIO] MRP86: "and never accept". The line naming accept-proposals says not to run it.
        var lines = Skill().Split('\n').Where(l => l.Contains("planning.accept-proposals", StringComparison.Ordinal) || l.Contains("planning_accept_proposals", StringComparison.Ordinal)).ToArray();

        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.Contains("never", StringComparison.OrdinalIgnoreCase) || l.Contains("do not", StringComparison.OrdinalIgnoreCase) || l.Contains("don't", StringComparison.OrdinalIgnoreCase));
    }
}
