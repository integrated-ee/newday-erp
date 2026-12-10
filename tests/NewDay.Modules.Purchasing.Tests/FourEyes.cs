using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The people and steps of the four-eyes control for vendor bank account changes (spec docs/specs/slice-3/bank.md §6,
/// #215): P (the default test user), Q, R and S, each signed in a minute ago; a callback phone on file; a confirmed
/// callback recorded by P and the confirmation by R. Existing purchases tests that confirm a change use
/// <see cref="Confirm"/>, so their vendor states and versions stay what P11–P20 say.
/// </summary>
public static class FourEyes
{
    public const string Phone = "+37255550101";

    public const string PhoneAsTyped = "+372 5555 0101";

    public static readonly DateTimeOffset CalledAt = new(2026, 11, 20, 9, 15, 0, TimeSpan.Zero);

    /// <summary>A person signed in <paramref name="minutesAgo"/> minutes ago (by the system clock, which the in-memory kernel uses by default).</summary>
    public static CommandContext Person(string id, double minutesAgo = 1) =>
        TestContexts.Default with { Actor = new Actor(id, ActorKind.Person), OnBehalfOf = null, SignedInAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo) };

    /// <summary>P: the default test user (<see cref="TestContexts.Default"/>'s actor), signed in a minute ago.</summary>
    public static CommandContext P => Person(TestContexts.Default.Actor.Id);

    public static CommandContext Q => Person("second-user");

    public static CommandContext R => Person("third-user");

    /// <summary>S: a fourth person who puts callback phones on file, so neither the requester, the caller nor the confirmer did (rules four-eyes-requester-phone and four-eyes-callback-phone).</summary>
    public static CommandContext S => Person("fourth-user");

    public static VendorBankAccountControlState? Control(InMemoryKernel kernel, Guid? vendorId = null) =>
        kernel.State<VendorBankAccountControlState>(PurchaseStreams.VendorBankAccountControl(Company, vendorId ?? VendorV));

    public static RecordVendorBankAccountCallback Callback(long version, CallbackOutcome outcome = CallbackOutcome.Confirmed, string number = Phone, Guid? vendorId = null) =>
        new(Id(), vendorId ?? VendorV, version, number, CalledAt, outcome, "Mari");

    /// <summary>
    /// Confirms the change pending at vendor version <paramref name="version"/> the way #215 allows: S puts the callback
    /// phone on file when there is none (not the requester, often P, nor the confirmer), P records a confirmed callback;
    /// R confirms. Returns R's confirmation.
    /// </summary>
    public static ExecutionResult Confirm(InMemoryKernel kernel, long version, Guid? vendorId = null, Guid? commandId = null)
    {
        var vendor = vendorId ?? VendorV;
        if (Control(kernel, vendor)?.CallbackPhone is null)
        {
            Run(kernel, S, new SetVendorCallbackPhone(Id(), vendor, PhoneAsTyped));
        }

        Run(kernel, P, Callback(version, vendorId: vendor));
        return Run(kernel, R, new ConfirmVendorBankAccountChange(commandId ?? Id(), vendor, version));
    }
}
