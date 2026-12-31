namespace NewDay.Kernel;

/// <summary>
/// What a company's policy says about unarchiving it (spec company-archive erratum #994), asked before it is archived: the
/// policy cannot be changed while it is. Read from the rules alone, by the precedence of policy-engine decision 4; who has the
/// right to the command is not the kernel's to know.
/// </summary>
internal static class UnarchiveRules
{
    private static readonly string Command = ContractNameAttribute.Of(typeof(UnarchiveCompany))!;

    /// <summary>
    /// The rule by which no person can unarchive the company, or else the one by which not everybody can alone: it asks for a
    /// second person, lets only persons it names, or has a condition. Both null when any person can.
    /// </summary>
    /// <param name="rules">The company's policy rules.</param>
    /// <param name="secondPersonRequired">
    /// False when the company needs no second person: a rule that only asks for approval, without a condition, then keeps nobody
    /// from unarchiving it alone (spec second-person-setting decision 11).
    /// </param>
    public static (PolicyRule? Nobody, PolicyRule? NotEverybody) Of(IReadOnlyList<PolicyRule> rules, bool secondPersonRequired = true)
    {
        (PolicyRule Rule, int Weight)[] matching =
        [
            .. rules
                .Where(r => r.ActorKind == ActorKind.Person)
                .Select(r => (Rule: r, Weight: PlanPolicy.Weight(r, Command)))
                .Where(r => r.Weight is not null)
                .Select(r => (r.Rule, r.Weight!.Value)),
        ];

        // Everybody no rule names (null), and each person one does.
        var everybody = matching.Where(r => r.Rule.ActorId is null).ToArray();
        if (!matching.Select(r => r.Rule.ActorId).Append(null).Distinct(StringComparer.Ordinal)
            .Any(person => MayRun([.. matching.Where(r => r.Rule.ActorId is null || r.Rule.ActorId == person)])))
        {
            return (everybody.Where(r => r.Rule is { Condition: null, Level: AutonomyLevel.SuggestOnly }).MaxBy(r => r.Weight).Rule, null);
        }

        // The rule that applies when no condition holds. A rule with a condition counts whatever its level: one that cannot be
        // evaluated refuses the unarchiving.
        var certain = everybody.Where(r => r.Rule.Condition is null).Select(r => r.Weight).DefaultIfEmpty(-1).Max();
        var holds = secondPersonRequired ? AutonomyLevel.ApprovalRequired : AutonomyLevel.SuggestOnly;
        return (null, everybody
            .Where(r => r.Rule.Condition is not null || (r.Rule.Level <= holds && r.Weight >= certain))
            .OrderBy(r => r.Rule.Level)
            .FirstOrDefault().Rule);
    }

    /// <summary>Whether a person these rules apply to may get past suggest-only, whatever the conditions say.</summary>
    private static bool MayRun((PolicyRule Rule, int Weight)[] rules)
    {
        var stopped = rules.Where(r => r.Rule is { Condition: null, Level: AutonomyLevel.SuggestOnly }).Select(r => r.Weight).DefaultIfEmpty(-1).Max();
        return stopped < 0 || rules.Any(r => r.Rule.Level != AutonomyLevel.SuggestOnly && r.Weight > stopped);
    }
}
