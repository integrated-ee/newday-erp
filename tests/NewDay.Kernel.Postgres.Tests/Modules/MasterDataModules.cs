using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

// Toy modules for kernel part 2 (#28 projections and read models, #29 versioned master data, #30
// simulate). They sit next to the existing ToyModule (deposit accounts and invoices) and are
// installed together with it.

// ---- versioned master data: a customer card -------------------------------------------------------

/// <summary>A toy customer card: versioned master data, not an event stream.</summary>
/// <param name="Name">The customer's name; never blank.</param>
/// <param name="VatNo">The VAT number, or null.</param>
/// <param name="PaymentDays">Payment terms in days.</param>
public sealed record ToyCustomer(string Name, string? VatNo, int PaymentDays);

[ContractName("toy-customer.create")]
public sealed record CreateToyCustomer(Guid CommandId, string CustomerNo, string Name, string? VatNo, int PaymentDays) : Command(CommandId);

[ContractName("toy-customer.update")]
public sealed record UpdateToyCustomer(Guid CommandId, string CustomerNo, string Name, string? VatNo, int PaymentDays) : Command(CommandId);

/// <summary>Adds days to the payment terms: a change relative to the current version, so a lost update would show.</summary>
[ContractName("toy-customer.extend-payment-days")]
public sealed record ExtendPaymentDays(Guid CommandId, string CustomerNo, int Days) : Command(CommandId);

/// <summary>The module's own set-back command, built with <see cref="MasterData.Restore"/>.</summary>
[ContractName("toy-customer.restore-version")]
public sealed record RestoreToyCustomerVersion(Guid CommandId, string CustomerNo, long Version) : Command(CommandId);

/// <summary>Customers as versioned records in category <see cref="Category"/>.</summary>
public sealed class ToyCustomerModule : IModule
{
    public const string Category = "toy-customer";

    public const string NameRequired = "toy-customer.name-required";

    public const string NotFound = "toy-customer.not-found";

    public const string Exists = "toy-customer.exists";

    public string Name => "toy-customer";

    public static StreamId Customer(string no) => StreamId.For(Category, no);

    public void Register(IModuleBuilder builder) => builder
        .Record<ToyCustomer>(Category)
        .Handle<CreateToyCustomer>(Create)
        .Handle<UpdateToyCustomer>(Update)
        .Handle<ExtendPaymentDays>(Extend)
        .Handle<RestoreToyCustomerVersion>((c, reads) => MasterData.Restore(reads, Customer(c.CustomerNo), c.Version));

    private static TypedError MissingName() =>
        new(NameRequired, "A customer needs a name.", "name", "name-required");

    private static TypedError Missing(string no) =>
        new(NotFound, $"Customer {no} does not exist.", "customerNo", "customer-exists", new SuggestedCommand("toy-customer.create", "Create the customer first."));

    private static Decision Create(CreateToyCustomer c, IReadContext reads)
    {
        if (string.IsNullOrWhiteSpace(c.Name))
        {
            return Decision.Refuse(MissingName());
        }

        return reads.Get<ToyCustomer>(Customer(c.CustomerNo)) is not null
            ? Decision.Refuse(new TypedError(Exists, $"Customer {c.CustomerNo} already exists.", "customerNo", "customer-unique"))
            : Decision.Save(Customer(c.CustomerNo), new ToyCustomer(c.Name, c.VatNo, c.PaymentDays));
    }

    private static Decision Update(UpdateToyCustomer c, IReadContext reads)
    {
        if (string.IsNullOrWhiteSpace(c.Name))
        {
            return Decision.Refuse(MissingName());
        }

        return reads.Get<ToyCustomer>(Customer(c.CustomerNo)) is null
            ? Decision.Refuse(Missing(c.CustomerNo))
            : Decision.Save(Customer(c.CustomerNo), new ToyCustomer(c.Name, c.VatNo, c.PaymentDays));
    }

    private static Decision Extend(ExtendPaymentDays c, IReadContext reads) =>
        reads.Get<ToyCustomer>(Customer(c.CustomerNo)) is { } customer
            ? Decision.Save(Customer(c.CustomerNo), customer with { PaymentDays = customer.PaymentDays + c.Days })
            : Decision.Refuse(Missing(c.CustomerNo));
}

// ---- synchronous projections: credit used per toy account ----------------------------------------

