using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Shared givens of the CRM scenarios (spec docs/specs/slice-2/crm.md): company EE (EUR, fiscal year from
/// 1 Jan 2026) with the Estonian pack applied (accounts 1200/3000/2410, VAT 24 %, series SI, SC and SQ),
/// customer C "Acme OÜ" in DOMESTIC, company contact K, person P working for K. Every command runs in
/// <see cref="TestContexts.Default"/> (actor <c>test-user</c>) unless a test says otherwise.
/// </summary>
public static class CrmTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>The acting person of the default context.</summary>
    public const string TestUser = "test-user";

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");
    public const string CustomerName = "Acme OÜ";

    /// <summary>Company contact K.</summary>
    public static readonly Guid ContactK = new("00000000-0000-4000-8000-0000000000a1");

    /// <summary>Person P, working for K.</summary>
    public static readonly Guid PersonP = new("00000000-0000-4000-8000-0000000000b1");

    /// <summary>Opportunity O.</summary>
    public static readonly Guid OpportunityO = new("00000000-0000-4000-8000-0000000000d1");

    /// <summary>Quote Q.</summary>
    public static readonly Guid QuoteQ = new("00000000-0000-4000-8000-0000000000e1");

    /// <summary>A second quote.</summary>
    public static readonly Guid QuoteQ2 = new("00000000-0000-4000-8000-0000000000e2");

    public static readonly DateOnly Nov5 = new(2026, 11, 5);
    public static readonly DateOnly Nov30 = new(2026, 11, 30);
    public static readonly DateOnly Dec15 = new(2026, 12, 15);

    public const string Eur = "EUR";
    public const string Usd = "USD";

    /// <summary>The modules of a CRM company, in hook order: finance, sales, crm, then the country packs.</summary>
    public static IModule[] AllModules() => [new FinanceModule(), new SalesModule(), new CrmModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None);

    public static CreateCompany NewCompany() => new(Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid? customerId = null, string name = CustomerName) =>
        new(Id(), customerId ?? CustomerC, name, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    public static CreateCurrency CreateUsd() => new(Id(), Usd, "US dollar", 2);

    public static SetExchangeRate UsdRate(DateOnly validFrom, decimal rate) => new(Id(), Usd, validFrom, rate);

    /// <summary>Company contact K "Põhja Puit OÜ" (spec R1).</summary>
    public static CreateContact NewCompanyContact(Guid? contactId = null, string name = "Põhja Puit OÜ", Guid? commandId = null) =>
        new(commandId ?? Id(), contactId ?? ContactK, ContactKind.Company, name, Email: "info@pohjapuit.ee", Phone: "+372 600 0000", RegistrationNumber: "10000002", Address: "Pärnu mnt 10, Tallinn");

    /// <summary>Person P "Mari Maasikas", CFO of K (spec R2).</summary>
    public static CreateContact NewPerson(Guid? contactId = null, Guid? companyContactId = null, string name = "Mari Maasikas") =>
        new(Id(), contactId ?? PersonP, ContactKind.Person, name, companyContactId ?? ContactK, "CFO", "mari@pohjapuit.ee", "+372 5000 0000");

    /// <summary>Opportunity O "Website rebuild" with K, 12 000.00, closing 15 Dec 2026 (spec R13).</summary>
    public static CreateOpportunity NewOpportunity(Guid? opportunityId = null, string? stage = null, decimal amount = 12_000.00m, string? currency = null, string? owner = null, Guid? contactId = null) =>
        new(Id(), opportunityId ?? OpportunityO, "Website rebuild", contactId ?? ContactK, amount, Dec15, currency, stage, owner);

    /// <summary>A line of <paramref name="quantity"/> × <paramref name="unitPrice"/>, SERVICES at STANDARD (24 %) unless given.</summary>
    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting", string taxCategory = EstonianTaxCategories.Standard, string productGroup = EstonianPostingGroups.Services) =>
        new(description, quantity, unitPrice, productGroup, taxCategory);

    /// <summary>The lines of spec R27 (and slice 1 V1): 3 × 100.00 "Consulting" and 1 × 50.00 "Travel" at 24 %.</summary>
    public static SalesLine[] R27Lines() => [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")];

    /// <summary>Quote Q (or another) to customer C dated 5 Nov, valid until 30 Nov, with the R27 lines unless given.</summary>
    public static CreateSalesQuote NewQuote(Guid? quoteId = null, SalesLine[]? lines = null, string? currency = null, Guid? customerId = null, Guid? contactId = null, Guid? opportunityId = null, string? reference = null) =>
        new(Id(), quoteId ?? QuoteQ, customerId ?? CustomerC, Nov5, Nov30, lines ?? R27Lines(), currency, contactId, opportunityId, reference);

    public static IssueSalesQuote Issue(Guid? quoteId = null) => new(Id(), quoteId ?? QuoteQ);

    public static AcceptSalesQuote Accept(DateOnly on, Guid? quoteId = null) => new(Id(), quoteId ?? QuoteQ, on);

    /// <summary>The invoice an accepted quote proposes: customer C (unless given), posting 5 Nov, no lines, <c>quoteId</c> Q.</summary>
    public static PostSalesInvoice InvoiceFromQuote(Guid? quoteId = null, Guid? customerId = null, DateOnly? postingDate = null, string? currency = null, SalesLine[]? lines = null, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId ?? CustomerC, postingDate ?? Nov5, lines ?? [], Currency: currency, QuoteId: quoteId ?? QuoteQ);

    /// <summary>A scenario with company EE and the pack applied, and customer C.</summary>
    public static Scenario WithCustomer() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack(), NewCustomer());

    /// <summary>Customer C plus company contact K and person P.</summary>
    public static Scenario WithContacts() => WithCustomer().GivenExecuted(NewCompanyContact(), NewPerson());

    /// <summary>Contacts K and P, and opportunity O in QUALIFY.</summary>
    public static Scenario WithOpportunity() => WithContacts().GivenExecuted(NewOpportunity());

    /// <summary>A kernel with company EE, the pack and customer C, then <paramref name="more"/> executed each as its own plan.</summary>
    public static InMemoryKernel NewKernel(params Command[] more) => NewKernel(null, more);

    /// <summary>A kernel with company EE, the pack and customer C on the given clock, then <paramref name="more"/>.</summary>
    public static InMemoryKernel NewKernel(TimeProvider? time, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), time);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), NewCustomer(), .. more]);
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

    /// <summary>Simulates, then executes a command and checks both agree and simulate wrote nothing (K3), like the scenario DSL.</summary>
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

    /// <summary>The state of a stream or record, or null.</summary>
    public static TState? State<TState>(InMemoryKernel kernel, StreamId stream)
        where TState : class => kernel.State<TState>(stream);

    /// <summary>The events of one stream in the kernel's log, oldest first.</summary>
    public static Event[] EventsOf(InMemoryKernel kernel, StreamId stream) =>
        [.. kernel.Log.Where(e => e.Stream == stream).OrderBy(e => e.Version).Select(e => e.Event)];

    /// <summary>Every saved version of a record, oldest first.</summary>
    public static StoredRecordVersion[] Versions(InMemoryKernel kernel, StreamId record) =>
        [.. kernel.RecordVersions.Where(v => v.Record == record).OrderBy(v => v.Version)];

    /// <summary>Canonical JSON, the comparison the scenario DSL uses (decimals normalized).</summary>
    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>Asserts two values are equal as canonical JSON (records holding lists compare by content).</summary>
    public static void JsonEqual(object? expected, object? actual) => Assert.Equal(Json(expected), Json(actual));

    /// <summary>A value as a JSON element, to read the fields of a read-surface row or view by their wire names.</summary>
    public static JsonElement Wire(object? value) => JsonElement.Parse(KernelJson.Serialize(value));

    /// <summary>The one committed entry with this document number.</summary>
    public static PostedEntry Entry(InMemoryKernel kernel, string documentNo) =>
        Assert.Single(kernel.Journal, e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal));

    /// <summary>Account and amount of every line of an entry, in order.</summary>
    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Snapshot(InMemoryKernel kernel) =>
        Json(new
        {
            log = kernel.Log.Count,
            journal = kernel.Journal.Count,
            records = kernel.RecordVersions.Count,
            numbers = kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray(),
        });

    private static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
}

/// <summary>A clock the test moves by hand, for commit times in history.</summary>
/// <param name="start">The first time.</param>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
