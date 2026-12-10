using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Shared givens of the bank scenarios (docs/specs/slice-3/bank.md): company "Demo OÜ" with the Estonian pack (bank
/// 1020, payment series PR and PM, reference scheme EE-731), company bank account LHV, customer C "Acme OÜ" with SI-1
/// 434.00 (reference 13) and SI-2 124.00 (reference 26), vendor V "Tarnija AS" with account A in effect, people P, Q
/// and R signed in a minute ago, and statement S1 with lines L1–L4.
/// </summary>
public static class BankTestData
{
    public static readonly TenantId Tenant = TestContexts.Default.Tenant;
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000b0c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000b0d1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000b0e1");
    public static readonly Guid VendorW = new("00000000-0000-4000-8000-00000000b0e2");

    public const string CompanyName = "Demo OÜ";
    public const string CustomerName = "Acme OÜ";
    public const string CustomerDName = "Beta AS";
    public const string VendorName = "Tarnija AS";
    public const string VendorWName = "Teine Tarnija OÜ";

    public const string Eur = "EUR";
    public const string Usd = "USD";

    public const string Lhv = "LHV";
    public const string LhvName = "LHV arveldus";
    public const string LhvIban = "EE367700771000000001";
    public const string LhvBic = "LHVBEE22";
    public const string SebIban = "EE231010220000000001";
    public const string PayerIban = "EE097700771000000002";
    public const string IbanA = "EE382200221020145685";
    public const string IbanB = "EE471000001020145685";
    public const string IbanC = "DE89370400440532013000";
    public const string BicA = "HABAEE2X";

    public const string CallbackPhone = "+37255550101";
    public const string CallbackPhoneAsTyped = "+372 5555 0101";

    public const string BankGl = EstonianAccounts.Bank;
    public const string Cash = EstonianAccounts.Cash;
    public const string Receivables = EstonianAccounts.Receivables;
    public const string Payables = EstonianAccounts.Payables;
    public const string Purchases = EstonianAccounts.Purchases;
    public const string SecondBank = "1021";

    public const string S1Id = "LHV-2026-11-001";
    public const string S2Id = "LHV-2026-11-002";

    public static readonly DateOnly Nov1 = new(2026, 11, 1);
    public static readonly DateOnly Nov5 = new(2026, 11, 5);
    public static readonly DateOnly Nov10 = new(2026, 11, 10);
    public static readonly DateOnly Nov11 = new(2026, 11, 11);
    public static readonly DateOnly Nov12 = new(2026, 11, 12);
    public static readonly DateOnly Nov19 = new(2026, 11, 19);
    public static readonly DateOnly Nov20 = new(2026, 11, 20);
    public static readonly DateOnly Nov21 = new(2026, 11, 21);
    public static readonly DateOnly Nov30 = new(2026, 11, 30);
    public static readonly DateOnly Dec1 = new(2026, 12, 1);

    // --- people and other actors -------------------------------------------------------------------

    /// <summary>A person signed in <paramref name="minutesAgo"/> minutes before now (the in-memory kernel's default clock is the system clock).</summary>
    public static CommandContext Person(string id, double minutesAgo = 1) =>
        TestContexts.Default with { Actor = new Actor(id, ActorKind.Person), OnBehalfOf = null, SignedInAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo) };

    /// <summary>Person P, the default test user, signed in a minute ago.</summary>
    public static CommandContext P => Person("test-user");

    /// <summary>Person Q, signed in a minute ago.</summary>
    public static CommandContext Q => Person("second-user");

    /// <summary>Person R, signed in a minute ago.</summary>
    public static CommandContext R => Person("third-user");

    /// <summary>An agent acting for P.</summary>
    public static CommandContext AgentForP => TestContexts.AgentForUser;

    public static CommandContext As(ActorKind kind) =>
        TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null, SignedInAt = null };

    // --- modules and commands ----------------------------------------------------------------------

    /// <summary>Finance, sales, purchasing, payments (with its purchases wiring), bank and the EU and Estonian packs, in hook order.</summary>
    public static IModule[] AllModules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany() => new(Id(), Company.Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid? customerId = null, string name = CustomerName) =>
        new(Id(), customerId ?? CustomerC, name, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    public static CreateVendor NewVendor(Guid? vendorId = null, string name = VendorName, IReadOnlyList<VendorBankAccount>? bankAccounts = null) =>
        new(Id(), vendorId ?? VendorV, name, EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", bankAccounts, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    public static CreateBankAccount NewLhv(string code = Lhv, string iban = LhvIban, string glAccount = BankGl, string? currency = null, string? bic = LhvBic, string name = LhvName) =>
        new(Id(), code, name, iban, glAccount, currency, bic);

    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting") =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    /// <summary>SI-1: 3 × 100.00 and 1 × 50.00 at 24 % = 434.00, posted 5 Nov to C (reference 13 under EE-731).</summary>
    public static PostSalesInvoice Si1() => new(Id(), CustomerC, Nov5, [Line(3m, 100.00m), Line(1m, 50.00m, "Travel")]);

    /// <summary>SI-2: 1 × 100.00 at 24 % = 124.00, posted 5 Nov to C (unless given) (reference 26).</summary>
    public static PostSalesInvoice Si2(Guid? customerId = null) => new(Id(), customerId ?? CustomerC, Nov5, [Line(1m, 100.00m)]);

    /// <summary>A purchase invoice of V (unless given) with <paramref name="total"/> on 2100 (exempt, no VAT), vendor invoice number <paramref name="vendorInvoiceNo"/>, posted 5 Nov.</summary>
    public static PostPurchaseInvoice PurchaseInvoice(decimal total, string vendorInvoiceNo = "A-1001", Guid? vendorId = null) =>
        new(Id(), vendorId ?? VendorV, vendorInvoiceNo, Nov5, Nov5, [new PurchaseLine("Goods", 1m, total, Purchases, EstonianTaxCategories.Exempt)]);

    public static PaymentApplication Apply(string documentNo, decimal? amount = null) => new(documentNo, amount);

    /// <summary>A payment made to V (unless given) from 1020 (unless given) on 20 Nov (unless given).</summary>
    public static RecordMadePayment Pay(
        decimal amount,
        DateOnly? postingDate = null,
        Guid? vendorId = null,
        string bankAccount = BankGl,
        string? currency = null,
        string? reference = null,
        Guid? bankEntryId = null,
        params PaymentApplication[] applications) =>
        new(Id(), vendorId ?? VendorV, postingDate ?? Nov20, bankAccount, amount, currency, reference, applications.Length == 0 ? null : applications, bankEntryId);

    /// <summary>A payment received from C (unless given) into 1020 on 10 Nov (unless given).</summary>
    public static RecordReceivedPayment Receive(
        decimal amount,
        DateOnly? postingDate = null,
        Guid? customerId = null,
        string bankAccount = BankGl,
        string? currency = null,
        string? reference = null,
        Guid? bankEntryId = null,
        params PaymentApplication[] applications) =>
        new(Id(), customerId ?? CustomerC, postingDate ?? Nov10, bankAccount, amount, currency, reference, applications.Length == 0 ? null : applications, bankEntryId);

    // --- statements --------------------------------------------------------------------------------

    /// <summary>A content hash for <paramref name="seed"/>: <c>sha256:</c> and 64 lowercase hex digits.</summary>
    public static string Hash(string seed) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));

    public static BankStatementLine L1 => new(Nov10, 434.00m, Nov10, "A1", null, CustomerName, PayerIban, "13", null);

    public static BankStatementLine L2 => new(Nov12, 124.00m, Nov12, "A2", null, CustomerName, PayerIban, null, "Arve SI-2, viitenumber 26");

    public static BankStatementLine L3 => new(Nov20, -1000.00m, Nov20, "A3", "PM-1", VendorName, IbanA, null, "A-1001");

    public static BankStatementLine L4 => new(Nov30, -2.50m, Nov30, "A4", null, null, null, null, "Teenustasu");

    /// <summary>Statement S1 of LHV: 1–30 Nov, opening 1000.00, L1–L4, closing 555.50.</summary>
    public static ImportBankStatement S1(Guid? commandId = null) =>
        new(commandId ?? Id(), Lhv, LhvIban, S1Id, Nov1, Nov30, Eur, 1000.00m, 555.50m, [L1, L2, L3, L4]);

    /// <summary>A statement of LHV with the given lines whose closing balance is opening + lines.</summary>
    public static ImportBankStatement Statement(string statementId, decimal opening, params BankStatementLine[] lines) =>
        new(Id(), Lhv, LhvIban, statementId, Nov1, Nov30, Eur, opening, opening + lines.Sum(l => l.Amount), lines);

    /// <summary>A credit line on <paramref name="date"/> (10 Nov unless given).</summary>
    public static BankStatementLine Credit(decimal amount, string? reference = null, string? remittance = null, string? bankRef = null, DateOnly? date = null, string? iban = PayerIban) =>
        new(date ?? Nov10, amount, date ?? Nov10, bankRef, null, CustomerName, iban, reference, remittance);

    /// <summary>A debit line on <paramref name="date"/> (20 Nov unless given) of <paramref name="amount"/> (positive; the line is negative).</summary>
    public static BankStatementLine Debit(decimal amount, string? endToEndId = null, string? iban = null, string? bankRef = null, DateOnly? date = null) =>
        new(date ?? Nov20, -amount, date ?? Nov20, bankRef, endToEndId, null, iban, null, null);

    /// <summary>The id of line <paramref name="line"/> of LHV's statement <paramref name="statementId"/>.</summary>
    public static Guid EntryId(string statementId, int line, string bankAccount = Lhv) => BankEntries.Id(Tenant, Company, bankAccount, statementId, line);

    public static Guid E1 => EntryId(S1Id, 1);
    public static Guid E2 => EntryId(S1Id, 2);
    public static Guid E3 => EntryId(S1Id, 3);
    public static Guid E4 => EntryId(S1Id, 4);

    public static PartyRef C => SalesStreams.Party(CustomerC);
    public static PartyRef V => PurchaseStreams.Party(VendorV);

    // --- kernels -----------------------------------------------------------------------------------

    /// <summary>A kernel with the company and the pack, and then <paramref name="more"/>, each run by P and required to succeed.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), time);
        Given(kernel, P, [NewCompany(), ApplyPack(), .. more]);
        return kernel;
    }

    /// <summary>Company, pack, LHV, customers C and D, vendor V (no bank account).</summary>
    public static InMemoryKernel WithParties() => NewKernel(null, NewLhv(), NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor());

    /// <summary><see cref="WithParties"/> and SI-1, SI-2 posted.</summary>
    public static InMemoryKernel WithInvoices()
    {
        var kernel = WithParties();
        Given(kernel, P, Si1(), Si2());
        return kernel;
    }

    /// <summary>The B10 givens: invoices and PM-1 1000.00 to V from 1020 on 20 Nov, unapplied.</summary>
    public static InMemoryKernel WithInvoicesAndPm1()
    {
        var kernel = WithInvoices();
        Given(kernel, P, Pay(1000.00m));
        return kernel;
    }

    /// <summary>B10: the givens and S1 imported.</summary>
    public static InMemoryKernel WithS1()
    {
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, S1());
        return kernel;
    }

    /// <summary>Runs each command as its own plan as <paramref name="context"/>; each must succeed.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {command.GetType().Name} was refused: {Json(result.Errors)}");
        }
    }

    /// <summary>
    /// Simulates, checks the simulation changed nothing, executes, and checks both agree (design rule 3); returns the
    /// execution. Works for refusals too.
    /// </summary>
    public static ExecutionResult Exec(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary><see cref="Exec"/> that must succeed.</summary>
    public static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = Exec(kernel, context, commands);
        Assert.True(result.Committed && result.Succeeded, $"Expected success, got {Json(result.Errors)}");
        return result;
    }

    /// <summary><see cref="Exec"/> that must be refused with <paramref name="code"/> (on <paramref name="field"/> when given) and change nothing.</summary>
    public static TypedError Refused(InMemoryKernel kernel, CommandContext context, Command command, string code, string? field = null)
    {
        var before = Snapshot(kernel);
        var result = Exec(kernel, context, command);
        Assert.False(result.Committed, $"Expected refusal {code}, but it committed.");
        Assert.Equal(before, Snapshot(kernel));
        var error = result.Errors.FirstOrDefault(e => e.Code == code && (field is null || e.Field == field));
        Assert.True(error is not null, $"Expected {code}{(field is null ? "" : " on " + field)}, got {Json(result.Errors)}");
        return error!;
    }

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        errors = s.Errors,
        records = s.Records,
    }).ToArray());

    /// <summary>Everything the kernel holds, as text: compare before and after to prove nothing changed.</summary>
    public static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        log = kernel.Log.Count,
        journal = kernel.Journal.Count,
        records = kernel.RecordVersions.Count,
        numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
    });

    public static TState? State<TState>(InMemoryKernel kernel, StreamId stream)
        where TState : class => kernel.State<TState>(stream);

    public static BankEntryState Entry(InMemoryKernel kernel, Guid entryId) =>
        kernel.State<BankEntryState>(BankStreams.Entry(Company, entryId)) ?? throw new InvalidOperationException($"No bank entry {entryId}.");

    public static OpenItemState Item(InMemoryKernel kernel, string documentNo) =>
        kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo)) ?? throw new InvalidOperationException($"No open item {documentNo}.");

    public static T One<T>(ExecutionResult result)
        where T : Event => Assert.Single(result.Events.Select(e => e.Event).OfType<T>());

    public static T[] All<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    public static decimal Balance(InMemoryKernel kernel, string account) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount);

    // --- vendor bank accounts through the four-eyes flow (spec §6) ---------------------------------------

    public static VendorState Vendor(InMemoryKernel kernel, Guid? vendorId = null) =>
        kernel.State<VendorState>(PurchaseStreams.Vendor(Company, vendorId ?? VendorV)) ?? throw new InvalidOperationException("No such vendor.");

    /// <summary>The vendor's callback phone on file, or null.</summary>
    public static string? CallbackPhoneOf(InMemoryKernel kernel, Guid vendorId) =>
        kernel.State<VendorBankAccountControlState>(PurchaseStreams.VendorBankAccountControl(Company, vendorId))?.CallbackPhone;

    /// <summary>
    /// Makes <paramref name="accounts"/> the vendor's bank accounts in effect the way the spec allows: Q requests the
    /// change, P puts the callback phone on file (once) and records a confirmed callback, R confirms.
    /// </summary>
    public static void ConfirmAccounts(InMemoryKernel kernel, Guid vendorId, params VendorBankAccount[] accounts)
    {
        if (CallbackPhoneOf(kernel, vendorId) is null)
        {
            Given(kernel, P, new SetVendorCallbackPhone(Id(), vendorId, CallbackPhoneAsTyped));
        }

        Given(kernel, Q, new RequestVendorBankAccountChange(Id(), vendorId, accounts));
        RecordConfirmedCallbackAndConfirm(kernel, vendorId);
    }

    /// <summary>For a change already pending: P records a confirmed callback, R confirms.</summary>
    public static void RecordConfirmedCallbackAndConfirm(InMemoryKernel kernel, Guid vendorId)
    {
        if (CallbackPhoneOf(kernel, vendorId) is null)
        {
            Given(kernel, P, new SetVendorCallbackPhone(Id(), vendorId, CallbackPhoneAsTyped));
        }

        var version = Vendor(kernel, vendorId).Version;
        Given(kernel, P, new RecordVendorBankAccountCallback(Id(), vendorId, version, CallbackPhone, new DateTimeOffset(2026, 11, 20, 9, 15, 0, TimeSpan.Zero), CallbackOutcome.Confirmed, "Mari"));
        Given(kernel, R, new ConfirmVendorBankAccountChange(Id(), vendorId, version));
    }

    /// <summary>A clock fixed at <paramref name="now"/>.</summary>
    public sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
