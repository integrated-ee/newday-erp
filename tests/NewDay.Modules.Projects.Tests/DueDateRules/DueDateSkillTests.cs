namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §4 (Skills) and decision 6 for Sales and Purchasing: each
/// module's skill (<c>src/NewDay.Modules.{Sales,Purchasing}/skill.md</c>, shipped with the module as Orders' and Banking's
/// are) gains the spec's sentence on the due-date rule and says that changing a binding is a person's job, which an
/// agent may suggest.
/// </summary>
public sealed class DueDateSkillTests
{
    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NewDay.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (NewDay.slnx) was not found.");
    }

    private static string Skill(string module)
    {
        var path = Path.Combine(Root(), "src", "NewDay.Modules." + module, "skill.md");
        Assert.True(File.Exists(path), $"The {module} module skill must ship at {path} (due-date rule, Model §4).");
        return File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("Purchasing")]
    public void Skill_leaves_dueDate_out_to_use_the_companys_rule(string module)
    {
        // Model §4, Skills: the sentence word for word.
        Assert.Contains(
            "Leave `dueDate` out to use the company's due-date rule; give it only when the person or the document states it.",
            Skill(module).Replace("\n", " ", StringComparison.Ordinal),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("Purchasing")]
    public void Skill_changing_the_binding_is_a_persons_job_and_the_agent_may_suggest_it(string module)
    {
        // Decision 6.
        var skill = Skill(module);
        var lines = skill.Split('\n').Where(l => l.Contains("rule-binding.set", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.Contains("person", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("suggest", skill, StringComparison.OrdinalIgnoreCase);
    }
}
