using NewDay.Kernel;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// BANK ENTRY RULES PENDING MEMBERS (test-first, #549). docs/specs/bank-entry-rules.md adds members to Banking types that
/// already exist: <c>BankEntryProposal.Provider</c>, <c>.Source</c> and <c>.ExternalRef</c> (last, default null);
/// <c>BankEntryState.Replacement</c> and <c>.ReplacementBy</c> (last, default null); <c>BankEntries.ProposalOf</c>;
/// <c>BankProposalRules.BuiltIn</c>, <c>.Check</c>, <c>.Problems</c>, <c>.Custom</c> and <c>.External</c>; and the
/// <c>proposedBy</c> column of <c>bank-proposal.list</c> and <c>proposedBy</c>, <c>proposalExternalRef</c> and
/// <c>proposedByActor</c> of the entry record. A test project cannot add them, so the tests reach them through these
/// helpers. Each body throws until the member exists. THE IMPLEMENTATION REPLACES EACH BODY WITH THE EXPRESSION IN ITS
/// COMMENT (adapting only the shape of <see cref="Problems"/>' tuple to the type it returns), and changes nothing else in
/// the tests.
/// </summary>
public static class PendingBank
{
    /// <summary>The rule code a provider answers when it matched its own way.</summary>
    public const string Custom = "custom";

    /// <summary>The rule code of a proposal stored by <c>bank-entry.propose</c>.</summary>
    public const string External = "external";

    private static NotImplementedException Pending(string member) => new($"Bank entry rules pending member: {member} (#549).");

    // ---- BankEntryProposal ------------------------------------------------------------------------------------------------

    /// <summary><c>new BankEntryProposal(kind, rule, party, paymentNo, applications, provider, source, externalRef)</c></summary>
    public static BankEntryProposal Proposal(
        BankProposalKind kind,
        string rule,
        PartyRef? party,
        string? paymentNo,
        IReadOnlyList<PaymentApplication> applications,
        string? provider = null,
        string? source = null,
        string? externalRef = null) =>
        new BankEntryProposal(kind, rule, party, paymentNo, applications, provider, source, externalRef);

    /// <summary><c>proposal.Provider</c></summary>
    public static string? ProviderOf(BankEntryProposal proposal) => proposal.Provider;

    /// <summary><c>proposal.Source</c></summary>
    public static string? SourceOf(BankEntryProposal proposal) => proposal.Source;

    /// <summary><c>proposal.ExternalRef</c></summary>
    public static string? ExternalRefOf(BankEntryProposal proposal) => proposal.ExternalRef;

    // ---- BankEntryState and the current proposal --------------------------------------------------------------------------

    /// <summary><c>state.Replacement</c></summary>
    public static BankEntryProposal? ReplacementOf(BankEntryState state) => state.Replacement;

    /// <summary><c>state.ReplacementBy</c></summary>
    public static Actor? ReplacementByOf(BankEntryState state) => state.ReplacementBy;

    /// <summary><c>BankEntries.ProposalOf(state)</c>: <c>state.Replacement ?? state.Entry.Proposal</c>.</summary>
    public static BankEntryProposal? ProposalOf(BankEntryState state) => BankEntries.ProposalOf(state);

    // ---- BankProposalRules ------------------------------------------------------------------------------------------------

    /// <summary><c>BankProposalRules.BuiltIn(request)</c></summary>
    public static BankEntryProposalResult BuiltIn(BankEntryProposalRequest request) => BankProposalRules.BuiltIn(request);

    /// <summary><c>BankProposalRules.Check(request, result)</c>: null when it passes, else the first failure's text.</summary>
    public static string? Check(BankEntryProposalRequest request, BankEntryProposalResult result) => BankProposalRules.Check(request, result);

    /// <summary>
    /// <c>[.. BankProposalRules.Problems(amount, amountDecimals, match).Select(p =&gt; (p.Check, p.Field, p.Text))]</c>: every
    /// failure as (check number 1–6, field, text), in check order.
    /// </summary>
    public static IReadOnlyList<(int Check, string Field, string Text)> Problems(decimal amount, int amountDecimals, BankProposedMatch match) =>
        [.. BankProposalRules.Problems(amount, amountDecimals, match).Select(p => (p.Check, p.Field, p.Text))];

    // ---- reads ------------------------------------------------------------------------------------------------------------

    /// <summary><c>row with { ProposedBy = proposedBy }</c></summary>
    public static BankProposalListRow WithProposedBy(BankProposalListRow row, string proposedBy) => row with { ProposedBy = proposedBy };

    /// <summary><c>row.ProposedBy</c></summary>
    public static string? ProposedByOf(BankProposalListRow row) => row.ProposedBy;

    /// <summary><c>view.ProposedBy</c></summary>
    public static string? ProposedByOf(BankEntryView view) => view.ProposedBy;

    /// <summary><c>view.ProposalExternalRef</c></summary>
    public static string? ProposalExternalRefOf(BankEntryView view) => view.ProposalExternalRef;

    /// <summary><c>view.ProposedByActor</c> (the principal's display name, or its id).</summary>
    public static string? ProposedByActorOf(BankEntryView view) => view.ProposedByActor;
}
