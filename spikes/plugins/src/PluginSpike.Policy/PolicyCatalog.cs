namespace PluginSpike.Policy;

/// <summary>
/// The policy examples from the design doc (Policies; UI and UX; Untrusted input), written once
/// in each candidate language. The tests require both versions to decide every scenario the same way.
/// </summary>
public static class PolicyCatalog
{
    /// <summary>Design doc: agent-submitted purchase.post-invoice over €5,000, or a price variance over 2%, needs the Purchasing lead.</summary>
    public static readonly PolicyRule PurchaseInvoiceApproval = new(
        Id: "purchase-invoice-approval",
        AppliesTo: CommandTypes.PostPurchaseInvoice,
        Summary: "Agent-submitted purchase invoice over EUR 5,000 or price variance over 2% needs the Purchasing lead",
        Cel: "actor.kind == 'agent' && (payload.amount > 5000.0 || payload.maxPriceVariancePct > 2.0)",
        JsonLogic: """
            {"and": [
              {"==": [{"var": "actor.kind"}, "agent"]},
              {"or": [
                {">": [{"var": "payload.amount"}, 5000]},
                {">": [{"var": "payload.maxPriceVariancePct"}, 2]}
              ]}
            ]}
            """,
        Outcome: PolicyOutcome.RequireApproval("PurchasingLead"));

    /// <summary>Design doc (extension package example): auto-approve RFQs under €1,000; larger ones need the Purchasing lead.</summary>
    public static readonly PolicyRule RfqAutoApprove = new(
        Id: "rfq-auto-approve-under-1000",
        AppliesTo: CommandTypes.CreateRfq,
        Summary: "RFQs under EUR 1,000 run automatically; from EUR 1,000 they need the Purchasing lead",
        Cel: "payload.estimatedAmount >= 1000.0",
        JsonLogic: """{">=": [{"var": "payload.estimatedAmount"}, 1000]}""",
        Outcome: PolicyOutcome.RequireApproval("PurchasingLead"));

    /// <summary>Design doc (consequence classes): bank account changes never auto-run when they come from a document or an agent, and need two people.</summary>
    public static readonly PolicyRule BankAccountFromDocument = new(
        Id: "bank-account-change-two-people",
        AppliesTo: CommandTypes.ChangeVendorBankAccount,
        Summary: "A vendor bank account change from a document or an agent needs two Finance approvers",
        Cel: "provenance.source == 'document' || actor.kind == 'agent'",
        JsonLogic: """
            {"or": [
              {"==": [{"var": "provenance.source"}, "document"]},
              {"==": [{"var": "actor.kind"}, "agent"]}
            ]}
            """,
        Outcome: PolicyOutcome.RequireApproval("Finance", approvers: 2));

    /// <summary>Design doc (defaults are conservative): a suggest-only agent needs approval for every command.</summary>
    public static readonly PolicyRule SuggestOnlyAgent = new(
        Id: "suggest-only-agent",
        AppliesTo: "*",
        Summary: "Every command from a suggest-only agent needs its owner's approval",
        Cel: "actor.kind == 'agent' && actor.autonomy == 'suggestOnly'",
        JsonLogic: """
            {"and": [
              {"==": [{"var": "actor.kind"}, "agent"]},
              {"==": [{"var": "actor.autonomy"}, "suggestOnly"]}
            ]}
            """,
        Outcome: PolicyOutcome.RequireApproval("AgentOwner"));

    public static IReadOnlyList<PolicyRule> All { get; } =
        [PurchaseInvoiceApproval, RfqAutoApprove, BankAccountFromDocument, SuggestOnlyAgent];
}
