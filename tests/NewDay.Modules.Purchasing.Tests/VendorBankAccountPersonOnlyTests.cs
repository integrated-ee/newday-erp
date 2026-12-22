using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.PersonOnly;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The four-eyes control of a vendor's bank accounts (spec docs/specs/slice-3/bank.md §6) at the step just before each of
/// its three commands of #859: S puts the callback phone on file, Q requests account B, P records the callback, R confirms.
/// </summary>
internal static class VendorControlWorld
{
    public const string P = "test-user";
    public const string Q = "second-user";
    public const string R = "third-user";
    public const string S = "fourth-user";

    public static readonly Guid UnknownVendor = new("00000000-0000-4000-8000-0000000859f1");

    /// <summary>The company, the Estonian pack and vendor V without a bank account, a callback phone or a pending change.</summary>
    public static InMemoryKernel WithVendor(IModule[] more, TimeProvider clock)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]), clock);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewVendor() })
        {
            Commit(kernel, SignedIn(P), command);
        }

        return kernel;
    }

    /// <summary>S's phone on file and Q's request for account B pending; returns the vendor's version.</summary>
    public static (InMemoryKernel Kernel, long Version) WithPendingChange(IModule[] more, TimeProvider clock)
    {
        var kernel = WithVendor(more, clock);
        Commit(kernel, SignedIn(S), new SetVendorCallbackPhone(PurchaseTestData.Id(), VendorV, FourEyes.PhoneAsTyped));
        Commit(kernel, SignedIn(Q), new RequestVendorBankAccountChange(PurchaseTestData.Id(), VendorV, [new VendorBankAccount(IbanB)]));
        return (kernel, kernel.State<VendorState>(PurchaseStreams.Vendor(PurchaseTestData.Company, VendorV))!.Version);
    }

    public static RecordVendorBankAccountCallback Callback(Guid commandId, Guid vendor, long version) =>
        new(commandId, vendor, version, FourEyes.Phone, FourEyes.CalledAt, CallbackOutcome.Confirmed, "Mari");
}

/// <summary>#859: <c>vendor.set-callback-phone</c>, a step-up command too, keeps <c>vendor.callback-phone-needs-person</c> on <c>phone</c> (spec bank B80).</summary>
public sealed class SetVendorCallbackPhonePersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(PurchaseErrors.VendorCallbackPhoneNeedsPerson, "callback-phone-by-person", "phone");

    protected override bool StepUp => true;

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock) =>
        new(VendorControlWorld.WithVendor(more, clock), id => new SetVendorCallbackPhone(id, VendorV, FourEyes.PhoneAsTyped), VendorControlWorld.S);

    [Fact]
    public void An_agent_naming_an_unknown_vendor_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => new SetVendorCallbackPhone(id, VendorControlWorld.UnknownVendor, FourEyes.PhoneAsTyped));
}

/// <summary>#859: <c>vendor.record-bank-account-callback</c> keeps <c>vendor.callback-needs-person</c> (spec bank B83).</summary>
public sealed class RecordVendorBankAccountCallbackPersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(PurchaseErrors.VendorCallbackNeedsPerson, "callback-by-person");

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock)
    {
        var (kernel, version) = VendorControlWorld.WithPendingChange(more, clock);
        return new PersonOnlyWorld(kernel, id => VendorControlWorld.Callback(id, VendorV, version), VendorControlWorld.P);
    }

    [Fact]
    public void An_agent_naming_an_unknown_vendor_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => VendorControlWorld.Callback(id, VendorControlWorld.UnknownVendor, 1));
}

/// <summary>
/// #859: <c>vendor.confirm-bank-account-change</c>, a step-up command too, keeps <c>vendor.bank-account-change-needs-person</c>
/// (spec purchases P13).
/// </summary>
public sealed class ConfirmVendorBankAccountChangePersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(PurchaseErrors.VendorBankAccountChangeNeedsPerson, "confirm-by-person");

    protected override bool StepUp => true;

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock)
    {
        var (kernel, version) = VendorControlWorld.WithPendingChange(more, clock);
        Commit(kernel, SignedIn(VendorControlWorld.P), VendorControlWorld.Callback(PurchaseTestData.Id(), VendorV, version));
        return new PersonOnlyWorld(kernel, id => new ConfirmVendorBankAccountChange(id, VendorV, version), VendorControlWorld.R);
    }

    [Fact]
    public void An_agent_naming_an_unknown_vendor_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => new ConfirmVendorBankAccountChange(id, VendorControlWorld.UnknownVendor, 1));
}
