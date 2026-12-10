using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.FourEyes;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec docs/specs/slice-3/bank.md §6 (B80–B95, #215): a vendor bank account change takes effect only when a person
/// called the vendor back on a number a person put on file, the vendor confirmed, and another person - neither the
/// requester nor the caller - confirms within 15 minutes of signing in. Rule 7: nothing an agent or a document supplies
/// can satisfy any of these.
/// </summary>
public sealed class VendorFourEyesTests
{
    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly VendorBankAccount A = new(IbanA);

    private static readonly VendorBankAccount B = new(IbanB);

    private static VendorState Vendor(InMemoryKernel kernel) => kernel.State<VendorState>(V) ?? throw new InvalidOperationException("No vendor V.");

    private static int VendorVersions(InMemoryKernel kernel) => kernel.RecordVersions.Count(r => r.Record == V);

    /// <summary>V with A in effect (version 2, confirmed by the four-eyes flow), the callback phone on file, then Q requests B (version 3).</summary>
    private static InMemoryKernel WithBPendingFromQ()
    {
        var kernel = NewKernel(null);
        Run(kernel, Q, NewVendor(bankAccounts: [A]));
        Confirm(kernel, 1);
        Run(kernel, Q, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Assert.Equal(3, Vendor(kernel).Version);
        return kernel;
    }

    private static TypedError Refused(InMemoryKernel kernel, CommandContext context, Command command, string code, string? field = null)
    {
        var records = kernel.RecordVersions.Count;
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.False(result.Committed, $"Expected {code}, but it committed.");
        Assert.Equal(Json(simulated.Errors), Json(result.Errors));
        Assert.Equal(records, kernel.RecordVersions.Count);
        var error = result.Errors.FirstOrDefault(e => e.Code == code && (field is null || e.Field == field));
        Assert.True(error is not null, $"Expected {code}{(field is null ? "" : " on " + field)}, got {Json(result.Errors)}");
        return error!;
    }

    // --- B80: the callback phone ---------------------------------------------------------------------

    [Theory]
    [InlineData("+372 5555 0101", "+37255550101")]
    [InlineData("+372-5555-0101", "+37255550101")]
    [InlineData("(+372) 5555 0101", "+37255550101")]
    [InlineData("55550101", "55550101")]
    public void B80_a_person_puts_the_callback_phone_on_file_without_moving_the_vendor_version(string typed, string stored)
    {
        // [SCENARIO] B80
        var kernel = NewKernel(null, NewVendor());
        var versions = VendorVersions(kernel);

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, typed));

        Assert.Equal(stored, Control(kernel)!.CallbackPhone);
        Assert.Null(Control(kernel)!.Pending);
        Assert.Equal(versions, VendorVersions(kernel));
        Assert.Equal(1, Vendor(kernel).Version);
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void B80_only_a_person_sets_the_callback_phone(ActorKind kind) =>
        Refused(NewKernel(null, NewVendor()), As(kind), new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped), PurchaseErrors.VendorCallbackPhoneNeedsPerson, "phone");

    [Fact]
    public void B80_an_agent_acting_for_a_person_does_not_set_the_callback_phone() =>
        // "Call us on ..." read from an e-mail must never become the number that confirms a bank change.
        Refused(NewKernel(null, NewVendor()), TestContexts.AgentForUser, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped), PurchaseErrors.VendorCallbackPhoneNeedsPerson, "phone");

    [Theory]
    [InlineData("12ab5678")]
    [InlineData("123456")]
    [InlineData("+1234567890123456")]
    [InlineData("++37255550101")]
    public void B80_a_malformed_phone_is_refused(string phone) =>
        Refused(NewKernel(null, NewVendor()), P, new SetVendorCallbackPhone(Id(), VendorV, phone), PurchaseErrors.VendorPhoneInvalid, "phone");

    [Fact]
    public void B80_null_clears_the_phone_and_the_same_number_again_saves_nothing()
    {
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        var records = kernel.RecordVersions.Count;

        var same = Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550101"));
        Assert.Empty(same.Records);
        Assert.Equal(records, kernel.RecordVersions.Count);

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, null));
        Assert.Null(Control(kernel)!.CallbackPhone);
    }

    [Fact]
    public void B80_an_unknown_vendor_is_refused() =>
        Refused(NewKernel(null), P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped), PurchaseErrors.VendorNotFound, "vendorId");

    [Fact]
    public void B80_a_stale_expected_version_is_refused()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Name: "Renamed"));

        Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped, ExpectedVersion: 1), PurchaseErrors.VendorVersionConflict, "expectedVersion");
    }

    // --- B81–B83: callbacks ----------------------------------------------------------------------------

    [Fact]
    public void B81_a_callback_is_recorded_on_the_pending_change_with_who_called_which_number_when_and_what_was_said()
    {
        // [SCENARIO] B81
        var kernel = WithBPendingFromQ();
        var versions = VendorVersions(kernel);

        Run(kernel, P, new RecordVendorBankAccountCallback(Id(), VendorV, 3, PhoneAsTyped, CalledAt, CallbackOutcome.Confirmed, "Mari"));

        var expected = new VendorBankAccountControlState(
            VendorV,
            Phone,
            new VendorPendingChangeControl(Q.Actor, 3, [new VendorBankAccountCallback(P.Actor, Phone, CalledAt, CallbackOutcome.Confirmed, "Mari")]));
        Assert.Equal(Json(expected), Json(Control(kernel)));
        Assert.Equal(versions, VendorVersions(kernel));
    }

    [Fact]
    public void B82_a_callback_to_a_number_not_on_file_is_refused_suggesting_to_set_the_callback_phone()
    {
        // [SCENARIO] B82
        var kernel = WithBPendingFromQ();

        var error = Refused(kernel, P, Callback(3, number: "+37255550199"), PurchaseErrors.VendorCallbackNumberNotOnFile, "phoneNumber");

        Assert.Equal("vendor.set-callback-phone", error.Suggestion?.Command);
    }

    [Fact]
    public void B82_a_vendor_without_a_callback_phone_cannot_be_called_back()
    {
        var kernel = NewKernel(null);
        Run(kernel, Q, NewVendor(bankAccounts: [A]));

        Refused(kernel, P, Callback(1), PurchaseErrors.VendorCallbackNumberNotOnFile, "phoneNumber");
    }

    [Fact]
    public void B83_an_agent_cannot_record_a_callback()
    {
        // [SCENARIO] B83
        Refused(WithBPendingFromQ(), TestContexts.AgentForUser, Callback(3), PurchaseErrors.VendorCallbackNeedsPerson);
        Refused(WithBPendingFromQ(), As(ActorKind.System), Callback(3), PurchaseErrors.VendorCallbackNeedsPerson);
    }

    [Fact]
    public void B83_a_callback_needs_a_pending_change_and_the_current_version()
    {
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Refused(kernel, P, Callback(1), PurchaseErrors.VendorNoPendingBankAccountChange, "vendorId");

        var pending = WithBPendingFromQ();
        Refused(pending, P, Callback(2), PurchaseErrors.VendorVersionConflict, "expectedVersion");
    }

    // --- B84–B88: two different people ------------------------------------------------------------------

    [Fact]
    public void B84_a_third_person_confirms_after_a_confirmed_callback_and_the_change_takes_effect()
    {
        // [SCENARIO] B84
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));

        var result = Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 3));

        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));
        Assert.Null(Vendor(kernel).PendingBankAccounts);
        Assert.Equal(4, Vendor(kernel).Version);
        Assert.Null(Control(kernel)!.Pending);
        Assert.Equal(Phone, Control(kernel)!.CallbackPhone);
        Assert.Contains(result.Records, r => r.Record == V && r.Version == 4);
    }

    [Fact]
    public void B85_the_requester_cannot_confirm_their_own_change()
    {
        // [SCENARIO] B85
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));

        var error = Refused(kernel, Q, new ConfirmVendorBankAccountChange(Id(), VendorV, 3), PurchaseErrors.VendorFourEyesSamePerson);

        Assert.Equal("four-eyes-requester", error.Rule);
        Assert.Equal(Json(new[] { A }), Json(Vendor(kernel).BankAccounts));
    }

    [Fact]
    public void B86_the_person_who_called_cannot_also_confirm()
    {
        // [SCENARIO] B86
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));

        var error = Refused(kernel, P, new ConfirmVendorBankAccountChange(Id(), VendorV, 3), PurchaseErrors.VendorFourEyesSamePerson);

        Assert.Equal("four-eyes-callback", error.Rule);
    }

    [Fact]
    public void B87_an_agents_request_for_P_called_back_by_Q_can_be_confirmed_by_P()
    {
        // [SCENARIO] B87: two people took part (Q called, P confirmed); the agent is not P. R put the phone on file, so
        // the rule four-eyes-callback-phone (open question 23) does not stand in P's way.
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, R, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Run(kernel, Q, Callback(2));

        Run(kernel, P, new ConfirmVendorBankAccountChange(Id(), VendorV, 2));

        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));
        Assert.Null(Vendor(kernel).PendingBankAccounts);
    }

    [Fact]
    public void B87_whoever_last_set_the_callback_phone_cannot_confirm()
    {
        // [SCENARIO] B87 with P having put the phone on file (open question 23): one insider must not both choose the
        // number the change is called back on and confirm it. A person who neither set the phone, called nor requested
        // can still confirm.
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Run(kernel, Q, Callback(2));

        var error = Refused(kernel, P, new ConfirmVendorBankAccountChange(Id(), VendorV, 2), PurchaseErrors.VendorFourEyesSamePerson);

        Assert.Equal("four-eyes-callback-phone", error.Rule);
        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).PendingBankAccounts));
        Assert.Empty(Vendor(kernel).BankAccounts);
        Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 2));
        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));
    }

    [Fact]
    public void B88_an_agents_request_for_P_called_back_by_P_cannot_be_confirmed_by_P()
    {
        // [SCENARIO] B88
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Run(kernel, P, Callback(2));

        var error = Refused(kernel, P, new ConfirmVendorBankAccountChange(Id(), VendorV, 2), PurchaseErrors.VendorFourEyesSamePerson);

        Assert.Equal("four-eyes-callback", error.Rule);
        Run(kernel, Q, new ConfirmVendorBankAccountChange(Id(), VendorV, 2));
    }

    // --- B89–B91: the callback must have confirmed, on the number on file -------------------------------

    [Fact]
    public void B89_without_a_callback_nobody_can_confirm()
    {
        // [SCENARIO] B89
        var error = Refused(WithBPendingFromQ(), R, new ConfirmVendorBankAccountChange(Id(), VendorV, 3), PurchaseErrors.VendorCallbackRequired);

        Assert.Equal("vendor.record-bank-account-callback", error.Suggestion?.Command);
    }

    [Theory]
    [InlineData(CallbackOutcome.Denied)]
    [InlineData(CallbackOutcome.NoAnswer)]
    public void B90_the_latest_callback_decides_and_one_that_did_not_confirm_blocks_the_confirmation(CallbackOutcome latest)
    {
        // [SCENARIO] B90
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3, CallbackOutcome.Confirmed));
        Run(kernel, P, Callback(3, latest));

        var error = Refused(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 3), PurchaseErrors.VendorCallbackNotConfirmed);

        Assert.Equal("vendor.reject-bank-account-change", error.Suggestion?.Command);
    }

    [Fact]
    public void B90_a_later_confirmed_callback_after_no_answer_allows_the_confirmation()
    {
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3, CallbackOutcome.NoAnswer));
        Run(kernel, P, Callback(3, CallbackOutcome.Confirmed));

        Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 3));

        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));
    }

    [Fact]
    public void B91_the_callback_phone_cannot_change_or_be_cleared_while_a_change_is_pending()
    {
        // [SCENARIO] B91 (open question 23): the number a pending change was called back on stays on file until the
        // change is confirmed or rejected, so the callback keeps counting; once nothing is pending the phone can change.
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));

        var changed = Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199"), PurchaseErrors.VendorCallbackPhoneLockedWhilePending, "phone");
        Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, null), PurchaseErrors.VendorCallbackPhoneLockedWhilePending, "phone");
        Refused(kernel, R, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199"), PurchaseErrors.VendorCallbackPhoneLockedWhilePending, "phone");

        Assert.Equal("vendor.reject-bank-account-change", changed.Suggestion?.Command);
        Assert.Equal(Phone, Control(kernel)!.CallbackPhone);
        Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 3));
        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199"));
        Assert.Equal("+37255550199", Control(kernel)!.CallbackPhone);
    }

    [Fact]
    public void B91_after_a_rejection_the_phone_can_change_and_the_next_change_is_called_back_on_the_new_number()
    {
        // The way out the refusal suggests: reject, change the phone, request again. The old callback is gone (B94), a
        // callback to the old number no longer goes through, and one to the new number does.
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));
        Run(kernel, P, new RejectVendorBankAccountChange(Id(), VendorV));

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199"));
        Run(kernel, Q, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        var version = Vendor(kernel).Version;

        Refused(kernel, P, Callback(version), PurchaseErrors.VendorCallbackNumberNotOnFile, "phoneNumber");
        Refused(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, version), PurchaseErrors.VendorCallbackRequired);
        Run(kernel, P, Callback(version, number: "+37255550199"));
        Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, version));
        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).BankAccounts));
    }

    // --- B92, B93: step-up -----------------------------------------------------------------------------

    [Fact]
    public void B92_a_confirmer_signed_in_more_than_15_minutes_ago_is_refused_and_nothing_is_saved()
    {
        // [SCENARIO] B92
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));

        Refused(kernel, Person("third-user", minutesAgo: 20), new ConfirmVendorBankAccountChange(Id(), VendorV, 3), KernelErrorCodes.RecentSignInRequired);
        Refused(kernel, R with { SignedInAt = null }, new ConfirmVendorBankAccountChange(Id(), VendorV, 3), KernelErrorCodes.RecentSignInRequired);

        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).PendingBankAccounts));
    }

    [Fact]
    public void B93_a_sync_reactor_cannot_confirm_a_bank_account_change_as_a_follow_up()
    {
        // [SCENARIO] B93 (#223 review item 1): R's plan runs a harmless command whose event a reactor answers with a
        // confirmation; R would be allowed to confirm, but never as a follow-up nobody asked for.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new ConfirmingReactorModule()]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());
        Run(kernel, Q, NewVendor(bankAccounts: [B]));
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, P, Callback(1));

        var result = kernel.Execute(R, CommandPlan.Of(new Ping(Id())));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.StepUpInFollowUp);
        Assert.Empty(Vendor(kernel).BankAccounts);
    }

    // --- B94, B95 ----------------------------------------------------------------------------------------

    [Fact]
    public void B94_a_new_change_after_a_rejection_starts_without_callbacks()
    {
        // [SCENARIO] B94
        var kernel = WithBPendingFromQ();
        Run(kernel, P, Callback(3));
        Run(kernel, P, new RejectVendorBankAccountChange(Id(), VendorV));
        Assert.Null(Control(kernel)!.Pending);
        Run(kernel, Q, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanForeign)]));

        Assert.Empty(Control(kernel)!.Pending!.Callbacks);
        Refused(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 5), PurchaseErrors.VendorCallbackRequired);
    }

    [Fact]
    public void B95_the_creator_of_a_vendor_with_bank_accounts_is_the_requester()
    {
        // [SCENARIO] B95
        var kernel = NewKernel(null);
        Run(kernel, Q, NewVendor(bankAccounts: [A]));
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, P, Callback(1));

        Assert.Equal(Json(new VendorPendingChangeControl(Q.Actor, 1, [new VendorBankAccountCallback(P.Actor, Phone, CalledAt, CallbackOutcome.Confirmed, "Mari")])), Json(Control(kernel)!.Pending));
        Refused(kernel, Q, new ConfirmVendorBankAccountChange(Id(), VendorV, 1), PurchaseErrors.VendorFourEyesSamePerson);
        Run(kernel, R, new ConfirmVendorBankAccountChange(Id(), VendorV, 1));
        Assert.Equal(Json(new[] { A }), Json(Vendor(kernel).BankAccounts));
    }

    [Fact]
    public void A_retried_confirmation_after_the_sign_in_window_returns_the_stored_result()
    {
        // [INVARIANT] Idempotent retries: R's browser lost the reply; the retry 20 minutes later is a duplicate.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var kernel = NewKernel(clock);
        Run(kernel, Q, NewVendor(bankAccounts: [A]));
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, P, Callback(1));
        var confirm = new ConfirmVendorBankAccountChange(Id(), VendorV, 1);
        var r = R with { SignedInAt = clock.Now };
        Assert.True(kernel.Execute(r, CommandPlan.Of(confirm)).Committed);

        clock.Now += TimeSpan.FromMinutes(20);
        var retry = kernel.Execute(r, CommandPlan.Of(confirm));

        Assert.True(retry.Duplicate && retry.Committed, Json(retry.Errors));
    }

    // --- property ----------------------------------------------------------------------------------------

    private sealed record Step(int Actor, int Kind, int Mask, int Pick);

    private sealed record Sequence(bool PhoneOnFile, Step[] Steps);

    private static readonly VendorBankAccount[] Pool = [A, B, new(IbanForeign)];

    [Fact]
    public void Every_bank_account_change_that_took_effect_had_a_requester_a_confirmed_callback_on_file_and_a_different_confirmer()
    {
        // [INVARIANT] Four-eyes: over random requests, phones, callbacks, confirmations and rejections by P, Q, R, S, an
        // agent and the system, every vendor version whose bank accounts in effect changed was saved by a confirmation of
        // a person, and right before it the control record named a requester and a last callback that confirmed, to the
        // number on file, by a person; the confirmer was none of them, nor whoever last set the callback phone. And while a
        // change is pending the phone only ever goes from none to a number, put on file by a person who is not the
        // requester (open question 23, rule four-eyes-requester-phone).
        CommandContext ActorOf(int i) => i switch { 0 => P, 1 => Q, 2 => R, 3 => S, 4 => TestContexts.AgentForUser, _ => As(ActorKind.System) };
        var changes = 0;
        var firstNumbersWhilePending = 0;
        var requesterPhoneRefusals = 0;
        // The kinds are weighted towards callbacks and confirmations, and in half the runs the vendor starts with its callback
        // phone on file, so that changes take effect in every run (an unbiased mix made a change only every few hundred
        // requests); the other runs start without a phone, so the first number is put on file while a change is pending,
        // by the requester or someone else. Every kind, actor and wrong value still occurs.
        var kinds = Gen.Frequency((2, Gen.Const(0)), (2, Gen.Const(1)), (4, Gen.Const(2)), (4, Gen.Const(3)), (1, Gen.Const(4)), (1, Gen.Const(5)));
        var steps = Gen.Select(Gen.Int[0, 5], kinds, Gen.Int[0, 7], Gen.Int[0, 2], (a, k, m, p) => new Step(a, k, m, p)).Array[1, 30];
        Gen.Select(Gen.Bool, steps, (phone, s) => new Sequence(phone, s)).Sample(
            sequence =>
            {
                var kernel = NewKernel(null, NewVendor());
                if (sequence.PhoneOnFile)
                {
                    Run(kernel, S, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
                }

                foreach (var step in sequence.Steps)
                {
                    var version = Vendor(kernel).Version;
                    Command command = step.Kind switch
                    {
                        0 => new RequestVendorBankAccountChange(Id(), VendorV, [.. Pool.Where((_, i) => (step.Mask & (1 << i)) != 0)]),
                        1 => new SetVendorCallbackPhone(Id(), VendorV, step.Pick == 0 ? PhoneAsTyped : step.Pick == 1 ? "+37255550199" : null),
                        2 => Callback(version, step.Mask < 4 ? CallbackOutcome.Confirmed : (CallbackOutcome)step.Pick, step.Mask % 4 == 3 ? "+37255550199" : Phone),
                        3 => new ConfirmVendorBankAccountChange(Id(), VendorV, version),
                        4 => new RejectVendorBankAccountChange(Id(), VendorV),
                        _ => new UpdateVendor(Id(), VendorV, Name: "Vendor " + step.Mask),
                    };
                    var context = ActorOf(step.Actor);
                    var before = Vendor(kernel);
                    var control = Control(kernel);
                    var setter = kernel.State<VendorCallbackPhoneSetterState>(PurchaseStreams.VendorCallbackPhoneSetter(Company, VendorV));
                    var result = kernel.Execute(context, CommandPlan.Of(command));
                    requesterPhoneRefusals += result.Errors.Count(e => e.Rule == "four-eyes-requester-phone");
                    if (result.Committed && command is SetVendorCallbackPhone && control?.Pending is { } pendingBefore && Control(kernel)!.CallbackPhone != control.CallbackPhone)
                    {
                        firstNumbersWhilePending++;
                        Assert.Null(control.CallbackPhone);
                        Assert.NotNull(Control(kernel)!.CallbackPhone);
                        Assert.Equal(ActorKind.Person, context.Actor.Kind);
                        Assert.NotEqual(pendingBefore.RequestedBy.Id, context.Actor.Id);
                    }

                    if (!result.Committed || Json(before.BankAccounts) == Json(Vendor(kernel).BankAccounts))
                    {
                        continue;
                    }

                    changes++;
                    Assert.IsType<ConfirmVendorBankAccountChange>(command);
                    Assert.Equal(ActorKind.Person, context.Actor.Kind);
                    var pending = Assert.IsType<VendorPendingChangeControl>(control?.Pending);
                    var last = Assert.IsType<VendorBankAccountCallback>(pending.Callbacks.Count == 0 ? null : pending.Callbacks[^1]);
                    Assert.Equal(CallbackOutcome.Confirmed, last.Outcome);
                    Assert.Equal(ActorKind.Person, last.RecordedBy.Kind);
                    Assert.Equal(control!.CallbackPhone, last.PhoneNumber);
                    Assert.NotEqual(pending.RequestedBy.Id, context.Actor.Id);
                    Assert.NotEqual(last.RecordedBy.Id, context.Actor.Id);
                    Assert.NotEqual(Assert.IsType<VendorCallbackPhoneSetterState>(setter).SetBy.Id, context.Actor.Id);
                    Assert.Equal(Json(before.PendingBankAccounts), Json(Vendor(kernel).BankAccounts));
                }
            },
            iter: 500,
            threads: 1);

        Assert.True(changes > 0, "Some changes must take effect, or the property proves nothing.");
        Assert.True(firstNumbersWhilePending > 0, "A first number must be put on file while a change is pending in some runs.");
        Assert.True(requesterPhoneRefusals > 0, "A requester must try to put the first number on file in some runs.");
    }

    /// <summary>A clock fixed at a moment that tests can move.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>A harmless command of the test module below.</summary>
[ContractName("four-eyes-test.ping")]
public sealed record Ping(Guid CommandId) : Command(CommandId);

/// <summary>The event of <see cref="Ping"/>.</summary>
[ContractName("four-eyes-test.pinged")]
public sealed record Pinged(Guid CommandId) : Event;

/// <summary>A module whose sync reactor answers every ping with a confirmation of vendor V's pending change at version 1 (spec B93).</summary>
public sealed class ConfirmingReactorModule : IModule, ISyncReactor<Pinged>
{
    public string Name => "four-eyes-test";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<Pinged>()
            .Projection<Pinged>("four-eyes-test.ping", (_, e) => e as Pinged)
            .Handle<Ping>((c, _) => Decision.Emit(StreamId.For("four-eyes-test.ping", c.CommandId.ToString("D")), new Pinged(c.CommandId)))
            .React(this);

    public IEnumerable<Command> React(Pinged @event, IReadContext reads) =>
        [new ConfirmVendorBankAccountChange(DerivedIds.For(reads.Context.Tenant, "four-eyes-test", @event.CommandId.ToString("D")), PurchaseTestData.VendorV, 1)];
}
