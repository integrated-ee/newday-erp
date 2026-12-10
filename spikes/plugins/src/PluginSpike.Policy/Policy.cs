using System.Text.Json.Nodes;

namespace PluginSpike.Policy;

public enum DecisionKind
{
    Allow = 0,
    RequireApproval = 1,
    Deny = 2,
}

/// <summary>What a matching policy returns: allow, require-approval(role) or deny(reason).</summary>
public sealed record PolicyOutcome(DecisionKind Kind, string? Role, int Approvers, string? Reason)
{
    public static PolicyOutcome Allow { get; } = new(DecisionKind.Allow, null, 0, null);

    public static PolicyOutcome RequireApproval(string role, int approvers = 1) => new(DecisionKind.RequireApproval, role, approvers, null);

    public static PolicyOutcome Deny(string reason) => new(DecisionKind.Deny, null, 0, reason);
}

/// <summary>
/// A policy as data: which command types it applies to (<c>*</c> for all), its condition in
/// both candidate languages, and the outcome when the condition is true.
/// </summary>
public sealed record PolicyRule(string Id, string AppliesTo, string Summary, string Cel, string JsonLogic, PolicyOutcome Outcome);

/// <summary>One required approval: a role and how many distinct people in it must approve.</summary>
public sealed record Approval(string Role, int Approvers);

public sealed record PolicyDecision(
    DecisionKind Kind,
    IReadOnlyList<Approval> Approvals,
    IReadOnlyList<string> MatchedPolicies,
    IReadOnlyList<string> Reasons);

public static class PolicyErrorCodes
{
    public const string ParseError = "POLICY_PARSE_ERROR";
    public const string TypeError = "POLICY_TYPE_ERROR";
    public const string UnknownField = "POLICY_UNKNOWN_FIELD";
    public const string EvaluationFailed = "POLICY_EVALUATION_FAILED";
    public const string UnknownCommand = "POLICY_UNKNOWN_COMMAND";
    public const string EnvelopeMismatch = "POLICY_ENVELOPE_MISMATCH";
}

/// <summary>A condition was refused before use. Carries a stable code like every kernel error.</summary>
public sealed class PolicyCompileException(string code, string message) : Exception($"{code}: {message}")
{
    public string Code { get; } = code;
}

public sealed class PolicyEvaluationException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One condition language: compiles source against a command schema, refusing what does not check.</summary>
public interface IConditionLanguage
{
    string Name { get; }

    /// <summary>Selects this language's source text from a rule.</summary>
    string SourceOf(PolicyRule rule);

    /// <exception cref="PolicyCompileException">The condition does not parse or does not check against the schema.</exception>
    ICondition Compile(string source, CommandSchema schema);
}

public interface ICondition
{
    /// <exception cref="PolicyEvaluationException">The condition failed at run time.</exception>
    bool Evaluate(JsonNode envelope);
}

/// <summary>
/// Evaluates every policy that applies to a command and returns the most restrictive outcome.
/// All conditions are compiled and checked up front, so a broken policy fails at load, not at posting.
/// An evaluation failure fails safe: the command is denied.
/// </summary>
public sealed class PolicyEngine
{
    private readonly Dictionary<string, List<(PolicyRule Rule, ICondition Condition)>> _byCommand = new(StringComparer.Ordinal);
    private readonly HashSet<string> _known;

    public PolicyEngine(IConditionLanguage language, IEnumerable<PolicyRule> rules)
        : this(language, rules, CommandTypes.Envelopes)
    {
    }

    /// <summary>An engine over other command types: each type's envelope record gives its schema.</summary>
    public PolicyEngine(IConditionLanguage language, IEnumerable<PolicyRule> rules, IReadOnlyDictionary<string, Type> envelopes)
    {
        ArgumentNullException.ThrowIfNull(language);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(envelopes);
        Language = language;
        var schemas = envelopes.ToDictionary(e => e.Key, e => CommandSchema.For(e.Key, e.Value), StringComparer.Ordinal);
        _known = [.. schemas.Keys];
        foreach (var rule in rules)
        {
            foreach (var (commandType, schema) in schemas)
            {
                if (rule.AppliesTo != "*" && rule.AppliesTo != commandType)
                {
                    continue;
                }

                var condition = language.Compile(language.SourceOf(rule), schema);
                if (!_byCommand.TryGetValue(commandType, out var list))
                {
                    _byCommand[commandType] = list = [];
                }

                list.Add((rule, condition));
            }
        }
    }

    public IConditionLanguage Language { get; }

    /// <summary>
    /// The most restrictive outcome of every applicable policy. Fails safe: an unknown command
    /// type, an envelope for a different command, or a condition that fails at run time is a deny.
    /// </summary>
    public PolicyDecision Decide(string commandType, JsonNode envelope)
    {
        if (!_known.Contains(commandType))
        {
            return Denied($"{PolicyErrorCodes.UnknownCommand}: no schema for {commandType}");
        }

        if (envelope["commandType"] is not JsonValue t || !t.TryGetValue<string>(out var actual) || actual != commandType)
        {
            return Denied($"{PolicyErrorCodes.EnvelopeMismatch}: envelope is not a {commandType}");
        }

        var kind = DecisionKind.Allow;
        var approvals = new List<Approval>();
        var matched = new List<string>();
        var reasons = new List<string>();

        if (_byCommand.TryGetValue(commandType, out var rules))
        {
            foreach (var (rule, condition) in rules)
            {
                PolicyOutcome outcome;
                try
                {
                    if (!condition.Evaluate(envelope))
                    {
                        continue;
                    }

                    outcome = rule.Outcome;
                }
                catch (PolicyEvaluationException ex)
                {
                    outcome = PolicyOutcome.Deny($"{PolicyErrorCodes.EvaluationFailed}: {rule.Id}: {ex.Message}");
                }

                matched.Add(rule.Id);
                if (outcome.Kind > kind)
                {
                    kind = outcome.Kind;
                }

                if (outcome.Kind == DecisionKind.RequireApproval && outcome.Role is { } role)
                {
                    // The same role required twice keeps the larger count; different roles are each required.
                    var i = approvals.FindIndex(a => a.Role == role);
                    if (i < 0)
                    {
                        approvals.Add(new Approval(role, outcome.Approvers));
                    }
                    else if (approvals[i].Approvers < outcome.Approvers)
                    {
                        approvals[i] = new Approval(role, outcome.Approvers);
                    }
                }

                if (outcome.Reason is { } reason)
                {
                    reasons.Add(reason);
                }
            }
        }

        // Approvals are only meaningful when the result is require-approval; a deny overrides them.
        return new PolicyDecision(kind, kind == DecisionKind.RequireApproval ? approvals : [], matched, reasons);
    }

    private static PolicyDecision Denied(string reason) => new(DecisionKind.Deny, [], [], [reason]);
}
