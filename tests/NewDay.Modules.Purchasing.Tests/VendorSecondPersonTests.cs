using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.FourEyes;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec docs/specs/second-person-setting.md SP6 and SP12 to SP16 (#1107): in a company that needs no second person, one person
/// requests, calls and confirms a vendor's bank account. The callback stays. Ann is P, <see cref="TestContexts.AgentForUser"/> is
/// her Bot. That a company with no record is as it was (SP16) is also what <see cref="VendorFourEyesTests"/> proves, unchanged.
/// </summary>
public sealed class VendorSecondPersonTests
{
    private const string OtherPhone = "+37255550199";

    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly VendorBankAccount A = new(IbanA);

    private static readonly VendorBankAccount B = new(IbanB);

    private static CommandContext Bot => TestContexts.AgentForUser;

    private static void SetSecondPerson(InMemoryKernel kernel, bool required) => Run(kernel, P, new SetSecondPerson(Id(), required));

    private static InMemoryKernel Off(params Command[] more)
    {
        var kernel = NewKernel(null, more);
        SetSecondPerson(kernel, false);
        return kernel;
    }

    /// <summary>Off; vendor V without bank accounts, its callback phone put on file by Ann, and B requested by <paramref name="requester"/> (version 2).</summary>
    private static InMemoryKernel OffWithBPending(CommandContext requester)
    {
        var kernel = Off(NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, requester, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        return kernel;
    }

    private static VendorState Vendor(InMemoryKernel kernel) => kernel.State<VendorState>(V)!;

    private static ConfirmVendorBankAccountChange ConfirmB(long version = 2) => new(Id(), VendorV, version);

    /// <summary>The command is refused with one error, simulated and executed alike, and saves nothing.</summary>
    private static TypedError Refused(InMemoryKernel kernel, CommandContext who, Command command)
    {
        var records = kernel.RecordVersions.Count;
        var simulated = kernel.Simulate(who, CommandPlan.Of(command));
        var result = kernel.Execute(who, CommandPlan.Of(command));
        Assert.False(result.Committed);
        Assert.Equal(Json(result.Errors), Json(simulated.Errors));
        Assert.Equal(records, kernel.RecordVersions.Count);
        return Assert.Single(result.Errors);
    }

    /// <summary>The command commits, and simulating it said the same.</summary>
    private static ExecutionResult Accepted(InMemoryKernel kernel, CommandContext who, Command command)
    {
        var simulated = kernel.Simulate(who, CommandPlan.Of(command));
        var result = Run(kernel, who, command);
        Assert.Equal(Json(simulated.Records), Json(result.Records));
        Assert.Equal(Json(simulated.Warnings), Json(result.Warnings));
        return result;
    }

    private static void InEffect(InMemoryKernel kernel, params VendorBankAccount[] accounts)
    {
        Assert.Equal(Json(accounts), Json(Vendor(kernel).BankAccounts));
        Assert.Null(Vendor(kernel).PendingBankAccounts);
        Assert.Null(Control(kernel)!.Pending);
    }

    [Fact]
    public void SP6_the_person_approves_the_vendor_their_agent_asked_for_once_no_second_person_is_needed()
    {
        // [SCENARIO] SP6 with the shipped command.
        var kernel = NewKernel(null);
        var create = NewVendor(bankAccounts: [A]);
        var asked = kernel.Execute(Bot, CommandPlan.Of(create));
        Assert.False(asked.Committed);
        var approval = asked.Policy!.ApprovalId!.Value;
        Assert.Equal(ApprovalErrorCodes.SelfApproval, Refused(kernel, P, new ApproveApproval(Id(), approval)).Code);

        SetSecondPerson(kernel, false);
        Run(kernel, P, new ApproveApproval(Id(), approval));

        // The vendor is there; its bank account still needs the callback (decision 7 of the bank spec stays).
        Assert.Equal((VendorVName, 1L), (Vendor(kernel).Name, kernel.Load(V).Version));
        Assert.Empty(Vendor(kernel).BankAccounts);
        Assert.Equal(Json(new[] { A }), Json(Vendor(kernel).PendingBankAccounts));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == create.CommandId);
        Assert.Equal((Bot.Actor, (Actor?)P.Actor, (Actor?)P.Actor), (audit.Actor, audit.OnBehalfOf, Assert.Single(audit.PolicyDecisions).Approver));
    }

    [Fact]
    public void SP12_one_person_calls_back_and_confirms_what_their_agent_requested()
    {
        // [SCENARIO] SP12
        var kernel = OffWithBPending(Bot);

        Accepted(kernel, P, Callback(2));
        var confirm = ConfirmB();
        Accepted(kernel, P, confirm);

        InEffect(kernel, B);
        // Decision 7: the history names everybody, also when it is one person.
        var control = kernel.RecordVersions.Where(r => r.Record == PurchaseStreams.VendorBankAccountControl(Company, VendorV)).ToArray();
        var before = Assert.IsType<VendorBankAccountControlState>(control[^2].State);
        Assert.Equal((Bot.Actor, P.Actor), (before.Pending!.RequestedBy, Assert.Single(before.Pending.Callbacks).RecordedBy));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == confirm.CommandId);
        Assert.Equal((P.Actor, (Actor?)null), (audit.Actor, audit.OnBehalfOf));
    }

    [Fact]
    public void SP13_one_person_requests_puts_the_phone_on_file_calls_and_confirms()
    {
        // [SCENARIO] SP13
        var kernel = Off(NewVendor());
        Run(kernel, P, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        var phone = Accepted(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        var warning = Assert.Single(phone.Warnings);
        Assert.Equal(PurchaseErrors.VendorCallbackPhoneSamePerson, warning.Code);
        Assert.True(warning.Args is null or { Count: 0 }, "The warning's texts name no argument.");
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));
        Assert.Equal(Phone, Control(kernel)!.CallbackPhone);
        Assert.Empty(Accepted(kernel, P, Callback(2)).Warnings);
        Accepted(kernel, P, ConfirmB());

        InEffect(kernel, B);
    }

    [Fact]
    public void SP13_the_phone_warning_is_given_only_when_it_is_off_and_a_change_waits()
    {
        // Decision 10, the other sides. Off, nothing waits.
        var kernel = Off(NewVendor());
        Assert.Empty(Accepted(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped)).Warnings);

        // On, a change waits: somebody else than the requester puts the first number on file, as today.
        var on = NewKernel(null, NewVendor());
        Run(on, Q, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Assert.Empty(Accepted(on, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped)).Warnings);
    }

    [Fact]
    public void SP14_the_callback_and_the_recent_sign_in_stay()
    {
        // [SCENARIO] SP14
        var kernel = OffWithBPending(P);

        Assert.Equal(PurchaseErrors.VendorCallbackRequired, Refused(kernel, P, ConfirmB()).Code);
        foreach (var outcome in new[] { CallbackOutcome.NoAnswer, CallbackOutcome.Denied })
        {
            Run(kernel, P, Callback(2, outcome));
            Assert.Equal(PurchaseErrors.VendorCallbackNotConfirmed, Refused(kernel, P, ConfirmB()).Code);
        }

        Run(kernel, P, Callback(2));
        Assert.Equal(KernelErrorCodes.RecentSignInRequired, Refused(kernel, Person(P.Actor.Id, minutesAgo: 20), ConfirmB()).Code);
        Assert.Empty(Vendor(kernel).BankAccounts);

        Run(kernel, P, ConfirmB());
        InEffect(kernel, B);
    }

    [Fact]
    public void SP14_no_agent_calls_confirms_or_sets_the_phone()
    {
        // Decision 6 and "What stays": only a person, also while no second person is needed.
        var kernel = Off(NewVendor());
        Run(kernel, P, new RequestVendorBankAccountChange(Id(), VendorV, [B]));

        Assert.Equal(PurchaseErrors.VendorCallbackPhoneNeedsPerson, Refused(kernel, Bot, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped)).Code);
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Assert.Equal(PurchaseErrors.VendorCallbackNeedsPerson, Refused(kernel, Bot, Callback(2)).Code);
        Run(kernel, P, Callback(2));
        Assert.Equal(PurchaseErrors.VendorBankAccountChangeNeedsPerson, Refused(kernel, Bot, ConfirmB()).Code);
    }

    [Fact]
    public void SP15_the_phone_stays_locked_and_only_the_number_on_file_counts()
    {
        // [SCENARIO] SP15
        var kernel = OffWithBPending(Bot);

        Assert.Equal(PurchaseErrors.VendorCallbackPhoneLockedWhilePending, Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, OtherPhone)).Code);
        Assert.Equal(PurchaseErrors.VendorCallbackPhoneLockedWhilePending, Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, null)).Code);
        Assert.Equal(PurchaseErrors.VendorCallbackNumberNotOnFile, Refused(kernel, P, Callback(2, number: OtherPhone)).Code);
        Assert.Equal(PurchaseErrors.VendorCallbackRequired, Refused(kernel, P, ConfirmB()).Code);
    }

    [Theory]
    [InlineData("four-eyes-requester")]
    [InlineData("four-eyes-callback")]
    [InlineData("four-eyes-callback-phone")]
    public void SP16_turned_on_again_every_rule_of_two_people_holds_at_once(string rule)
    {
        // [SCENARIO] SP16 with a record that says true, and decision 5: the steps before it were taken while it was off.
        var kernel = Off(NewVendor());
        CommandContext For(string held) => rule == held ? P : Q;
        Run(kernel, For("four-eyes-callback-phone"), new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, For("four-eyes-requester"), new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        Run(kernel, For("four-eyes-callback"), Callback(2));
        SetSecondPerson(kernel, true);

        var error = Refused(kernel, P, ConfirmB());

        Assert.Equal((PurchaseErrors.VendorFourEyesSamePerson, rule), (error.Code, error.Rule));
        Run(kernel, R, ConfirmB());
        InEffect(kernel, B);
    }

    [Fact]
    public void SP16_turned_on_again_the_requester_does_not_put_the_phone_on_file()
    {
        // [SCENARIO] SP16, rule four-eyes-requester-phone.
        var kernel = Off(NewVendor());
        Run(kernel, P, new RequestVendorBankAccountChange(Id(), VendorV, [B]));
        SetSecondPerson(kernel, true);

        Assert.Equal("four-eyes-requester-phone", Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped)).Rule);

        Run(kernel, Q, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
    }

    [Fact]
    public void SP24_a_confirmation_that_waited_is_judged_again_when_another_person_approves_it()
    {
        // Decision 5 on a vendor's bank account: stored while the setting was off, approved by Ben (R) with it on again.
        var kernel = OffWithBPending(P);
        Run(kernel, P, new UpdatePolicy(Id(), [new PolicyRule("confirm", ActorKind.Person, "vendor.confirm-bank-account-change", AutonomyLevel.ApprovalRequired)]));
        Run(kernel, P, Callback(2));
        var asked = kernel.Execute(P, CommandPlan.Of(ConfirmB()));
        Assert.False(asked.Committed);
        var approval = Assert.NotNull(asked.Policy?.ApprovalId);
        SetSecondPerson(kernel, true);

        Assert.Equal(PurchaseErrors.VendorFourEyesSamePerson, Refused(kernel, R, new ApproveApproval(Id(), approval)).Code);

        Assert.Empty(Vendor(kernel).BankAccounts);
        Assert.Equal(Json(new[] { B }), Json(Vendor(kernel).PendingBankAccounts));

        // Control: off, the same approval goes through, so nothing but the setting refused it.
        SetSecondPerson(kernel, false);
        Run(kernel, R, new ApproveApproval(Id(), approval));
        InEffect(kernel, B);
    }

    // --- property ----------------------------------------------------------------------------------------

    private sealed record Step(int Actor, int Kind, int Mask, int Pick);

    private static readonly VendorBankAccount[] Pool = [A, B, new(IbanForeign)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_bank_account_in_effect_was_confirmed_by_a_person_after_a_confirmed_callback_to_the_number_on_file(bool toggles)
    {
        // [INVARIANT] Properties 1 (no record: two people) and 2 (on or off: a person and a confirmed callback).
        CommandContext ActorOf(int i) => i switch { 0 or 1 or 2 => P, 3 => Q, 4 => R, 5 => Bot, _ => As(ActorKind.System) };
        int changes = 0, alone = 0;
        var kinds = toggles
            ? Gen.Frequency((2, Gen.Const(0)), (2, Gen.Const(1)), (5, Gen.Const(2)), (5, Gen.Const(3)), (1, Gen.Const(4)), (1, Gen.Const(5)))
            : Gen.Frequency((2, Gen.Const(0)), (2, Gen.Const(1)), (5, Gen.Const(2)), (5, Gen.Const(3)), (1, Gen.Const(4)));
        Gen.Select(Gen.Int[0, 6], kinds, Gen.Int[0, 7], Gen.Int[0, 2], (a, k, m, p) => new Step(a, k, m, p)).Array[5, 35].Sample(
            steps =>
            {
                var kernel = NewKernel(null, NewVendor());
                var required = true;
                foreach (var step in steps)
                {
                    if (step.Kind == 5)
                    {
                        required = !required;
                        SetSecondPerson(kernel, required);
                        continue;
                    }

                    var (before, control) = (Vendor(kernel), Control(kernel));
                    var setter = kernel.State<VendorCallbackPhoneSetterState>(PurchaseStreams.VendorCallbackPhoneSetter(Company, VendorV));
                    Command command = step.Kind switch
                    {
                        0 => new RequestVendorBankAccountChange(Id(), VendorV, [.. Pool.Where((_, i) => (step.Mask & (1 << i)) != 0)]),
                        1 => new SetVendorCallbackPhone(Id(), VendorV, step.Mask == 0 ? OtherPhone : PhoneAsTyped),
                        2 => Callback(before.Version, step.Mask < 5 ? CallbackOutcome.Confirmed : (CallbackOutcome)step.Pick, step.Mask == 1 ? OtherPhone : Phone),
                        3 => ConfirmB(before.Version),
                        _ => new RejectVendorBankAccountChange(Id(), VendorV),
                    };
                    var who = ActorOf(step.Actor);
                    var result = kernel.Execute(who, CommandPlan.Of(command));
                    if (!result.Committed || Json(before.BankAccounts) == Json(Vendor(kernel).BankAccounts))
                    {
                        continue;
                    }

                    changes++;
                    Assert.IsType<ConfirmVendorBankAccountChange>(command);
                    Assert.Equal(ActorKind.Person, who.Actor.Kind);
                    var pending = control!.Pending!;
                    var last = pending.Callbacks[^1];
                    Assert.Equal((CallbackOutcome.Confirmed, ActorKind.Person, control.CallbackPhone), (last.Outcome, last.RecordedBy.Kind, last.PhoneNumber));
                    Assert.Equal(Json(before.PendingBankAccounts), Json(Vendor(kernel).BankAccounts));
                    if (new[] { pending.RequestedBy.Id, last.RecordedBy.Id, setter!.SetBy.Id }.Contains(who.Actor.Id))
                    {
                        alone++;
                        Assert.False(required, "While a second person is needed the confirmer did none of the other steps.");
                    }
                }

                if (!toggles)
                {
                    Assert.Null(kernel.State<SecondPersonState>(SecondPerson.Record(Company)));
                }
            },
            iter: 400,
            threads: 1);

        Assert.True(changes > 0, "Some changes must take effect, or the property proves nothing.");
        Assert.True(alone > 0 == toggles, $"One person alone must have confirmed some changes only when the setting changes; got {alone}.");
    }
}
