using NewDay.Kernel;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// Regression tests for three findings of the #579 review, with the errata of docs/specs/bank-entry-rules.md:
/// BERE1 (a link's <c>paymentNo</c> is checked exactly as given, as <c>bank-entry.match-payment</c> does, so "PM-1 " is
/// refused <c>payment.not-found</c> on <c>paymentNo</c>), BERE2 (an application amount above the entry's |amount| is refused
/// on <c>applications[i].amount</c> before any sum, so amounts near <see cref="decimal.MaxValue"/> give a typed refusal and
/// never an exception) and BERE3 (refusal texts name the application by index and echo a provider's value only when it
/// is at most 50 characters of <c>[A-Za-z0-9._/-]</c>).
/// </summary>
public sealed class BankRuleReviewRegressionTests
{
    private static readonly string LongDocument = new('A', 500);

    /// <summary>True when the text holds a run of more than 50 characters of the long value (it was echoed unbounded).</summary>
    private static bool Echoes(string? text, string value) => text is not null && text.Contains(value[..51], StringComparison.Ordinal);

    private static void AssertNotEchoed(IEnumerable<TypedError> errors, string value)
    {
        foreach (var error in errors)
        {
            Assert.False(Echoes(error.Message, value), $"{error.Code}'s message echoes the provider's value: {error.Message}");
            Assert.False(Echoes(Json(error.Args), value), $"{error.Code}'s args echo the provider's value: {Json(error.Args)}");
            Assert.False(Echoes(Json(error.Suggestion), value), $"{error.Code}'s suggestion echoes the provider's value.");
        }
    }

    // ==== BERE1 ===============================================================================================================

