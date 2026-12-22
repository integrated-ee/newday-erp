using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.PersonOnly;
using NewDay.Modules.Purchasing;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The givens of B50 (docs/specs/slice-3/bank.md) on the scenarios' clock: bank account LHV, vendor V with account A in
/// effect the four-eyes way, invoice PI-1 of 1000.00 and payment PM-1 that applies it, not yet in a payment file.
/// </summary>
internal static class PaymentFileWorld
{
    public const string P = "test-user";

    public static readonly Guid File = new("6f1e0000-0000-4000-8000-0000000859f1");

    public static readonly Guid UnknownFile = new("6f1e0000-0000-4000-8000-0000000859f2");

    public static CreatePaymentFile Create(Guid commandId, string bankAccount = Lhv) => new(commandId, File, bankAccount, Nov20, [new PaymentFileLine("PM-1")]);

    public static InMemoryKernel WithPm1(IModule[] more, TimeProvider clock)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]), clock);
        Given(kernel, SignedIn(P), NewCompany(), ApplyPack(), NewLhv(), NewVendor());
        Given(kernel, SignedIn("fourth-user"), new SetVendorCallbackPhone(Guid.NewGuid(), VendorV, CallbackPhoneAsTyped));
        Given(kernel, SignedIn("second-user"), new RequestVendorBankAccountChange(Guid.NewGuid(), VendorV, [new VendorBankAccount(IbanA, BicA)]));
        var version = Vendor(kernel).Version;
        Given(kernel, SignedIn(P), new RecordVendorBankAccountCallback(Guid.NewGuid(), VendorV, version, CallbackPhone, Now.AddMinutes(-45), CallbackOutcome.Confirmed, "Mari"));
        Given(kernel, SignedIn("third-user"), new ConfirmVendorBankAccountChange(Guid.NewGuid(), VendorV, version));
        Given(kernel, SignedIn(P), PurchaseInvoice(1000.00m), Pay(1000.00m, applications: Apply("PI-1")));
        return kernel;
    }
}

/// <summary>#859: <c>payment-file.create</c>, a step-up command too, keeps <c>payment-file.needs-person</c> (spec bank B59, B60).</summary>
public sealed class CreatePaymentFilePersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(BankErrors.FileNeedsPerson, "payment-file-by-person");

    protected override bool StepUp => true;

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock) =>
        new(PaymentFileWorld.WithPm1(more, clock), id => PaymentFileWorld.Create(id), PaymentFileWorld.P);

    [Fact]
    public void An_agent_naming_an_unknown_bank_account_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => PaymentFileWorld.Create(id, bankAccount: "UNKNOWN"));
}

/// <summary>#859: <c>payment-file.regenerate</c>, a step-up command too, keeps <c>payment-file.needs-person</c> (spec bank B61).</summary>
public sealed class RegeneratePaymentFilePersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(BankErrors.FileNeedsPerson, "payment-file-by-person");

    protected override bool StepUp => true;

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock)
    {
        var kernel = PaymentFileWorld.WithPm1(more, clock);
        Given(kernel, SignedIn(PaymentFileWorld.P), PaymentFileWorld.Create(Guid.NewGuid()));
        return new PersonOnlyWorld(kernel, id => new RegeneratePaymentFile(id, PaymentFileWorld.File, "The bank did not accept the file"), PaymentFileWorld.P);
    }

    [Fact]
    public void An_agent_naming_an_unknown_file_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => new RegeneratePaymentFile(id, PaymentFileWorld.UnknownFile, "The bank did not accept the file"));
}
