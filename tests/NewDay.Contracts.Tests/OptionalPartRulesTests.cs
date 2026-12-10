using System.Text.Json.Nodes;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> decision 6 (optional parts, re-review of #272): the contract generator
/// refuses an optional part that names no placeholder (it would never be shown) and texts whose languages disagree on
/// the optional parts, compared as the ordered list of the placeholders each part names.
/// </summary>
public sealed class OptionalPartRulesTests
{
    private static List<string> Problems(string en, string et)
    {
        var problems = new List<string>();
        MessageCatalog.CheckPlaceholders(new JsonObject { ["en"] = en, ["et"] = et }, "X.Code", problems);
        return problems;
    }

    [Fact]
    public void Matching_optional_parts_pass()
    {
        Assert.Empty(Problems("Account[ {account}] does not exist.", "Kontot[ {account}] pole."));
        Assert.Empty(Problems("Reopen {from:date}[, or use {firstOpen:date}].", "Ava {from:date} uuesti[ või kasuta {firstOpen:date}]."));
        Assert.Empty(Problems("No optional part {a}.", "Valikulist osa pole {a}."));
    }

    [Fact]
    public void An_optional_part_without_a_placeholder_is_refused()
    {
        var problems = Problems("Account[ here] {account} does not exist.", "Kontot[ siin] {account} pole.");
        Assert.Contains(problems, p => p.Contains("names no placeholder", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_optional_parts_in_one_language_and_one_in_the_other_are_refused()
    {
        var problems = Problems("Do[ {a}][ {b}].", "Tee[ {a} {b}].");
        Assert.Contains(problems, p => p.Contains("optional parts", StringComparison.Ordinal));
    }

    [Fact]
    public void Optional_parts_in_another_order_are_refused()
    {
        var problems = Problems("Do[ {a}] and[ {b}].", "Tee[ {b}] ja[ {a}].");
        Assert.Contains(problems, p => p.Contains("optional parts", StringComparison.Ordinal));
    }

    [Fact]
    public void An_unclosed_or_nested_part_is_refused()
    {
        Assert.Contains(Problems("Do[ {a}.", "Tee[ {a}."), p => p.Contains("not closed or is nested", StringComparison.Ordinal));
        Assert.Contains(Problems("Do[ [{a}]].", "Tee[ [{a}]]."), p => p.Contains("not closed or is nested", StringComparison.Ordinal));
    }
}
