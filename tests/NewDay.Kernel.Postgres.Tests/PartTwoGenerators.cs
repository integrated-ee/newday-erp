using CsCheck;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Random kernel part 2 commands over small key spaces: customer saves and set-backs (sometimes
/// refused: blank names, missing customers, versions that do not exist, texts that are not records),
/// credit checks that read the sync projection, mixed with the toy account commands whose invoices
/// feed the sync projection and whose deposits and withdrawals feed the read model.
/// </summary>
public static class PartTwoGenerators
{
    /// <summary>The customers commands pick from.</summary>
    public static IReadOnlyList<string> Customers { get; } = ["K1", "K2"];

    /// <summary>Record texts the kernel's restore command picks from: two customers, an event stream and two malformed texts.</summary>
    public static IReadOnlyList<string> RecordTexts { get; } = ["toy-customer/K1", "toy-customer/K2", "toy.account/A", "nonsense", "toy-unknown/K1"];

    /// <summary>Customer commands, the module's restore and the kernel's <see cref="RestoreRecordVersion"/>.</summary>
    public static Gen<Command> MasterData { get; } = CreateMasterData();

    /// <summary>Credit checks, which read the credit-used sync projection row.</summary>
    public static Gen<Command> Credit { get; } =
        Gen.Select(Gen.Guid, Gen.OneOf(Generators.ToyAccounts.ToArray()), (id, a) => (Command)new CheckCredit(id, a));

    /// <summary>Toy account commands, master data and credit checks mixed.</summary>
    public static Gen<Command> All { get; } = Gen.OneOf<Command>(Generators.Toy, Generators.Toy, MasterData, MasterData, Credit);

    private static Gen<Command> CreateMasterData()
    {
        var customer = Gen.OneOf(Customers.ToArray());
        var name = Gen.Select(Gen.Int[0, 4], n => n == 0 ? " " : "Name " + n);
        var vat = Gen.Select(Gen.Int[0, 2], n => n == 0 ? null : "EE10" + n);

        var create = Gen.Select(Gen.Guid, customer, name, vat, Gen.Int[0, 60], (id, c, n, v, d) => (Command)new CreateToyCustomer(id, c, n, v, d));
        var update = Gen.Select(Gen.Guid, customer, name, vat, Gen.Int[0, 60], (id, c, n, v, d) => (Command)new UpdateToyCustomer(id, c, n, v, d));
        var extend = Gen.Select(Gen.Guid, customer, Gen.Int[1, 30], (id, c, d) => (Command)new ExtendPaymentDays(id, c, d));
        var restore = Gen.Select(Gen.Guid, customer, Gen.Int[0, 4], (id, c, v) => (Command)new RestoreToyCustomerVersion(id, c, v));
        var restoreRecord = Gen.Select(Gen.Guid, Gen.OneOf(RecordTexts.ToArray()), Gen.Int[0, 4], (id, r, v) => (Command)new RestoreRecordVersion(id, r, v));

        return Gen.OneOf<Command>(create, create, update, extend, restore, restoreRecord, restoreRecord);
    }
}
