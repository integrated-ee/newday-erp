using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec purchases P11–P20 and the done-when of #60: a vendor's bank accounts never change by themselves. Every
/// change - whoever or whatever asks for it, typed by a person or read from a vendor's e-mail by an agent - is a
/// pending change on the vendor, and only a person's <c>vendor.confirm-bank-account-change</c> makes it the
/// vendor's bank accounts. The confirmation names the version the person looked at. Since #215 (spec
/// docs/specs/slice-3/bank.md §6) a confirmation also needs a confirmed callback and a second person: these tests
/// confirm through <see cref="FourEyes.Confirm"/> (P calls back, R confirms), which leaves the vendor versions of P11–P20
/// as they were.
/// </summary>
public sealed class VendorBankAccountTests
{
    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly VendorBankAccount A = new(IbanA);

    private static readonly VendorBankAccount B = new(IbanB);

    private static VendorState State(long version, IReadOnlyList<VendorBankAccount> inEffect, IReadOnlyList<VendorBankAccount>? pending, string name = VendorVName) =>
        new(VendorV, name, EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, VendorVAddress, inEffect, pending, version, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic, Number: "V-0001"); // Number: spec slice-4/parties P1 (#248)

    private static VendorState Current(InMemoryKernel kernel) =>
        kernel.State<VendorState>(V) ?? throw new InvalidOperationException("Vendor V does not exist.");

    private static void AssertState(VendorState expected, VendorState? actual) => Assert.Equal(Json(expected), Json(actual));

