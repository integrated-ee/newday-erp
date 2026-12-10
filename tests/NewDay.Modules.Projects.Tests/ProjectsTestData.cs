using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Shared givens of docs/specs/slice-3/services.md: company EE (fiscal year 2026, created in its own context so the 2026
/// periods are open), the Estonian pack, customer C "Acme OÜ" (DOMESTIC, 14 days), calendar STANDARD (Mon–Fri, 8 h, EE
/// holidays), resources R1 "Mari Maasikas" (30.00/80.00) and R2 "Jaan Tamm" (25.50/65.00), project WEB-1 (time and
/// materials) and "the month" of entries E1, X1, E2, E3, E4. Every command runs as a person
/// (<see cref="TestContexts.Default"/>) unless a test says otherwise.
/// </summary>
public static class ProjectsTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");

    public const string CustomerName = "Acme OÜ";

    public static readonly Guid R1 = new("00000000-0000-4000-8000-0000000000a1");

    public static readonly Guid R2 = new("00000000-0000-4000-8000-0000000000a2");

    public const string R1Name = "Mari Maasikas";

    public const string R2Name = "Jaan Tamm";

    public const string Standard = "STANDARD";

    public const string Web1 = "WEB-1";

    public const string Fix1 = "FIX-1";

    public const string Ms1 = "MS-1";

    public const string Analysis = "ANALYSIS";

    public const string Dev = "DEV";

    public const string Pm = "PM";

    // The month's entries; ids ascending in recording order.
    public static readonly Guid E1 = new("00000000-0000-4000-8000-0000000e0001");

    public static readonly Guid X1 = new("00000000-0000-4000-8000-0000000e0002");

    public static readonly Guid E2 = new("00000000-0000-4000-8000-0000000e0003");

    public static readonly Guid E3 = new("00000000-0000-4000-8000-0000000e0004");

    public static readonly Guid E4 = new("00000000-0000-4000-8000-0000000e0005");

    /// <summary>WIP account and WIP revenue account the tests create (not in the pack: spec open question 10).</summary>
    public const string WipAccount = "1250";

    public const string WipRevenueAccount = "3050";

    public static readonly DateOnly Nov2 = new(2026, 11, 2);

    public static readonly DateOnly Nov3 = new(2026, 11, 3);

    public static readonly DateOnly Nov4 = new(2026, 11, 4);

    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    public static readonly DateOnly Nov12 = new(2026, 11, 12);

    public static readonly DateOnly Nov20 = new(2026, 11, 20);

    public static readonly DateOnly Nov30 = new(2026, 11, 30);

    public static readonly DateOnly Dec2 = new(2026, 12, 2);

    public static readonly DateOnly Dec15 = new(2026, 12, 15);

    public static readonly DateOnly Dec31 = new(2026, 12, 31);

    public const string Eur = "EUR";

    public static readonly DayOfWeek[] MondayToFriday = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    /// <summary>The modules of a service company in hook order: finance, sales, projects and the country packs.</summary>
    public static IModule[] AllModules() => [new FinanceModule(), new SalesModule(), new ProjectsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary><see cref="AllModules"/> plus documents, for receipts as attachments (J25).</summary>
    public static IModule[] WithDocuments() => [new FinanceModule(), new SalesModule(), new ProjectsModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static CreateCompany NewCompany(Guid? commandId = null) =>
        new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null) => new(commandId ?? Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid? customerId = null, string name = CustomerName) =>
        new(Id(), customerId ?? CustomerC, name, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>Calendar STANDARD: Monday–Friday, 8 h, Estonian holidays (J1).</summary>
    public static CreateCalendar NewCalendar(string code = Standard, string? holidaySet = EstonianHolidays.SetCode, Guid? commandId = null) =>
        new(commandId ?? Id(), code, "Standard week", MondayToFriday, 8m, holidaySet);

    public static CreateResource NewR1(Guid? commandId = null) => new(commandId ?? Id(), R1, R1Name, 30.00m, 80.00m, Standard, "mari@dev");

    public static CreateResource NewR2(Guid? commandId = null) => new(commandId ?? Id(), R2, R2Name, 25.50m, 65.00m, Standard);

    public static ProjectTask[] Web1Tasks() =>
    [
        new(Analysis, "Analysis"),
        new(Dev, "Development"),
        new(Pm, "Project management", Billable: false),
    ];

    public static ProjectBudgetLine[] Web1Budget() =>
    [
        new(Analysis, R1, "Analysis", 20m, 30.00m, 80.00m),
        new(Dev, R2, "Development", 80m, 25.50m, 65.00m),
    ];

    /// <summary>Project WEB-1: time and materials for C, SERVICES at STANDARD, tasks ANALYSIS, DEV, PM (not billable), the budget.</summary>
    public static CreateProject NewWeb1(
        IReadOnlyList<ProjectResourcePrice>? resourcePrices = null,
        IReadOnlyList<DimensionValueRef>? dimensions = null,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string code = Web1,
        Guid? commandId = null) =>
        new(
            commandId ?? Id(),
            code,
            "Acme web shop",
            CustomerC,
            BillingMethod.TimeAndMaterials,
            EstonianPostingGroups.Services,
            EstonianTaxCategories.Standard,
            Web1Tasks(),
            Web1Budget(),
            ResourcePrices: resourcePrices,
            Dimensions: dimensions,
            StartDate: startDate,
            EndDate: endDate);

    /// <summary>FIX-1: fixed price for C, F1 "November instalment" 5000.00 (30 Nov), F2 "December instalment" 5000.00 (31 Dec).</summary>
    public static CreateProject NewFix1() =>
        new(
            Id(),
            Fix1,
            "Acme support contract",
            CustomerC,
            BillingMethod.FixedPrice,
            EstonianPostingGroups.Services,
            EstonianTaxCategories.Standard,
            [new ProjectTask(Dev, "Development")],
            BillingPlan: [new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov30), new ProjectBillingPlanLine("F2", "December instalment", 5000.00m, Dec31)]);

    /// <summary>MS-1: milestones for C, M1 "Design approved" 4000.00 (planned 15 Nov), M2 "Go-live" 12400.00 (planned 15 Dec).</summary>
    public static CreateProject NewMs1() =>
        new(
            Id(),
            Ms1,
            "Acme intranet",
            CustomerC,
            BillingMethod.Milestones,
            EstonianPostingGroups.Services,
            EstonianTaxCategories.Standard,
            [new ProjectTask(Dev, "Development")],
            BillingPlan: [new ProjectBillingPlanLine("M1", "Design approved", 4000.00m, new DateOnly(2026, 11, 15)), new ProjectBillingPlanLine("M2", "Go-live", 12400.00m, Dec15)]);

    public static RecordProjectTime Time(Guid entryId, Guid resource, string task, DateOnly date, decimal hours, string description, string project = Web1, bool? billable = null, Guid? commandId = null) =>
        new(commandId ?? Id(), entryId, project, task, resource, date, hours, description, billable);

    public static RecordProjectTime RecordE1(Guid? commandId = null) => Time(E1, R1, Analysis, Nov2, 6.5m, "Requirements workshop", commandId: commandId);

    public static RecordProjectExpense RecordX1(Guid? commandId = null) => new(commandId ?? Id(), X1, Web1, Analysis, Nov2, "Taxi to client", 18.40m, ResourceId: R1);

    public static RecordProjectTime RecordE2(Guid? commandId = null) => Time(E2, R2, Dev, Nov3, 8m, "Checkout page", commandId: commandId);

    public static RecordProjectTime RecordE3(Guid? commandId = null) => Time(E3, R2, Dev, Nov4, 7.25m, "Checkout page", commandId: commandId);

    public static RecordProjectTime RecordE4(Guid? commandId = null) => Time(E4, R1, Pm, Nov5, 2m, "Weekly status", commandId: commandId);

    /// <summary>The month's five entries, recorded (submitted).</summary>
    public static Command[] RecordMonth() => [RecordE1(), RecordX1(), RecordE2(), RecordE3(), RecordE4()];

    public static ApproveProjectEntries Approve(params Guid[] entries) => new(Id(), entries);

    /// <summary>All five entries of the month approved.</summary>
    public static ApproveProjectEntries ApproveMonth() => Approve(E1, X1, E2, E3, E4);

    public static InvoiceProjectTimeAndExpenses InvoiceTm(DateOnly upTo, DateOnly posting, IReadOnlyList<Guid>? entries = null, string project = Web1, Guid? commandId = null) =>
        new(commandId ?? Id(), project, posting, upTo, entries);

    public static InvoiceProjectBillingPlan InvoicePlan(string project, DateOnly posting, params string[] lines) => new(Id(), project, posting, lines);

    public static CompleteProjectMilestone Complete(string line, DateOnly date, string project = Ms1) => new(Id(), project, line, date);

    public static PostProjectWip Wip(DateOnly asOf, string project = Web1, DateOnly? posting = null, Guid? commandId = null) => new(commandId ?? Id(), project, asOf, posting);

    /// <summary>Accounts 1250 and 3050 and the project posting setup naming them (J53).</summary>
    public static Command[] WipSetup() =>
    [
        new CreateAccount(Id(), WipAccount, "Viitlaekumised projektidelt", AccountCategory.Asset),
        new CreateAccount(Id(), WipRevenueAccount, "Projektide arveldamata tulu muutus", AccountCategory.Income),
        new SetProjectPostingSetup(Id(), WipAccount, WipRevenueAccount),
    ];

    public static PostSalesCreditMemo CreditMemo(string invoiceNo, DateOnly postingDate) => new(Id(), invoiceNo, postingDate);

    /// <summary>Company, pack and customer C.</summary>
    public static Command[] Setup() => [NewCompany(), ApplyPack(), NewCustomer()];

    /// <summary>Setup plus calendar STANDARD and resources R1 and R2.</summary>
    public static Command[] Resources() => [.. Setup(), NewCalendar(), NewR1(), NewR2()];

    public static Scenario WithPack() => Scenario.For(AllModules()).GivenExecuted(Setup());

    public static Scenario WithResources() => Scenario.For(AllModules()).GivenExecuted(Resources());

    public static Scenario WithWeb1() => WithResources().GivenExecuted(NewWeb1());

    /// <summary>WEB-1 with the month's entries recorded, none approved.</summary>
    public static Scenario WithMonthRecorded() => WithWeb1().GivenExecuted(RecordMonth());

    /// <summary>WEB-1 with the month's entries recorded and approved by a person.</summary>
    public static Scenario WithMonthApproved() => WithMonthRecorded().GivenExecuted(ApproveMonth());

    /// <summary>A kernel with <see cref="Resources"/> and then <paramref name="more"/>, each its own plan, as a person.</summary>
    public static InMemoryKernel NewKernel(params Command[] more) => NewKernel(AllModules(), more);

    public static InMemoryKernel NewKernel(IModule[] modules, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        Given(kernel, TestContexts.Default, [.. Resources(), .. more]);
        return kernel;
    }

    /// <summary>A kernel with the month approved on WEB-1 and then <paramref name="more"/>.</summary>
    public static InMemoryKernel MonthKernel(params Command[] more) => NewKernel([NewWeb1(), .. RecordMonth(), ApproveMonth(), .. more]);

    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(
                result.Committed && result.Succeeded,
                $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>A context of another kind of actor in the default tenant and company.</summary>
    public static CommandContext As(ActorKind kind) => TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null };

    public static ProjectPosition Position(InMemoryKernel kernel, string project = Web1) =>
        kernel.State<ProjectPosition>(ProjectStreams.Position(Company, project)) ?? throw new Xunit.Sdk.XunitException($"Project {project} has no position.");

    public static ProjectEntryState Entry(InMemoryKernel kernel, Guid entryId) =>
        kernel.State<ProjectEntryState>(ProjectStreams.Entry(Company, entryId)) ?? throw new Xunit.Sdk.XunitException($"Entry {entryId} does not exist.");

    public static ProjectLedgerState? ProjectLedger(InMemoryKernel kernel, string project = Web1) => kernel.State<ProjectLedgerState>(ProjectStreams.Ledger(Company, project));

    public static ProjectState? Project(InMemoryKernel kernel, string project = Web1) => kernel.State<ProjectState>(ProjectStreams.Project(Company, project));

    public static ResourceState? Resource(InMemoryKernel kernel, Guid resource) => kernel.State<ResourceState>(ProjectStreams.Resource(Company, resource));

    public static CalendarState? Calendar(InMemoryKernel kernel, string code = Standard) => kernel.State<CalendarState>(FinanceStreams.Calendar(Company, code));

    public static T[] Events<T>(ExecutionResult result) => [.. result.Events.Select(e => e.Event).OfType<T>()];

    /// <summary>The one sales invoice a plan posted.</summary>
    public static SalesInvoicePosted Invoice(ExecutionResult result) => Assert.Single(Events<SalesInvoicePosted>(result));

    public static TypedError Error(ExecutionResult result, string code) => Assert.Single(result.Errors, e => e.Code == code);

    public static TypedError Error(ScenarioResult result, string code) => Error(result.Executed, code);

    /// <summary>Fails unless the plan was refused with an error of this code on exactly this field.</summary>
    public static void AssertError(ExecutionResult result, string code, string? field)
    {
        Assert.False(result.Committed, $"Expected refusal {code}, but the plan committed.");
        Assert.True(
            result.Errors.Any(e => e.Code == code && e.Field == field),
            $"Expected {code} on '{field}', got {KernelJson.Canonical(result.Errors)}");
    }

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) => [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    /// <summary>A party's balance on an account over every committed entry (debit positive).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account, PartyRef party) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Party == party).Sum(l => l.Amount.Amount);

    /// <summary>An account's balance over every committed entry (debit positive).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>What a retry must not change.</summary>
    public static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Data = DataSnapshot(kernel),
        Audit = kernel.Audit.Count,
    });

    /// <summary>
    /// What a committed command that changes nothing must not change: events, entries, record versions and numbers.
    /// The kernel still writes the command's own audit record (one per committed command, kernel AuditPropertyTests).
    /// </summary>
    public static string DataSnapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Invoices = kernel.LastSequence(Company, SalesNumberSeries.Invoice),
        CreditMemos = kernel.LastSequence(Company, SalesNumberSeries.CreditMemo),
    });

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
