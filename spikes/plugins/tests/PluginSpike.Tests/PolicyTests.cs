using System.Text.Json.Nodes;
using PluginSpike.Policy;

namespace PluginSpike.Tests;

/// <summary>The design doc's policy examples decide every scenario the same way in CEL and in JsonLogic.</summary>
public class PolicyTests
{
    private static readonly Actor User = new(ActorKind.User, "user:mari", Autonomy.AutoRunSilent);
    private static readonly Actor Agent = new(ActorKind.Agent, "agent:invoice-matching", Autonomy.AutoRunWithNotice);
    private static readonly Actor SuggestOnlyAgent = new(ActorKind.Agent, "agent:new-buyer", Autonomy.SuggestOnly);
    private static readonly Provenance Ui = new(InputSource.Ui, null);
    private static readonly Provenance Api = new(InputSource.Api, null);
    private static readonly Provenance Pdf = new(InputSource.Document, "doc:7f3a");

    private static readonly Dictionary<string, PolicyEngine> Engines = new()
    {
        ["CEL"] = new PolicyEngine(new CelLanguage(), PolicyCatalog.All),
        ["JsonLogic"] = new PolicyEngine(new JsonLogicLanguage(), PolicyCatalog.All),
    };

    private static (string CommandType, JsonNode Envelope) Invoice(Actor actor, decimal amount, decimal variancePct) =>
        (CommandTypes.PostPurchaseInvoice, CommandSchema.ToJson(new CommandEnvelope<PostPurchaseInvoice>(
            CommandTypes.PostPurchaseInvoice, "ND01", actor, Pdf,
            new PostPurchaseInvoice("V-300", "INV-88812", new DateOnly(2026, 11, 2), "EUR", amount, variancePct))));

    private static (string CommandType, JsonNode Envelope) Rfq(Actor actor, decimal estimate) =>
        (CommandTypes.CreateRfq, CommandSchema.ToJson(new CommandEnvelope<CreateRfq>(
            CommandTypes.CreateRfq, "ND01", actor, Api, new CreateRfq("ITM-100", 500m, estimate, "EUR"))));

    private static (string CommandType, JsonNode Envelope) BankChange(Actor actor, Provenance provenance) =>
        (CommandTypes.ChangeVendorBankAccount, CommandSchema.ToJson(new CommandEnvelope<ChangeVendorBankAccount>(
            CommandTypes.ChangeVendorBankAccount, "ND01", actor, provenance,
            new ChangeVendorBankAccount("V-300", "EE382200221020145685", null))));