    /// <summary>Vendor V created with bank account A (pending), then confirmed by a person: A in effect at version 2.</summary>
    private static InMemoryKernel WithAccountA()
    {
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));
        FourEyes.Confirm(kernel, 1);
        AssertState(State(2, [A], null), kernel.State<VendorState>(V));
        return kernel;
    }

    // --- P11, P12: proposed on create, in effect only after a person confirms -----------------------

    [Fact]
    public void P11_a_bank_account_given_on_create_is_only_pending_and_is_stored_without_spaces_in_upper_case()
    {
        // [SCENARIO] P11: even the first bank account of a new vendor does not take effect by itself - a vendor
        // created by an agent from an e-invoice must not become payable to the IBAN in that e-invoice.
        var result = WithPack()
            .When(NewVendor(bankAccounts: [new VendorBankAccount("ee38 2200 2210 2014 5685", "habaee2x")]))
            .ThenState(V, State(1, [], [new VendorBankAccount(IbanA, "HABAEE2X")]));

        Assert.Empty(result.Executed.Events);
    }

    [Fact]
    public void P11_an_empty_list_of_bank_accounts_on_create_leaves_nothing_pending() =>
        WithPack()
            .When(NewVendor(bankAccounts: []))
            .ThenState(V, State(1, [], null));

    [Fact]
    public void P12_a_person_confirming_the_pending_change_makes_it_the_vendors_bank_accounts()
    {
        // [SCENARIO] P12 (with #215's four-eyes steps): version 2 has the account in effect and nothing pending.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));

        var result = FourEyes.Confirm(kernel, 1);

        AssertState(State(2, [A], null), Current(kernel));
        Assert.Contains(result.Records, r => r.Record == V && r.Version == 2 && Json(r.State) == Json(State(2, [A], null)));
        Assert.Empty(result.Events);
    }

    // --- P13, P14: no agent, plugin or system ever makes a change take effect -----------------------

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void P13_a_confirmation_by_anything_but_a_person_is_refused_and_saves_nothing(ActorKind kind)
    {
        // [SCENARIO] P13 / #60 done-when: "a bank account change by a document-sourced command never auto-runs".
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));
        var before = kernel.RecordVersions.Count;

        var refused = kernel.Execute(As(kind), CommandPlan.Of(new ConfirmVendorBankAccountChange(Id(), VendorV, 1)));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PurchaseErrors.VendorBankAccountChangeNeedsPerson);
        Assert.Equal(before, kernel.RecordVersions.Count);
        AssertState(State(1, [], [A]), kernel.State<VendorState>(V));
    }

    [Fact]
    public void P13_an_agent_acting_for_a_person_still_cannot_confirm()
    {
        // [SCENARIO] Acting on a person's behalf does not make the agent that person: the actor decides.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));

        var refused = kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(new ConfirmVendorBankAccountChange(Id(), VendorV, 1)));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PurchaseErrors.VendorBankAccountChangeNeedsPerson);
    }

    [Fact]
    public void P13_a_plan_that_requests_and_confirms_in_one_go_as_an_agent_is_refused_as_a_whole()
    {
        // [SCENARIO] An agent cannot smuggle the confirmation into the same plan as its request.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));
        FourEyes.Confirm(kernel, 1);

        var refused = kernel.Execute(
            TestContexts.AgentForUser,
            CommandPlan.Of(new RequestVendorBankAccountChange(Id(), VendorV, [B]), new ConfirmVendorBankAccountChange(Id(), VendorV, 3)));

        Assert.False(refused.Committed);
        AssertState(State(2, [A], null), kernel.State<VendorState>(V));
    }

    [Fact]
    public void P14_an_agents_request_only_makes_the_new_account_pending_and_the_old_one_stays_in_effect()
    {
        // [SCENARIO] P14: an agent read "our IBAN changed" from a vendor's e-mail. It may propose; payments still see A.
        var kernel = WithAccountA();

        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        AssertState(State(3, [A], [B]), Current(kernel));
    }

    [Fact]
    public void P14_after_a_person_confirms_the_agents_request_the_new_account_is_in_effect()
    {
        var kernel = WithAccountA();
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        FourEyes.Confirm(kernel, 3);

        AssertState(State(4, [B], null), Current(kernel));
    }

    [Fact]
    public void P14_an_empty_request_proposes_removing_every_bank_account()
    {
        var kernel = WithAccountA();
        Run(kernel, TestContexts.Default, new RequestVendorBankAccountChange(Id(), VendorV, []));

        AssertState(State(3, [A], []), Current(kernel));
        FourEyes.Confirm(kernel, 3);
        AssertState(State(4, [], null), Current(kernel));
    }

    // --- P15–P17: one pending change at a time; the person confirms what they saw -----------------

    [Fact]
    public void P15_a_second_request_while_one_is_pending_is_refused_suggesting_the_reject_command()
    {
        var result = WithPack()
            .GivenExecuted(NewVendor(bankAccounts: [A]))
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [B]))
            .ThenRefused(PurchaseErrors.VendorBankAccountChangePending, "vendorId")
            .ThenState(V, State(1, [], [A]));

        Assert.Equal("vendor.reject-bank-account-change", Error(result, PurchaseErrors.VendorBankAccountChangePending).Suggestion?.Command);
    }

    [Fact]
    public void P16_rejecting_drops_the_pending_change_and_keeps_the_accounts_in_effect()
    {
        var kernel = WithAccountA();
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        Run(kernel, TestContexts.Default, new RejectVendorBankAccountChange(Id(), VendorV, 3));

        AssertState(State(4, [A], null), Current(kernel));
    }

    [Fact]
    public void P16_an_agent_may_reject_a_pending_change()
    {
        // [SCENARIO] Rejecting is always safe: nothing takes effect.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));

        Run(kernel, TestContexts.AgentForUser, new RejectVendorBankAccountChange(Id(), VendorV));

        AssertState(State(2, [], null), Current(kernel));
    }

    [Fact]
    public void P16_confirming_with_nothing_pending_is_refused()
    {
        // A person with a recent sign-in (step-up, #215), so the refusal is the one P16 is about.
        var kernel = NewKernel(null, NewVendor());

        var refused = kernel.Execute(FourEyes.R, CommandPlan.Of(new ConfirmVendorBankAccountChange(Id(), VendorV, 1)));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PurchaseErrors.VendorNoPendingBankAccountChange && e.Field == "vendorId");
    }

    [Fact]
    public void P16_rejecting_with_nothing_pending_is_refused() =>
        WithVendor()
            .When(new RejectVendorBankAccountChange(Id(), VendorV))
            .ThenRefused(PurchaseErrors.VendorNoPendingBankAccountChange, "vendorId");

    [Fact]
    public void P17_a_confirmation_of_an_earlier_version_than_the_pending_change_is_refused()
    {
        // [SCENARIO] P17: the person looked at version 2 with change A pending; since then A was rejected and B
        // requested. Confirming "version 2" must not make B take effect.
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, TestContexts.Default, new RequestVendorBankAccountChange(Id(), VendorV, [A]));
        Run(kernel, TestContexts.Default, new RejectVendorBankAccountChange(Id(), VendorV));
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        AssertState(State(4, [], [B]), Current(kernel));
        Run(kernel, FourEyes.P, new SetVendorCallbackPhone(Id(), VendorV, FourEyes.PhoneAsTyped));
        Run(kernel, FourEyes.P, FourEyes.Callback(4));

        var refused = kernel.Execute(FourEyes.R, CommandPlan.Of(new ConfirmVendorBankAccountChange(Id(), VendorV, 2)));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PurchaseErrors.VendorVersionConflict && e.Field == "expectedVersion");
        AssertState(State(4, [], [B]), Current(kernel));
    }

    [Fact]
    public void P17_a_rename_after_the_request_also_invalidates_a_confirmation_of_the_older_version()
    {
        // [SCENARIO] The version pins the whole vendor the person saw, not only the pending list.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));
        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"));
        Run(kernel, FourEyes.S, new SetVendorCallbackPhone(Id(), VendorV, FourEyes.PhoneAsTyped));
        Run(kernel, FourEyes.P, FourEyes.Callback(2));

        var refused = kernel.Execute(FourEyes.R, CommandPlan.Of(new ConfirmVendorBankAccountChange(Id(), VendorV, 1)));

        Assert.Contains(refused.Errors, e => e.Code == PurchaseErrors.VendorVersionConflict);
        Run(kernel, FourEyes.R, new ConfirmVendorBankAccountChange(Id(), VendorV, 2));
        AssertState(State(3, [A], null, "Renamed OÜ"), Current(kernel));
    }

    [Fact]
    public void A_request_from_a_stale_view_is_refused() =>
        WithVendor()
            .GivenExecuted(new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"))
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [A], ExpectedVersion: 1))
            .ThenRefused(PurchaseErrors.VendorVersionConflict, "expectedVersion");

    [Fact]
    public void A_bank_account_change_for_a_vendor_that_does_not_exist_is_refused() =>
        WithPack()
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [A]))
            .ThenRefused(PurchaseErrors.VendorNotFound, "vendorId");

    // --- P18: IBAN and BIC ------------------------------------------------------------------------

    [Theory]
    [InlineData(IbanBadCheckDigit)]
    [InlineData("EE38220022102014568")]
    [InlineData("1234")]
    [InlineData("")]
    [InlineData("EE38 2200 2210 2014 568X")]
    public void P18_an_iban_with_a_wrong_check_digit_or_form_is_refused_on_its_field(string iban) =>
        WithVendor()
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [A, new VendorBankAccount(iban)]))
            .ThenRefused(PurchaseErrors.VendorIbanInvalid, "bankAccounts[1].iban");

    [Fact]
    public void P18_an_invalid_iban_on_create_is_refused_on_its_field() =>
        WithPack()
            .When(NewVendor(bankAccounts: [new VendorBankAccount(IbanBadCheckDigit)]))
            .ThenRefused(PurchaseErrors.VendorIbanInvalid, "bankAccounts[0].iban");

    [Theory]
    [InlineData(IbanA)]
    [InlineData(IbanForeign)]
    [InlineData("GB82WEST12345698765432")]
    [InlineData("gb82 west 1234 5698 7654 32")]
    public void P18_valid_ibans_of_any_country_are_accepted(string iban)
    {
        // [SCENARIO] IBAN is an international standard: the core checks it without knowing any country.
        var result = WithVendor().When(new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(iban)]));

        // Spec open question 15: the request also saves the bank control record (who requested); only the vendor
        // record and that control record may be saved.
        var records = result.Executed.Records;
        Assert.All(records, r => Assert.Contains(r.Record, new[] { V, PurchaseStreams.VendorBankAccountControl(Company, VendorV) }));
        var pending = Assert.Single(Assert.IsType<VendorState>(Assert.Single(records, r => r.Record == V).State).PendingBankAccounts!);
        Assert.Equal(iban.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant(), pending.Iban);
    }

    [Theory]
    [InlineData("HABA")]
    [InlineData("HABAEE2")]
    [InlineData("HABAEE2X1")]
    [InlineData("1ABAEE2X")]
    public void P18_a_malformed_bic_is_refused_on_its_field(string bic) =>
        WithVendor()
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanA, bic)]))
            .ThenRefused(PurchaseErrors.VendorBicInvalid, "bankAccounts[0].bic");

    [Theory]
    [InlineData("HABAEE2X")]
    [InlineData("DEUTDEFF500")]
    public void P18_bics_of_8_and_11_characters_are_accepted(string bic) =>
        WithVendor()
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanA, bic)]))
            .ThenState(V, State(2, [], [new VendorBankAccount(IbanA, bic)]));

    [Fact]
    public void P18_the_same_iban_twice_is_refused_also_when_written_differently() =>
        WithVendor()
            .When(new RequestVendorBankAccountChange(Id(), VendorV, [A, new VendorBankAccount("ee38 2200 2210 2014 5685")]))
            .ThenRefused(PurchaseErrors.VendorBankAccountDuplicate, "bankAccounts[1].iban");

    // --- P19, P20: nothing else changes bank accounts ---------------------------------------------

    [Fact]
    public void P19_an_update_never_touches_the_bank_accounts_or_the_pending_change()
    {
        var kernel = WithAccountA();
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"));

        AssertState(State(4, [A], [B], "Renamed OÜ"), Current(kernel));
    }

    [Fact]
    public void P19_restoring_an_old_version_keeps_the_current_bank_accounts_and_pending_change()
    {
        // [SCENARIO] P19: version 2 had A in effect; B replaced it (v4) and the vendor was renamed (v5). Restoring
        // version 2 sets the name back but must not bring back A: that would be a bank account change no person
        // confirmed. A pending change stays pending too.
        var kernel = WithAccountA();
        Run(kernel, TestContexts.Default, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        FourEyes.Confirm(kernel, 3);
        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"));
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [A]));
        AssertState(State(6, [B], [A], "Renamed OÜ"), Current(kernel));

        Run(kernel, TestContexts.Default, new RestoreVendorVersion(Id(), VendorV, 2));

        AssertState(State(7, [B], [A]), Current(kernel));
    }

    [Fact]
    public void P19_restoring_version_1_of_a_vendor_created_with_a_pending_account_does_not_restore_it_as_pending()
    {
        // [SCENARIO] Version 1 had A pending; it was confirmed (v2), the vendor renamed (v3). Restoring 1 renames back
        // and keeps A in effect with nothing pending - the old pending list is not brought back either.
        var kernel = WithAccountA();
        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ"));

        Run(kernel, TestContexts.Default, new RestoreVendorVersion(Id(), VendorV, 1));

        AssertState(State(4, [A], null), Current(kernel));
    }

    [Fact]
    public void P20_a_request_equal_to_the_accounts_in_effect_saves_nothing()
    {
        var kernel = WithAccountA();
        var versions = kernel.RecordVersions.Count;

        var result = Run(kernel, TestContexts.Default, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount("ee38 2200 2210 2014 5685")]));

        Assert.Empty(result.Records);
        Assert.Equal(versions, kernel.RecordVersions.Count);
        AssertState(State(2, [A], null), Current(kernel));
    }

    [Fact]
    public async Task A_pending_change_is_visible_in_the_history_with_who_asked_for_it()
    {
        // [SCENARIO] The person deciding sees that an agent asked for the change: the change log names the actor.
        var kernel = WithAccountA();
        var request = new RequestVendorBankAccountChange(Id(), VendorV, [B]);
        Run(kernel, TestContexts.AgentForUser, request);

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(V), Ct);

        var change = history.Changes[^1];
        Assert.Equal("vendor.request-bank-account-change", change.CommandName);
        Assert.Equal(TestContexts.AgentForUser.Actor, change.Actor);
        Assert.Equal(request.CommandId, change.CommandId);
    }
}
