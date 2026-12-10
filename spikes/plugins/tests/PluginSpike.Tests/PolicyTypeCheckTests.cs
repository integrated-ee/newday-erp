using System.Text.Json.Nodes;
using PluginSpike.Policy;

namespace PluginSpike.Tests;

/// <summary>Can a condition be refused before use when it does not fit the generated command schema?</summary>
public class PolicyTypeCheckTests
{
    private static readonly CommandSchema Invoice = CommandSchema.For(CommandTypes.PostPurchaseInvoice);

    private static JsonNode AgentInvoice(decimal amount) => CommandSchema.ToJson(new CommandEnvelope<PostPurchaseInvoice>(
        CommandTypes.PostPurchaseInvoice, "ND01",
        new Actor(ActorKind.Agent, "agent:invoice-matching", Autonomy.AutoRunWithNotice),
        new Provenance(InputSource.Document, null),
        new PostPurchaseInvoice("V-300", "INV-1", new DateOnly(2026, 11, 2), "EUR", amount, 0m)));

    [Fact]
    public void Schema_is_generated_from_the_command_record()
    {
        Assert.Equal(FieldKind.Number, Invoice.Fields["payload.amount"].Kind);
        Assert.Equal(FieldKind.Text, Invoice.Fields["payload.invoiceDate"].Kind);
        Assert.Equal(["user", "agent", "scheduler"], Invoice.Fields["actor.kind"].EnumValues);
        Assert.True(Invoice.Fields["provenance.documentId"].Nullable);
        Assert.False(Invoice.Fields["payload.vendorId"].Nullable);
    }

    [Theory]
    [InlineData("payload.amonut > 5000.0", PolicyErrorCodes.UnknownField)]
    [InlineData("payload.amount > '5000'", PolicyErrorCodes.TypeError)]
    [InlineData("payload.amount + 1.0", PolicyErrorCodes.TypeError)]
    [InlineData("payload.amount >", PolicyErrorCodes.ParseError)]
    [InlineData("provenance.documentId > 5.0", PolicyErrorCodes.TypeError)]
    public void Cel_refuses_a_condition_that_does_not_fit_the_schema(string condition, string code)
    {
        var ex = Assert.Throws<PolicyCompileException>(() => new CelLanguage().Compile(condition, Invoice));

        Assert.Equal(code, ex.Code);
    }

    [Theory]
    [InlineData("""{">": [{"var": "payload.amonut"}, 5000]}""", PolicyErrorCodes.UnknownField)]
    [InlineData("""{">": [{"var": "payload.amount"}, "5000"]}""", PolicyErrorCodes.TypeError)]
    [InlineData("""{"==": [{"var": "actor.kind"}, 1]}""", PolicyErrorCodes.TypeError)]
    [InlineData("""{">": [{"var": "payload.amount"}""", PolicyErrorCodes.ParseError)]
    [InlineData("""{"var": "payload.vendorId"}""", PolicyErrorCodes.TypeError)]
    public void JsonLogic_with_our_checker_refuses_a_condition_that_does_not_fit_the_schema(string condition, string code)
    {
        var ex = Assert.Throws<PolicyCompileException>(() => new JsonLogicLanguage().Compile(condition, Invoice));

        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Cel_accepts_a_null_check_on_a_nullable_field()
    {
        var condition = new CelLanguage().Compile("provenance.documentId == null", Invoice);

        Assert.True(condition.Evaluate(AgentInvoice(1m)));
    }

    [Fact]
    public void JsonLogic_alone_accepts_a_misspelt_field_and_the_policy_silently_never_fires()
    {
        // Without our checker the typo compiles, evaluates against null and returns false:
        // the approval this policy exists for would never be asked for.
        var condition = new JsonLogicLanguage { CheckAgainstSchema = false }
            .Compile("""{">": [{"var": "payload.amonut"}, 5000]}""", Invoice);

        Assert.False(condition.Evaluate(AgentInvoice(9_000m)));
    }

    [Fact]
    public void JsonLogic_alone_compares_a_number_with_a_string_without_complaint()
    {
        var condition = new JsonLogicLanguage { CheckAgainstSchema = false }
            .Compile("""{">": [{"var": "payload.amount"}, "5000"]}""", Invoice);

        Assert.True(condition.Evaluate(AgentInvoice(9_000m)));
    }

    [Fact]
    public void Cel_needs_a_decimal_point_to_compare_a_money_field_with_a_whole_number()
    {
        // CEL has no decimal type: money is declared double, and Cel.NET's checker does not
        // accept double > int. Policy authors must write 5000.0, not 5000.
        var ex = Record.Exception(() => new CelLanguage().Compile("payload.amount > 5000", Invoice));

        Assert.IsType<PolicyCompileException>(ex);
    }

    [Fact]
    public void Neither_language_checks_a_string_literal_against_the_enum()
    {
        // 'agnet' is not an ActorKind. Both accept it; the policy never matches. A gap for both,
        // closable with a small AST pass of our own.
        var cel = new CelLanguage().Compile("actor.kind == 'agnet'", Invoice);
        var logic = new JsonLogicLanguage().Compile("""{"==": [{"var": "actor.kind"}, "agnet"]}""", Invoice);

        Assert.False(cel.Evaluate(AgentInvoice(1m)));
        Assert.False(logic.Evaluate(AgentInvoice(1m)));
    }

    [Fact]
    public void An_evaluation_failure_fails_safe_by_denying_the_command()
    {
        var broken = new PolicyRule("broken", CommandTypes.PostPurchaseInvoice, "returns a string",
            Cel: "provenance.documentId.startsWith('doc:')",
            JsonLogic: """{"var": "payload.vendorId"}""",
            PolicyOutcome.RequireApproval("PurchasingLead"));

        // CEL: documentId is null here, so startsWith has no overload at run time.
        var cel = new PolicyEngine(new CelLanguage(), [broken]).Decide(CommandTypes.PostPurchaseInvoice, AgentInvoice(1m));

        // JsonLogic (unchecked): the condition returns a string, not a boolean.
        var logic = new PolicyEngine(new JsonLogicLanguage { CheckAgainstSchema = false }, [broken]).Decide(CommandTypes.PostPurchaseInvoice, AgentInvoice(1m));

        Assert.Equal(DecisionKind.Deny, cel.Kind);
        Assert.Equal(DecisionKind.Deny, logic.Kind);
        Assert.StartsWith(PolicyErrorCodes.EvaluationFailed, Assert.Single(cel.Reasons), StringComparison.Ordinal);
    }

    [Fact]
    public void Known_gap_cel_net_parses_double_literals_in_the_current_culture()
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("et-EE");

            // Cel.NET itself: "5000.0" is not a number in Estonian, so parsing fails.
            Assert.True(Cel.Env.NewEnv().Parse("payload.amount > 5000.0").HasIssues());

            // Our wrapper parses under the invariant culture and works on an Estonian machine.
            Assert.True(new CelLanguage().Compile("payload.amount > 5000.0", Invoice).Evaluate(AgentInvoice(9_000m)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void A_policy_that_does_not_check_is_refused_when_the_engine_loads()
    {
        var typo = new PolicyRule("typo", "*", "misspelt field", "actor.knd == 'agent'", """{"==": [{"var": "actor.knd"}, "agent"]}""", PolicyOutcome.Deny("x"));

        Assert.Throws<PolicyCompileException>(() => new PolicyEngine(new CelLanguage(), [typo]));
        Assert.Throws<PolicyCompileException>(() => new PolicyEngine(new JsonLogicLanguage(), [typo]));
    }
}
