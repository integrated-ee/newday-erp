using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// The kernel's handler of <c>rule-binding.set</c> (docs/specs/rule-bindings.md §4, decisions 4, 5 and 9): a pure function
/// of the command and the read context. Only a person binds a company's decision rule; the slot and the provider come
/// from the catalog (<see cref="IReadContext.DescribeSlot"/>); an unchanged result saves nothing.
/// </summary>
internal static class RuleBindingHandlers
{
    /// <summary>The most characters of the optional reason (erratum RBE15 ruling 2).</summary>
    public const int MaxReasonLength = RuleBindings.MaxReasonLength;

    private static string SetCommand => ContractNameAttribute.Of(typeof(SetRuleBinding))!;

    public static Decision Set(SetRuleBinding c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            // Decision 9: an agent may only suggest a change, never run it.
            return Decision.Refuse(new TypedError(
                RuleBindingErrorCodes.NeedsPerson, "Only a person can choose who answers a company's decision rule.", rule: "person-required"));
        }

        if (reads.Context.Company.Value == Guid.Empty)
        {
            // A binding is a company's choice: there is no tenant-wide binding (decision 13).
            return Decision.Refuse(new TypedError(
                AccessErrorCodes.CompanyRequired,
                "A rule binding belongs to a company; send rule-binding.set for one company.",
                "companyId",
                "company-required"));
        }

        if (c.Reason is { Length: > MaxReasonLength })
        {
            return Decision.Refuse(new TypedError(
                RuleBindingErrorCodes.ReasonTooLong,
                string.Create(CultureInfo.InvariantCulture, $"The reason has {c.Reason.Length} characters; give at most {MaxReasonLength}."),
                "reason",
                "max-length",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = MaxReasonLength.ToString(CultureInfo.InvariantCulture) }));
        }

        var slot = c.Slot is null ? null : reads.DescribeSlot(c.Slot);
        if (slot is null)
        {
            return Decision.Refuse(new TypedError(
                RuleBindingErrorCodes.SlotUnknown,
                $"No installed module declares or provides a slot '{c.Slot}'.",
                "slot",
                "rule-declared",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["slot"] = c.Slot ?? string.Empty }));
        }

        if (!slot.IsRule)
        {
            return Decision.Refuse(new TypedError(
                RuleBindingErrorCodes.SlotNotBindable,
                $"Slot '{slot.Name}' is not a decision rule; a company cannot choose who answers it.",
                "slot",
                "rule-declared",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["slot"] = slot.Name }));
        }

        if (!string.Equals(c.Provider, RuleBindings.BuiltIn, StringComparison.Ordinal) && !slot.RuleProviders.Contains(c.Provider, StringComparer.Ordinal))
        {
            var known = string.Join(",", new[] { RuleBindings.BuiltIn }.Concat(slot.RuleProviders.Order(StringComparer.Ordinal)));
            return Decision.Refuse(new TypedError(
                RuleBindingErrorCodes.ProviderUnknown,
                $"'{c.Provider}' is not a provider of the rule {slot.Name}; choose one of {known}.",
                "provider",
                "provider-registered",
                new SuggestedCommand(SetCommand, $"Bind {slot.Name} to {RuleBindings.BuiltIn} or to one of its providers."),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["slot"] = slot.Name, ["provider"] = c.Provider ?? string.Empty, ["known"] = known }));
        }

        // Decision 5: no record means built-in; an unchanged result saves nothing.
        var record = RuleBindings.RecordOf(reads.Context.Company, slot.Name);
        var current = reads.Get<RuleBindingState>(record)?.Provider ?? RuleBindings.BuiltIn;
        return string.Equals(current, c.Provider, StringComparison.Ordinal)
            ? Decision.None
            : Decision.Save(record, new RuleBindingState(slot.Name, c.Provider!));
    }

    /// <summary>Refuses <c>record.restore-version</c> of a binding: it would bypass the person check and the provider check (decision 9).</summary>
    public static Decision RefuseRestore() => Decision.Refuse(new TypedError(
        RuleBindingErrorCodes.RestoreNotSupported,
        "A rule binding is not set back to an earlier version; bind the rule again with rule-binding.set.",
        "record",
        "binding-change-by-command",
        new SuggestedCommand(SetCommand, "Bind the rule to the provider the earlier version named.")));
}
