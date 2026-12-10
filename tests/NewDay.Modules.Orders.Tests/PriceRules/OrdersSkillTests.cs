using NewDay.Architecture.Tests;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md PR57 (the skill half) and decision 13: <c>src/NewDay.Modules.Orders/skill.md</c> ships with
/// the module, as Planning's does (MRP86), and its section <i>Prices on order lines</i> tells an agent the five points of
/// <i>Web and agents</i>. The MCP tool descriptions are in NewDay.Contracts.Tests (PriceRulesContractTests).
/// </summary>
public sealed class OrdersSkillTests
{
    private const string Heading = "Prices on order lines";

    private static string Skill()
    {
        var path = Path.Combine(Repo.Root, "src", "NewDay.Modules.Orders", "skill.md");
        Assert.True(File.Exists(path), $"The Orders module skill must ship at {path} (price-rules PR57).");
        return File.ReadAllText(path);
    }

    /// <summary>The section's text: from its heading to the next heading of the same or a higher level.</summary>
    private static string Section()
    {
        var lines = Skill().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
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
    public void PR57_point_1_leave_unitPrice_out_to_use_the_companys_rule_and_simulate_to_see_it()
    {
        // [SCENARIO] PR57
        var lines = LinesWith("unitPrice");
        Assert.Contains(lines, l => l.Contains("leave", StringComparison.OrdinalIgnoreCase) && l.Contains("rule", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("simulat", Section(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PR57_point_2_give_a_price_only_from_the_person_or_a_source_document_and_an_explicit_price_wins()
    {
        Assert.Contains("explicit price always wins", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("source document", Section(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PR57_point_3_never_send_priceRule()
    {
        var lines = LinesWith("priceRule");
        Assert.NotEmpty(lines);
        Assert.Contains(lines, SaysNo);
        Assert.Contains(lines, l => l.Contains("overwrite", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("sales.order-unit-price-required")]
    [InlineData("purchase.unit-price-required")]
    public void PR57_point_4_a_unit_price_refusal_is_a_question_to_the_person_never_a_guess(string code)
    {
        Assert.Contains(code, Section(), StringComparison.Ordinal);
        Assert.Contains("ask the person", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("guess", Section(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(LinesWith("guess"), SaysNo);
    }

    [Fact]
    public void PR57_point_5_changing_the_binding_is_a_persons_job_the_agent_may_suggest_it()
    {
        var lines = LinesWith("rule-binding.set");
        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.Contains("person", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("suggest", Section(), StringComparison.OrdinalIgnoreCase);
    }
}
