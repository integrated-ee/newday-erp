using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md §4, refusals of the import (BER20–BER29; BER31 is in the inbox tests, BankRuleHandOnTests): a bound provider's answer that fails the
/// slot's check or the state check, a provider that throws and a provider that is missing refuse the whole import with the
/// kernel's rule error and write nothing (decision 14). The slot check's refusal names no line; the state check's names
/// the statement and the line.
/// </summary>
public sealed class BankRuleRefusalTests
{
    private static BankRuleWorld BoundTo(string provider, params Command[] more)
    {
        var w = World(more: more);
        Bind(w, provider);
        return w;
    }

    private static void AssertNoStatementOrLine(TypedError error)
    {
        Assert.Null(error.Field);
        Assert.Null(ArgOf(error, "statementId"));
        Assert.Null(ArgOf(error, "line"));
    }

    [Fact]
    public void BER20_an_answer_of_the_wrong_direction_refuses_the_whole_import_and_writes_nothing()
    {
        // [SCENARIO] BER20: toy.wrong-direction answers a payment made for L1, a credit.
        var w = BoundTo(BankRuleToys.WrongDirection);

        var result = Refuse(w, S1());

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, BankRuleToys.WrongDirection);
        Assert.Equal(CheckText[1], ArgOf(error, "problem"));
        Assert.Equal("rule-result-valid", error.Rule);
        AssertNoStatementOrLine(error);
        NothingImported(w.Kernel, S1Id);
    }

    [Fact]
    public void BER21_applications_over_the_entry_amount_are_refused_with_check_6()
    {
        // [SCENARIO] BER21
        var w = BoundTo(BankRuleToys.OverApply);

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.OverApply);

        Assert.Equal(CheckText[6], ArgOf(error, "problem"));
        NothingImported(w.Kernel, S3Id);
    }

    [Fact]
    public void BER21_BERE2_one_application_above_the_entry_is_refused_with_check_5_not_the_sum()
    {
        // [ERRATUM] BERE2: a bound provider applies SI-1 at the entry's amount + 1.00 (G-TOY-BANK's original toy.over-apply).
        var w = BoundTo(BankRuleToys.Hint);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply("SI-1", 125.00m)));

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);

        Assert.Equal(CheckText[5], ArgOf(error, "problem"));
        NothingImported(w.Kernel, S3Id);
    }

    [Fact]
    public void BER22_an_application_that_writes_off_is_refused_with_check_5()
    {
        // [SCENARIO] BER22
        var w = BoundTo(BankRuleToys.WriteOff);

        var error = RuleRefusal(Refuse(w, S1()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.WriteOff);

        Assert.Equal(CheckText[5], ArgOf(error, "problem"));
    }

    [Theory]
    [InlineData(BankRuleToys.ExternalRule)]
    [InlineData(BankRuleToys.FreeRule)]
    public void BER23_a_provider_can_answer_neither_external_nor_its_own_rule_text(string provider)
    {
        // [SCENARIO] BER23: only bank-entry.propose stores external; a provider's own text never becomes a rule code.
        var w = BoundTo(provider);

        var error = RuleRefusal(Refuse(w, S1()), KernelErrorCodes.RuleResultInvalid, provider);

        Assert.Equal(CheckText[2], ArgOf(error, "problem"));
        Assert.DoesNotContain(BankRuleToys.FreeRuleCode, Json(error), StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string, int> Ber24Hints() => new()
    {
        { "vendor-party", 3 },
        { "link-without-payment", 4 },
        { "si2-twice", 5 },
        { "three-decimals", 5 },
    };

    private static BankProposedMatch Ber24Hint(string name) => name switch
    {
        "vendor-party" => new BankProposedMatch(BankProposalKind.RecordReceived, PendingBank.Custom, V, null, [Apply("SI-2", 124.00m)]),
        "link-without-payment" => new BankProposedMatch(BankProposalKind.LinkPayment, PendingBank.Custom, null, null, []),
        "si2-twice" => Received(PendingBank.Custom, Apply("SI-2", 100.00m), Apply("SI-2", 24.00m)),
        "three-decimals" => Received(PendingBank.Custom, Apply("SI-2", 124.001m)),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(Ber24Hints))]
    public void BER24_a_hint_of_the_wrong_shape_is_refused_by_the_slot_check(string hint, int check)
    {
        // [SCENARIO] BER24: checks 3, 4, 5 and 5.
        var w = BoundTo(BankRuleToys.Hint);
        SetHint(w, "X1", Ber24Hint(hint));

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);

        Assert.Equal(CheckText[check], ArgOf(error, "problem"));
        AssertNoStatementOrLine(error);
    }

    [Fact]
    public void BER25_a_closed_document_is_refused_by_the_state_check_naming_the_statement_and_the_line()
    {
        // [SCENARIO] BER25: SI-1 settled in full; toy.closed-doc proposes SI-1 0.01 for X1. The answer passes the slot check.
        var w = BoundTo(BankRuleToys.ClosedDoc, BankTestData.Receive(434.00m, applications: Apply("SI-1")));

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.ClosedDoc);

        Assert.Equal(S3Id, ArgOf(error, "statementId"));
        Assert.Equal("1", ArgOf(error, "line"));
        Assert.Equal("applications[0] (SI-1) is not an open item of this company.", ArgOf(error, "problem")); // BERE3
        Assert.Null(error.Field);
        NothingImported(w.Kernel, S3Id);
    }

    [Fact]
    public void BER26_a_vendor_invoice_proposed_as_a_customer_receipt_is_refused_document_of_party()
    {
        // [SCENARIO] BER26
        var w = BoundTo(BankRuleToys.Hint);
        SetHint(w, "X1", Received(PendingBank.Custom, Apply("PI-1", 124.00m)));

        var error = RuleRefusal(Refuse(w, S3()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);

        Assert.Equal("1", ArgOf(error, "line"));
        Assert.Equal("applications[0] (PI-1) belongs to another party, is in another currency, or is on the other side of the entry.", ArgOf(error, "problem")); // BERE3
    }

    [Fact]
    public void BER27_linking_a_payment_already_linked_is_refused_with_match_payments_own_text()
    {
        // [SCENARIO] BER27: PM-1 linked to an entry of another statement; then a hint for L3 links PM-1.
        var w = World();
        Given(w.Kernel, P, Statement("LHV-PM1", 0m, Debit(1000.00m, bankRef: "Z1")));
        Given(w.Kernel, P, new MatchBankEntryToPayment(Id(), EntryId("LHV-PM1", 1), "PM-1"));
        Given(w.Kernel, P, Statement("LHV-PM1B", 0m, Debit(1000.00m, bankRef: "Z2")));
        var expected = Assert.Single(w.Kernel.Simulate(P, CommandPlan.Of(new MatchBankEntryToPayment(Id(), EntryId("LHV-PM1B", 1), "PM-1"))).Errors);
        Assert.Equal(BankErrors.EntryPaymentAlreadyMatched, expected.Code);
        Bind(w, BankRuleToys.Hint);
        SetHint(w, "A3", Link(PendingBank.Custom, "PM-1"));

        var error = RuleRefusal(Refuse(w, S1()), KernelErrorCodes.RuleResultInvalid, BankRuleToys.Hint);

        Assert.Equal("3", ArgOf(error, "line"));
        Assert.Equal(S1Id, ArgOf(error, "statementId"));
        Assert.Equal(expected.Message, ArgOf(error, "problem"));
    }

    [Fact]
    public void BER28_a_provider_that_throws_refuses_the_import_without_its_exception_text()
    {
        // [SCENARIO] BER28
        var w = BoundTo(BankRuleToys.Throws);

        var result = Refuse(w, S1());

        var error = RuleRefusal(result, KernelErrorCodes.RuleProviderFailed, BankRuleToys.Throws);
        Assert.Equal("provider-total", error.Rule);
        Assert.DoesNotContain(BankRuleToys.ThrowSecret, Json(result.Errors), StringComparison.Ordinal);
        NothingImported(w.Kernel, S1Id);
    }

    [Fact]
    public void BER29_a_missing_provider_refuses_until_the_rule_is_bound_back_to_built_in()
    {
        // [SCENARIO] BER29: toy.hint bound, then the catalog rebuilt without toy.bank-rules.
        var bound = World();
        Bind(bound, BankRuleToys.Hint);
        var w = new BankRuleWorld(bound.Kernel.Replay(ModuleCatalog.Build(AllModules())), new BankSpy());

        var refused = Refuse(w, S3());

        var error = ErrorOf(refused, KernelErrorCodes.RuleProviderMissing, null);
        Assert.Equal((Slot, BankRuleToys.Hint), (ArgOf(error, "slot"), ArgOf(error, "provider")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        NothingImported(w.Kernel, S3Id);

        Given(w.Kernel, P, new SetRuleBinding(Id(), Slot, RuleBindings.BuiltIn));
        var imported = Commit(w, S3());

        Assert.Equal([null], Imported(imported));
    }

    [Fact]
    public async Task BER74_an_uninstalled_providers_proposal_shows_its_raw_name()
    {
        // [SCENARIO] BER74: X1 stored by BER10; toy.bank-rules uninstalled.
        var w = Ber10();
        Commit(w, S3());
        var replayed = w.Kernel.Replay(ModuleCatalog.Build(AllModules()));

        var view = Assert.IsType<BankEntryView>((await BankReads.ReadAsync(replayed, BankReadNames.Entry, X1.ToString("D")))?.Values);

        Assert.Equal(BankRuleToys.Hint, PendingBank.ProposedByOf(view));
    }
}
