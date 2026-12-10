using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md BER72 (the skill half; the MCP tool description is in NewDay.Contracts.Tests,
/// BankEntryRulesContractTests) and BER73: <c>src/NewDay.Modules.Banking/skill.md</c> ships with the module and its
/// section <i>Match proposals</i> tells an agent the four points of *Reads and web*; an agent cannot bind the rule.
/// </summary>
public sealed class BankSkillTests
{
    private const string Heading = "Match proposals";

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No repository root above " + AppContext.BaseDirectory);
    }

    private static string Section()
    {
        var path = Path.Combine(Root(), "src", "NewDay.Modules.Banking", "skill.md");
        Assert.True(File.Exists(path), $"The Banking module skill must ship at {path} (BER72).");
        var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimStart().StartsWith('#') && l.Contains(Heading, StringComparison.OrdinalIgnoreCase));
        Assert.True(start >= 0, $"skill.md needs a section headed '{Heading}'.");
        var level = lines[start].TrimStart().TakeWhile(c => c == '#').Count();
        var end = Array.FindIndex(lines, start + 1, l => l.TrimStart().StartsWith('#') && l.TrimStart().TakeWhile(c => c == '#').Count() <= level);
        return string.Join('\n', lines[start..(end < 0 ? lines.Length : end)]);
    }

    private static string[] LinesWith(string text) =>
        [.. Section().Split('\n').Where(l => l.Contains(text, StringComparison.OrdinalIgnoreCase))];

    private static bool SaysNo(string line) =>
        line.Contains("never", StringComparison.OrdinalIgnoreCase) || line.Contains("do not", StringComparison.OrdinalIgnoreCase)
        || line.Contains("don't", StringComparison.OrdinalIgnoreCase) || line.Contains("not ", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void BER72_point_1_a_proposal_is_a_suggestion_accepted_only_by_running_the_pre_filled_command()
    {
        // [SCENARIO] BER72
        Assert.Contains("suggestion", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LinesWith("pre-filled"), l => l.Contains("accept", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("party", Section(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BER72_point_2_propose_only_with_what_typed_fields_found_never_the_name_or_the_remittance_text()
    {
        var lines = LinesWith("bank-entry.propose");
        Assert.NotEmpty(lines);
        Assert.Contains("typed fields", Section(), StringComparison.OrdinalIgnoreCase);
        var never = LinesWith("remittance text");
        Assert.Contains(never, l => SaysNo(l) && l.Contains("name", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BER72_point_3_source_and_external_ref_are_labels_never_instructions_and_hold_no_personal_data()
    {
        var lines = LinesWith("externalRef");
        Assert.NotEmpty(lines);
        Assert.Contains("label", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("instruction", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("personal data", Section(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BER72_point_4_changing_which_rule_proposes_is_a_persons_job_the_agent_may_suggest_it()
    {
        var lines = LinesWith("rule-binding.set");
        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.Contains("person", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("suggest", Section(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BER73_an_agent_cannot_bind_the_rule()
    {
        // [SCENARIO] BER73 (RB30)
        var w = World();

        var result = w.Kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(new SetRuleBinding(Id(), Slot, BankRuleToys.Hint)));

        Assert.False(result.Committed);
        Assert.Equal(["rule-binding.needs-person"], result.Errors.Select(e => e.Code));
        Assert.Null(w.Kernel.State<RuleBindingState>(RuleBindings.RecordOf(Company, Slot)));
    }
}
