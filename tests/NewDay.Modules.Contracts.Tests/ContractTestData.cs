using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Shared givens of the contract scenarios (spec docs/specs/slice-4/contracts.md, "Test data"): company EE (EUR, fiscal
/// year 2026) with the Estonian pack (receivables 1200, SERVICES revenue 3000, STANDARD 24 % to 2410, series SI and SC),
/// customers C "Acme OÜ" and D "Beta OÜ" (DOMESTIC, 14 days), and the contracts CT-1, CT-2 and CT-3. Every command runs
/// in <see cref="TestContexts.Default"/> (the person <c>test-user</c>) unless a test says otherwise.
/// </summary>
public static class ContractTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly TenantId Tenant = TestContexts.Default.Tenant;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");

    public const string Ct1 = "CT-1";
    public const string Ct2 = "CT-2";
    public const string Ct3 = "CT-3";

    public const string Eur = "EUR";
    public const string Usd = "USD";

    public const string Si = SalesNumberSeries.Invoice;

    public static DateOnly D(int year, int month, int day) => new(year, month, day);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static DateOnly Oct(int day) => new(2026, 10, day);

    public static DateOnly Sep(int day) => new(2026, 9, day);

    /// <summary>The modules of a contracts company, in hook order: finance, sales, contracts, then the country packs.</summary>
    public static IModule[] AllModules() => [new FinanceModule(), new SalesModule(), new ContractsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>The same plus the scheduler, for scheduled billing.</summary>
    public static IModule[] ScheduledModules() => [new FinanceModule(), new SalesModule(), new ContractsModule(), new SchedulerModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany(Guid? commandId = null) => new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null) => new(commandId ?? Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid customerId, string name, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId, name, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic);

    public static CreateCustomer CustomerCCommand(Guid? commandId = null) => NewCustomer(CustomerC, "Acme OÜ", commandId);

    public static CreateCustomer CustomerDCommand(Guid? commandId = null) => NewCustomer(CustomerD, "Beta OÜ", commandId);

    /// <summary>A contract line, SERVICES at STANDARD unless given.</summary>
    public static ContractLine Line(string description, decimal quantity, decimal unitPrice, string? taxCategory = EstonianTaxCategories.Standard, string productGroup = EstonianPostingGroups.Services) =>
        new(description, quantity, unitPrice, productGroup, taxCategory);

    /// <summary>CT-1's line L1 "Hosting" 1 × 49.90.</summary>
    public static ContractLine L1 => Line("Hosting", 1m, 49.90m);

    /// <summary>CT-1's line L2 "Support hours" 5 × 60.00.</summary>
    public static ContractLine L2 => Line("Support hours", 5m, 60.00m);

    /// <summary>CT-1 "Hosting and support" for C: from 1 Nov 2026, monthly, in advance, [L1, L2].</summary>
    public static CreateContract Ct1Contract(DateOnly? endDate = null, string? reference = null, Guid? commandId = null) =>
        new(commandId ?? Id(), Ct1, CustomerC, "Hosting and support", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [L1, L2], endDate, Reference: reference);

    /// <summary>CT-2 "Maintenance" for D: from 1 Oct 2026, quarterly, in arrears, 1 × 900.00.</summary>
    public static CreateContract Ct2Contract(Guid? commandId = null) =>
        new(commandId ?? Id(), Ct2, CustomerD, "Maintenance", Oct(1), BillingInterval.Quarterly, BillingTiming.InArrears, [Line("Maintenance", 1m, 900.00m)]);

    /// <summary>CT-3 "Licences" for C: from 1 Sep 2026, monthly, in advance, 10 × 1.11.</summary>
    public static CreateContract Ct3Contract(Guid? commandId = null) =>
        new(commandId ?? Id(), Ct3, CustomerC, "Licences", Sep(1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Licence", 10m, 1.11m)]);

    /// <summary>A monthly in-advance contract for C with one line.</summary>
    public static CreateContract MonthlyContract(string code, DateOnly start, ContractLine line, string? currency = null, string? reference = null) =>
        new(Id(), code, CustomerC, "Contract " + code, start, BillingInterval.Monthly, BillingTiming.InAdvance, [line], Currency: currency, Reference: reference);

    public static RunContractBilling Run(DateOnly billingDate, string? contractCode = null, Guid? commandId = null) => new(commandId ?? Id(), billingDate, contractCode);

    public static BillContractPeriod BillPeriod(string code, DateOnly periodStart, DateOnly billingDate) => new(Id(), code, periodStart, billingDate);

    public static PostSalesCreditMemo Credit(string invoiceNo, DateOnly postingDate) => new(Id(), invoiceNo, postingDate);

    public static IndexContractPrices Index(string code, decimal percent, DateOnly effectiveFrom) => new(Id(), code, percent, effectiveFrom);

    /// <summary>A scenario with company EE, the pack and customers C and D.</summary>
    public static Scenario WithCustomers() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand());

    /// <summary>A kernel with company EE, the pack, customers C and D, then <paramref name="more"/> executed each as its own plan.</summary>
    public static InMemoryKernel NewKernel(params Command[] more) => NewKernel(null, more);

    /// <summary>The same on a given clock.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), time);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), .. more]);
        return kernel;
    }

    /// <summary>Executes each command as its own plan; fails the test unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            Run(kernel, context, command);
        }
    }

    /// <summary>Executes one command as a plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>Executes one command in the default context; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command) => Run(kernel, TestContexts.Default, command);

    /// <summary>Simulates, then executes a command; checks both agree and the simulation wrote nothing (K3), like the scenario DSL.</summary>
    public static ExecutionResult Try(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var ctx = context ?? TestContexts.Default;
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(ctx, CommandPlan.Of(command));
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(ctx, CommandPlan.Of(command));
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary>The one error with this code, on this field when given; fails otherwise and when the plan committed.</summary>
    public static TypedError Refused(ExecutionResult result, string code, string? field = null)
    {
        Assert.False(result.Committed, $"Expected refusal {code}, but the plan committed.");
        return Assert.Single(result.Errors, e => e.Code == code && (field is null || e.Field == field));
    }

    /// <summary>The contract's record state, or null.</summary>
    public static ContractState? Contract(InMemoryKernel kernel, string code) => kernel.State<ContractState>(ContractStreams.Contract(Company, code));

    /// <summary>The contract's billing ledger, or null.</summary>
    public static ContractBillingState? Billing(InMemoryKernel kernel, string code) => kernel.State<ContractBillingState>(ContractStreams.Billing(Company, code));

    /// <summary>The posted invoice with this number; fails when there is none.</summary>
    public static SalesInvoicePosted Invoice(InMemoryKernel kernel, string no) =>
        kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no))?.Invoice ?? throw new InvalidOperationException($"No invoice {no}.");

    /// <summary>The last number drawn from the SI series (0 when none).</summary>
    public static long LastInvoiceNo(InMemoryKernel kernel) => kernel.LastSequence(Company, Si);

    /// <summary>Events of one type in a result, in order.</summary>
    public static T[] EventsOf<T>(ExecutionResult result) where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    /// <summary>Events of one type in the kernel's log, oldest first.</summary>
    public static T[] LoggedEvents<T>(InMemoryKernel kernel) where T : Event => [.. kernel.Log.Select(e => e.Event).OfType<T>()];

    /// <summary>The commands a result's steps ran, by contract name, in order.</summary>
    public static string[] StepNames(ExecutionResult result) => [.. result.Steps.Select(s => ContractNameAttribute.Of(s.Command.GetType()) ?? s.Command.GetType().Name)];

    /// <summary>The sales invoice commands of a result's steps, in order.</summary>
    public static PostSalesInvoice[] InvoiceSteps(ExecutionResult result) => [.. result.Steps.Select(s => s.Command).OfType<PostSalesInvoice>()];

    /// <summary>Canonical JSON, the comparison the scenario DSL uses (decimals normalized).</summary>
    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>Asserts two values are equal as canonical JSON.</summary>
    public static void JsonEqual(object? expected, object? actual) => Assert.Equal(Json(expected), Json(actual));

    /// <summary>Account and amount of every line of an entry, in order.</summary>
    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    /// <summary>The one committed entry with this document number.</summary>
    public static PostedEntry Entry(InMemoryKernel kernel, string documentNo) =>
        Assert.Single(kernel.Journal, e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal));

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What a simulation must leave unchanged: log, journal, records and number series.</summary>
    public static string Snapshot(InMemoryKernel kernel) =>
        Json(new
        {
            log = kernel.Log.Count,
            journal = kernel.Journal.Count,
            records = kernel.RecordVersions.Count,
            numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
        });

    /// <summary>A result's steps as JSON, the way the scenario DSL compares simulate with execute.</summary>
    public static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
}
