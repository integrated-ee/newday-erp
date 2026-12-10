using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.FourEyes;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Review of #215 (new tests, implementer; spec docs/specs/slice-3/bank.md open question 23): the callback phone's
/// expected version is the bank control record's, the first number put on file while a change is pending is never the
/// requester's choice, and the phone setter record is never set back.
/// </summary>
public sealed class VendorCallbackPhoneReviewTests
{
    private static readonly VendorBankAccount A = new(IbanA);

    private static TypedError Refused(InMemoryKernel kernel, CommandContext context, Command command, string code)
    {
        var records = kernel.RecordVersions.Count;
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.False(result.Committed, $"Expected {code}, but it committed.");
        Assert.Equal(records, kernel.RecordVersions.Count);
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    [Fact]
    public void The_expected_version_is_the_control_records_with_0_for_none_and_a_stale_one_is_refused()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, Name: "Renamed"));

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped, ExpectedVersion: 0));
        Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199", ExpectedVersion: 0), PurchaseErrors.VendorVersionConflict);
        Refused(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199", ExpectedVersion: 2), PurchaseErrors.VendorVersionConflict);
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199", ExpectedVersion: 1));

        Assert.Equal("+37255550199", Control(kernel)!.CallbackPhone);
    }

    [Fact]
    public void While_a_change_is_pending_the_first_number_is_put_on_file_by_another_person_never_by_the_requester()
    {
        var kernel = NewKernel(null);
        Run(kernel, Q, NewVendor(bankAccounts: [A]));

        var error = Refused(kernel, Q, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped), PurchaseErrors.VendorFourEyesSamePerson);
        Assert.Equal(("four-eyes-requester-phone", "phone"), (error.Rule, error.Field));

        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Assert.Equal(Phone, Control(kernel)!.CallbackPhone);
        Run(kernel, R, Callback(1));
        Refused(kernel, P, new ConfirmVendorBankAccountChange(Id(), VendorV, 1), PurchaseErrors.VendorFourEyesSamePerson);
    }

    [Fact]
    public void The_phone_setter_record_is_never_set_back_with_the_generic_restore()
    {
        var kernel = NewKernel(null, NewVendor());
        Run(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        Run(kernel, Q, new SetVendorCallbackPhone(Id(), VendorV, "+37255550199"));
        var setter = PurchaseStreams.VendorCallbackPhoneSetter(Company, VendorV);

        Refused(kernel, TestContexts.Default, new RestoreRecordVersion(Id(), setter.ToString(), 1), PurchaseErrors.VendorRestoreThroughVendorCommand);
    }
}
