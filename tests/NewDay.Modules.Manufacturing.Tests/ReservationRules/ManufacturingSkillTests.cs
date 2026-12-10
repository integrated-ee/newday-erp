using NewDay.Architecture.Tests;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §4 (Skills) and decision 6 for Manufacturing: the module's
/// skill (<c>src/NewDay.Modules.Manufacturing/skill.md</c>, shipped with the module as Orders' and Planning's are) gains the
/// spec's sentence on the reservation rule and says that changing a binding is a person's job, which an agent may suggest.
/// </summary>
public sealed class ManufacturingSkillTests
{
    private static string Skill()
    {
        var path = Path.Combine(Repo.Root, "src", "NewDay.Modules.Manufacturing", "skill.md");
        Assert.True(File.Exists(path), $"The Manufacturing module skill must ship at {path} (reservation rules, Model §4).");
        return File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Fact]
    public void Skill_release_reserves_by_the_rule_and_production_reserve_sets_a_line_yourself()
    {
        // Model §4, Skills: the sentence word for word.
        Assert.Contains(
            "Release reserves by the company's reservation rule. Use `production.reserve` to set a line's reservation yourself; never release and re-reserve to get around the rule.",
            Skill().Replace("\n", " ", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Skill_changing_the_binding_is_a_persons_job_and_the_agent_may_suggest_it()
    {
        // Decision 6.
        var lines = Skill().Split('\n').Where(l => l.Contains("rule-binding.set", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.Contains("person", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("suggest", Skill(), StringComparison.OrdinalIgnoreCase);
    }
}