    private static readonly Dictionary<string, ((string, JsonNode) Command, DecisionKind Kind, Approval[] Approvals)> Scenarios = new()
    {
        // purchase-invoice-approval
        ["agent invoice EUR 5,000.01 needs the purchasing lead"] = (Invoice(Agent, 5_000.01m, 0m), DecisionKind.RequireApproval, [new("PurchasingLead", 1)]),
        ["agent invoice exactly EUR 5,000 and 2% variance runs"] = (Invoice(Agent, 5_000.00m, 2.0m), DecisionKind.Allow, []),
        ["agent invoice with 2.5% price variance needs the purchasing lead"] = (Invoice(Agent, 1_200m, 2.5m), DecisionKind.RequireApproval, [new("PurchasingLead", 1)]),
        ["user invoice EUR 9,000 runs"] = (Invoice(User, 9_000m, 4m), DecisionKind.Allow, []),
        ["suggest-only agent small invoice needs its owner"] = (Invoice(SuggestOnlyAgent, 100m, 0m), DecisionKind.RequireApproval, [new("AgentOwner", 1)]),
        ["suggest-only agent large invoice needs both"] = (Invoice(SuggestOnlyAgent, 9_000m, 0m), DecisionKind.RequireApproval, [new("PurchasingLead", 1), new("AgentOwner", 1)]),

        // rfq-auto-approve-under-1000
        ["RFQ EUR 999.99 runs"] = (Rfq(User, 999.99m), DecisionKind.Allow, []),
        ["RFQ EUR 1,000 needs the purchasing lead"] = (Rfq(User, 1_000m), DecisionKind.RequireApproval, [new("PurchasingLead", 1)]),
        ["agent RFQ EUR 500 runs"] = (Rfq(Agent, 500m), DecisionKind.Allow, []),

        // bank-account-change-two-people
        ["user bank change typed in the UI runs"] = (BankChange(User, Ui), DecisionKind.Allow, []),
        ["user bank change from a document needs two Finance approvers"] = (BankChange(User, Pdf), DecisionKind.RequireApproval, [new("Finance", 2)]),
        ["agent bank change through the API needs two Finance approvers"] = (BankChange(Agent, Api), DecisionKind.RequireApproval, [new("Finance", 2)]),
    };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var language in Engines.Keys)
        {
            foreach (var scenario in Scenarios.Keys)
            {
                data.Add(language, scenario);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Policy_example_decides_as_the_design_doc_says(string language, string scenario)
    {
        var ((commandType, envelope), kind, approvals) = Scenarios[scenario];

        var decision = Engines[language].Decide(commandType, envelope);

        Assert.Equal(kind, decision.Kind);
        Assert.Equal(approvals, decision.Approvals);
    }

    [Fact]
    public void Both_languages_match_the_same_policies_for_every_scenario()
    {
        foreach (var ((commandType, envelope), _, _) in Scenarios.Values)
        {
            Assert.Equal(
                Engines["CEL"].Decide(commandType, envelope).MatchedPolicies,
                Engines["JsonLogic"].Decide(commandType, envelope).MatchedPolicies);
        }
    }

    [Theory]
    [InlineData("CEL")]
    [InlineData("JsonLogic")]
    public void A_deny_overrides_required_approvals_and_each_role_keeps_its_own_count(string language)
    {
        IConditionLanguage lang = language == "CEL" ? new CelLanguage() : new JsonLogicLanguage();
        var deny = new PolicyRule("deny-agent-bank-change", CommandTypes.ChangeVendorBankAccount, "agents may not change bank accounts",
            "actor.kind == 'agent'", """{"==": [{"var": "actor.kind"}, "agent"]}""", PolicyOutcome.Deny("AGENT_BANK_CHANGE"));
        var engine = new PolicyEngine(lang, [.. PolicyCatalog.All, deny]);
        var (type, agentChange) = BankChange(SuggestOnlyAgent, Pdf);
        var (_, userChange) = BankChange(User, Pdf);

        var denied = engine.Decide(type, agentChange);
        var approved = new PolicyEngine(lang, PolicyCatalog.All).Decide(type, agentChange);

        Assert.Equal(DecisionKind.Deny, denied.Kind);
        Assert.Empty(denied.Approvals);
        Assert.Equal(["AGENT_BANK_CHANGE"], denied.Reasons);
        Assert.Equal([new Approval("Finance", 2), new Approval("AgentOwner", 1)], approved.Approvals);
        Assert.Equal(DecisionKind.RequireApproval, engine.Decide(type, userChange).Kind);
    }

    [Fact]
    public void An_unknown_command_type_is_denied_not_allowed()
    {
        var (_, envelope) = Rfq(SuggestOnlyAgent, 10m);

        var decision = Engines["CEL"].Decide("sales.something-new", envelope);

        Assert.Equal(DecisionKind.Deny, decision.Kind);
        Assert.StartsWith(PolicyErrorCodes.UnknownCommand, Assert.Single(decision.Reasons), StringComparison.Ordinal);
    }

    [Fact]
    public void An_envelope_for_a_different_command_is_denied()
    {
        var (_, rfq) = Rfq(User, 5_000m);

        var decision = Engines["JsonLogic"].Decide(CommandTypes.PostPurchaseInvoice, rfq);

        Assert.Equal(DecisionKind.Deny, decision.Kind);
        Assert.StartsWith(PolicyErrorCodes.EnvelopeMismatch, Assert.Single(decision.Reasons), StringComparison.Ordinal);
    }
}