namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md decision 26 (#549, Villem 9 Dec 2026), the command's own half:
/// <see cref="DefineNumberSeries"/> declares the person rule through <see cref="IPersonCommitRule"/>. Pure, from the
/// command's members alone: a code containing "." gives <c>number-series.needs-person</c> with field <c>code</c>, else a
/// <c>lastSequence</c> above 0 gives it with field <c>lastSequence</c>, else null. A null or empty code is not a member
/// (the handler refuses it <c>number-series.invalid-code</c>); the check never throws. Rule <c>person-required</c>, no
/// suggestion (Errors table). Which actors it applies to is the kernel's (NumberingPersonTests in Orders.Tests).
/// </summary>
public sealed class NumberSeriesPersonRuleTests
{
    private static DefineNumberSeries Define(string? code, long lastSequence, string prefix = "X-") =>
        new(Guid.NewGuid(), code!, prefix, 0, lastSequence);

    [Fact]
    public void DefineNumberSeries_declares_the_person_rule()
    {
        // Decision 26: "DefineNumberSeries implements it".
        Assert.True(typeof(IPersonCommitRule).IsAssignableFrom(typeof(DefineNumberSeries)));
        Assert.Equal("number-series.needs-person", NumberSeriesErrorCodes.NeedsPerson);
    }

    [Theory]
    [InlineData("SI.2026", 0, "code")]
    [InlineData("SI.2026", 5, "code")] // RDN99: the member is named first
    [InlineData("SI.", 0, "code")] // an invalid code the handler would refuse anyway still contains "."
    [InlineData(".X", 0, "code")]
    [InlineData("SI.a.b", 0, "code")]
    [InlineData("TS.1", 9, "code")]
    [InlineData("RC", 41, "lastSequence")] // RDN99
    [InlineData("RC", 1, "lastSequence")]
    [InlineData("RC", long.MaxValue, "lastSequence")]
    [InlineData("", 3, "lastSequence")]
    [InlineData(null, 3, "lastSequence")]
    public void A_member_or_a_continued_series_needs_a_person_with_the_field_of_decision_26(string? code, long lastSequence, string field)
    {
        // [SCENARIO] RDN98, RDN99 (the command's rule): field code for a member, else lastSequence.
        var error = Define(code, lastSequence).PersonRequired();

        Assert.NotNull(error);
        Assert.Equal((NumberSeriesErrorCodes.NeedsPerson, field, "person-required"), (error.Code, error.Field, error.Rule));
        Assert.Null(error.Suggestion);
    }

    [Theory]
    [InlineData("RC", 0)]
    [InlineData("SI", 0)]
    [InlineData("SI-2026", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    [InlineData("RC", -1)] // a negative last sequence is the handler's invalid-format, not a continuation
    public void A_base_starting_at_one_or_a_code_that_is_no_member_needs_no_person(string? code, long lastSequence)
    {
        // Decision 26: "A plain define is the agent's"; "A null or empty code is not a member (null)... the check never throws".
        Assert.Null(Define(code, lastSequence).PersonRequired());
    }

    [Fact]
    public void The_rule_reads_only_the_command_so_equal_commands_give_equal_answers_and_the_prefix_and_width_do_not_matter()
    {
        // Decision 26: "pure, from the command's own members alone". Prefix and width are not part of the rule.
        var a = new DefineNumberSeries(Guid.NewGuid(), "SI.2026", "SI-2026-", 0, 0).PersonRequired();
        var b = new DefineNumberSeries(Guid.NewGuid(), "SI.2026", "", 18, 0).PersonRequired();
        var c = new DefineNumberSeries(Guid.NewGuid(), "RC", "SI-2026-", 18, 0).PersonRequired();

        Assert.Equal((a?.Code, a?.Field, a?.Rule), (b?.Code, b?.Field, b?.Rule));
        Assert.Null(c);
    }
}
