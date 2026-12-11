using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Turns the MCP <c>explain</c> tool's flat input into the kernel's explain target, or a typed error naming the input member.</summary>
internal static class ExplainInput
{
    internal static (ExplainTarget? Target, TypedError? Error) Target(McpExplainInput input)
    {
        if (input.MaxEntries is { } max && (max < 1 || max > NewDay.Kernel.ExplainRequest.MaxEntriesLimit))
        {
            return Fail("maxEntries", $"maxEntries must be from 1 to {NewDay.Kernel.ExplainRequest.MaxEntriesLimit}.", "range");
        }

        switch (input.Kind)
        {
            case "document":
                return string.IsNullOrWhiteSpace(input.DocumentNo)
                    ? Fail("documentNo", "Name the document number to explain, e.g. SI-1.", "required")
                    : (new DocumentTarget(input.DocumentNo), null);

            case "balance":
                PartyRef? party = null;
                if (input.PartyKind is not null || input.PartyId is not null)
                {
                    if (string.IsNullOrWhiteSpace(input.PartyKind))
                    {
                        return Fail("partyKind", "Name the party kind (e.g. customer) together with partyId.", "required");
                    }

                    if (string.IsNullOrWhiteSpace(input.PartyId))
                    {
                        return Fail("partyId", "Name the party id together with partyKind.", "required");
                    }

                    try
                    {
                        party = new PartyRef(input.PartyKind, input.PartyId);
                    }
                    catch (ArgumentException e)
                    {
                        return Fail("partyKind", e.Message, "party");
                    }
                }

                if (party is null && string.IsNullOrWhiteSpace(input.Account))
                {
                    return Fail("account", "A balance needs an account, a party (partyKind and partyId), or both.", "account-or-party");
                }

                if (input.From is { } from && input.To is { } to && from > to)
                {
                    return Fail("from", "from must not be after to.", "date-range");
                }

                return (new BalanceTarget(string.IsNullOrWhiteSpace(input.Account) ? null : input.Account, party, input.From, input.To, WithoutCostObject: input.WithoutCostObject ?? false), null);

            case "entry":
                return input.Sequence is { } entry
                    ? (new EntryTarget(entry), null)
                    : Fail("sequence", "Name the entry's sequence.", "required");

            case "line":
                if (input.Sequence is not { } sequence)
                {
                    return Fail("sequence", "Name the entry's sequence.", "required");
                }

                return input.Line is { } line and >= 0
                    ? (new JournalLineTarget(sequence, line), null)
                    : Fail("line", "Name the line's index in the entry, from 0.", "required");

            default:
                return Fail("kind", "kind must be one of document, balance, entry or line.", "enum");
        }
    }

    private static (ExplainTarget?, TypedError?) Fail(string field, string message, string rule) =>
        (null, CommandGateway.Invalid(message, field, rule));
}