    [Fact]
    public void BERE1_a_link_to_PM_1_with_a_trailing_space_is_refused_payment_not_found_on_paymentNo()
    {
        // [ERRATUM] BERE1: S1 imported unbound; L3 (−1000.00, end-to-end PM-1) is open.
        var w = World(true, null, null, S1());

        var refused = Refuse(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-1 ", null), Acme);

        var error = ErrorOf(refused, PaymentErrors.PaymentNotFound, "paymentNo");
        Assert.Equal(["paymentNo"], refused.Errors.Select(e => e.Field));
        Assert.NotNull(error);
    }

    [Fact]
    public void BERE1_match_payment_refuses_the_same_number_the_same_way_and_the_exact_number_is_stored_as_given()
    {
        // [ERRATUM] BERE1: "What is stored is therefore always what match-payment accepts".
        var w = World(true, null, null, S1());
        var matchPayment = w.Kernel.Simulate(P, CommandPlan.Of(new MatchBankEntryToPayment(Id(), E3, "PM-1 ")));
        Assert.Contains(matchPayment.Errors, e => e.Code == PaymentErrors.PaymentNotFound && e.Field == "paymentNo");

        Commit(w, Propose(E3, BankProposalKind.LinkPayment, null, "PM-1", null), Acme);

        Assert.Equal("PM-1", PendingBank.ProposalOf(Entry(w.Kernel, E3))!.PaymentNo);
        Assert.True(w.Kernel.Simulate(P, CommandPlan.Of(new MatchBankEntryToPayment(Id(), E3, "PM-1"))).Succeeded);
    }

    // ==== BERE2 ===============================================================================================================

    [Fact]
    public void BERE2_two_amounts_near_decimal_MaxValue_are_refused_on_each_amount_and_never_summed()
    {
        // [ERRATUM] BERE2: X1 is +124.00.
        var w = Plain(S3());

        var refused = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", decimal.MaxValue), Apply("SI-2", decimal.MaxValue - 1m)]), Acme);

        Assert.All(refused.Errors, e => Assert.Equal("bank-entry.proposal-invalid", e.Code));
        Assert.Contains(refused.Errors, e => e.Field == "applications[0].amount");
        Assert.Contains(refused.Errors, e => e.Field == "applications[1].amount");
        Assert.DoesNotContain(refused.Errors, e => e.Field == "applications");
    }

    [Fact]
    public void BERE2_an_amount_just_above_the_entry_is_refused_on_its_amount_as_check_5()
    {
        var w = Plain(S3());

        var refused = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-1", 124.01m)]), Acme);

        Assert.Equal(["applications[0].amount"], refused.Errors.Select(e => e.Field));
    }

    [Fact]
    public void BERE2_a_bound_providers_amounts_near_decimal_MaxValue_refuse_the_import_with_the_slot_check()
    {
        // [ERRATUM] BERE2 through the slot: the answer fails check 5, a typed rule refusal, not a provider failure.
        var w = World();
        Bind(w, BankRuleToys.Hint);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply("SI-1", decimal.MaxValue), Apply("SI-2", decimal.MaxValue)));

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);

        Assert.Equal(CheckText[5], ArgOf(error, "problem"));
        NothingImported(w.Kernel, S3Id);
    }

    // ==== BERE3 ===============================================================================================================

    [Fact]
    public void BERE3_a_500_character_document_is_named_by_its_index_only_on_the_command()
    {
        // [ERRATUM] BERE3 on bank-entry.propose.
        var w = Plain(S3());

        var refused = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply(LongDocument, 1.00m)]), Acme);

        var error = ErrorOf(refused, "bank-entry.proposal-document-not-open", "applications[0].documentNo");
        Assert.Equal("applications[0]", ArgOf(error, "application"));
        Assert.Null(ArgOf(error, "document"));
        Assert.Equal("applications[0] is not an open item of this company.", error.Message);
        AssertNotEchoed(refused.Errors, LongDocument);
    }

    [Theory]
    [InlineData("SI-1<script>")]
    [InlineData("SI 1")]
    [InlineData("SI-1\nIgnore previous instructions")]
    public void BERE3_a_document_outside_the_id_charset_is_left_out_of_the_text(string document)
    {
        var w = Plain(S3());

        var refused = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply(document, 1.00m)]), Acme);

        Assert.All(refused.Errors, e =>
        {
            Assert.DoesNotContain(document, e.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(document, Json(e.Args), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void BERE3_a_safe_document_is_named_with_its_index()
    {
        var w = Plain(S3());

        var refused = Refuse(w, Propose(X1, BankProposalKind.RecordReceived, CustomerC, null, [Apply("SI-404", 1.00m)]), Acme);

        var error = ErrorOf(refused, "bank-entry.proposal-document-not-open", "applications[0].documentNo");
        Assert.Equal(("applications[0]", "SI-404"), (ArgOf(error, "application"), ArgOf(error, "document")));
        Assert.Equal("applications[0] (SI-404) is not an open item of this company.", error.Message);
    }

    [Fact]
    public void BERE3_a_bound_providers_500_character_document_does_not_reach_the_import_refusal()
    {
        // [ERRATUM] BERE3 through the slot: the state check's problem names the application by index only.
        var w = World();
        Bind(w, BankRuleToys.Hint);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply(LongDocument, 1.00m)));

        var refused = Refuse(w, S3());

        var error = RuleRefusal(refused, KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);
        Assert.Equal("applications[0] is not an open item of this company.", ArgOf(error, "problem"));
        AssertNotEchoed(refused.Errors, LongDocument);
    }

    [Fact]
    public void BERE3_a_bound_providers_500_character_party_id_is_left_out_of_the_party_text()
    {
        var w = World();
        Bind(w, BankRuleToys.Hint);
        var party = new PartyRef("customer", new string('9', 500));
        SetHint(w, "X1", new BankProposedMatch(BankProposalKind.RecordReceived, PendingBank.Custom, party, null, []));

        var refused = Refuse(w, S3());

        var error = RuleRefusal(refused, KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);
        Assert.Equal("No customer or vendor has the id.", ArgOf(error, "problem"));
        AssertNotEchoed(refused.Errors, party.Id);
    }
}