/// <summary>Credit used by a toy account: the sum and count of its invoices, folded from <see cref="InvoiceIssued"/>.</summary>
public sealed record ToyCreditUsed(string AccountNo, decimal Used, int Invoices);

/// <summary>How many invoices of at least <see cref="ToyCreditModule.LargeInvoice"/> were issued (one row, key "all").</summary>
public sealed record ToyLargeInvoices(int Count, decimal Total);

/// <summary>What the last <see cref="CheckCredit"/> of an account saw.</summary>
public sealed record ToyCreditCheck(string AccountNo, decimal Used, int Invoices);

/// <summary>Reads the credit-used row and records what it saw, so a test can see exactly what a later step read.</summary>
[ContractName("toy-credit.check")]
public sealed record CheckCredit(Guid CommandId, string AccountNo) : Command(CommandId);

[ContractName("toy-credit.checked")]
public sealed record CreditChecked(string AccountNo, decimal Used, int Invoices) : Event;

/// <summary>
/// A synchronous projection of credit used per account from the <see cref="ToyModule"/>'s invoices, a
/// validator that refuses an invoice taking an account over <see cref="Limit"/>, and a second sync
/// projection whose key function skips small invoices (key null).
/// </summary>
public sealed class ToyCreditModule : IModule
{
    public const string Category = "toy-credit.used";

    public const string LargeCategory = "toy-credit.large";

    public const string CheckCategory = "toy-credit.check";

    public const string LimitExceeded = "toy-credit.limit-exceeded";

    public const decimal Limit = 1000m;

    public const decimal LargeInvoice = 300m;

    public string Name => "toy-credit";

    public static StreamId Used(string accountNo) => StreamId.For(Category, accountNo);

    public static StreamId Large => StreamId.For(LargeCategory, "all");

    public static StreamId Check(string accountNo) => StreamId.For(CheckCategory, accountNo);

    public void Register(IModuleBuilder builder) => builder
        .Event<CreditChecked>()
        .Projection<ToyCreditCheck>(CheckCategory, (state, e) => e is CreditChecked c ? new ToyCreditCheck(c.AccountNo, c.Used, c.Invoices) : state)
        .SyncProjection<InvoiceIssued, ToyCreditUsed>(
            Category,
            e => e.AccountNo,
            (row, e) => new ToyCreditUsed(e.AccountNo, (row?.Used ?? 0m) + e.Amount, (row?.Invoices ?? 0) + 1))
        .SyncProjection<InvoiceIssued, ToyLargeInvoices>(
            LargeCategory,
            e => e.Amount >= LargeInvoice ? "all" : null,
            (row, e) => new ToyLargeInvoices((row?.Count ?? 0) + 1, (row?.Total ?? 0m) + e.Amount))
        .Validate(new WithinCreditLimit())
        .Handle<CheckCredit>((c, reads) =>
        {
            var row = reads.Get<ToyCreditUsed>(Used(c.AccountNo));
            return Decision.Emit(Check(c.AccountNo), new CreditChecked(c.AccountNo, row?.Used ?? 0m, row?.Invoices ?? 0));
        });

    private sealed class WithinCreditLimit : ICommandValidator<IssueInvoice>
    {
        public IEnumerable<TypedError> Validate(IssueInvoice command, IReadContext reads)
        {
            var used = reads.Get<ToyCreditUsed>(Used(command.AccountNo))?.Used ?? 0m;
            if (used + command.Amount > Limit)
            {
                yield return new TypedError(LimitExceeded, $"Account {command.AccountNo} has used {used} of {Limit}.", "amount", "credit-limit");
            }
        }
    }
}

// ---- asynchronous read model: balance per account -------------------------------------------------

/// <summary>A row of <see cref="ToyBalancesModule.Model"/>: a balance and how many events changed it.</summary>
public sealed record ToyBalanceRow(decimal Balance, int Movements);

/// <summary>
/// Read model <see cref="Model"/>: balance per account from <see cref="Deposited"/> and
/// <see cref="Withdrawn"/>; a row whose balance reaches zero is deleted (unless
/// <paramref name="keepZeroRows"/>, the "changed fold" of a later version). The row
/// <see cref="CounterKey"/> counts every event folded, so an event applied twice shows.
/// </summary>
/// <param name="version">The read model's version.</param>
/// <param name="keepZeroRows">True to keep rows at zero instead of deleting them.</param>
public sealed class ToyBalancesModule(int version = 1, bool keepZeroRows = false) : IModule
{
    public const string Model = "toy-balances.by-account";

    /// <summary>Sorts after every account key (ordinal).</summary>
    public const string CounterKey = "~events";

    public string Name => "toy-balances";

    public void Register(IModuleBuilder builder) =>
        builder.ReadModel<ToyBalanceRow>(Model, version, (recorded, rows) => Apply(recorded, rows, keepZeroRows));

    private static void Apply(RecordedEvent recorded, IReadModelRows<ToyBalanceRow> rows, bool keepZero)
    {
        var counter = rows.Get(CounterKey);
        rows.Put(CounterKey, new ToyBalanceRow(0m, (counter?.Movements ?? 0) + 1));

        var (account, delta) = recorded.Event switch
        {
            Deposited d => (d.AccountNo, d.Amount),
            Withdrawn w => (w.AccountNo, -w.Amount),
            _ => ((string?)null, 0m),
        };
        if (account is null)
        {
            return;
        }

        var row = rows.Get(account) ?? new ToyBalanceRow(0m, 0);
        var next = new ToyBalanceRow(row.Balance + delta, row.Movements + 1);
        if (next.Balance == 0m && !keepZero)
        {
            rows.Delete(account);
        }
        else
        {
            rows.Put(account, next);
        }
    }
}

// ---- a module that writes streams the wrong way -----------------------------------------------------

[ContractName("toy-misuse.noted")]
public sealed record Noted(string Text) : Event;

/// <summary>Appends an event into a customer record.</summary>
[ContractName("toy-misuse.emit-into-record")]
public sealed record EmitIntoRecord(Guid CommandId, string CustomerNo) : Command(CommandId);

/// <summary>Saves a record version into a toy account, an event stream.</summary>
[ContractName("toy-misuse.save-into-event-stream")]
public sealed record SaveIntoEventStreamCategory(Guid CommandId, string AccountNo) : Command(CommandId);

/// <summary>Saves a state of the wrong type into a customer record.</summary>
[ContractName("toy-misuse.save-wrong-type")]
public sealed record SaveWrongStateType(Guid CommandId, string CustomerNo) : Command(CommandId);

/// <summary>Appends an event into a credit-used row, a synchronous projection only the kernel writes.</summary>
[ContractName("toy-misuse.emit-into-sync-row")]
public sealed record EmitIntoSyncRow(Guid CommandId, string AccountNo) : Command(CommandId);

/// <summary>Saves a record version into a credit-used row.</summary>
[ContractName("toy-misuse.save-into-sync-row")]
public sealed record SaveIntoSyncRow(Guid CommandId, string AccountNo) : Command(CommandId);

/// <summary>A buggy module: every command writes a record or a sync projection row the wrong way.</summary>
public sealed class ToyMisuseModule : IModule
{
    public string Name => "toy-misuse";

    public void Register(IModuleBuilder builder) => builder
        .Event<Noted>()
        .Handle<EmitIntoRecord>((c, _) => Decision.Emit(ToyCustomerModule.Customer(c.CustomerNo), new Noted("note")))
        .Handle<SaveIntoEventStreamCategory>((c, _) => Decision.Save(ToyModule.Account(c.AccountNo), new ToyAccount(c.AccountNo, "Saved", 1m)))
        .Handle<SaveWrongStateType>((c, _) => Decision.Save(ToyCustomerModule.Customer(c.CustomerNo), new ToyAccount(c.CustomerNo, "Wrong", 0m)))
        .Handle<EmitIntoSyncRow>((c, _) => Decision.Emit(ToyCreditModule.Used(c.AccountNo), new Noted("note")))
        .Handle<SaveIntoSyncRow>((c, _) => Decision.Save(ToyCreditModule.Used(c.AccountNo), new ToyCreditUsed(c.AccountNo, 0m, 0)));
}

/// <summary>The modules the kernel part 2 tests install together.</summary>
public static class PartTwoModules
{
    /// <summary>Fresh instances: toy accounts, customers, credit, balances read model and the misuse module.</summary>
    public static IModule[] All() =>
        [new ToyModule(), new ToyCustomerModule(), new ToyCreditModule(), new ToyBalancesModule(), new ToyMisuseModule()];
}
