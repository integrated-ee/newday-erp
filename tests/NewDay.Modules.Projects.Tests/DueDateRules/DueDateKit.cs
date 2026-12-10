using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Contracts;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>A kernel with G-DUE (and G-TOY-DUE and toy.law when installed) and the spy of the toy providers.</summary>
public sealed record DueWorld(InMemoryKernel Kernel, DueDateSpy Spy);

/// <summary>
/// The givens of docs/specs/reservation-due-date-numbering-rules.md for <c>finance.due-date</c>: G-DUE (slice-1's company
/// with the Estonian pack and customer C, payment terms 14; slice-2/purchases' vendor V, payment terms 14; no binding
/// record), G-TOY-DUE, toy.law and G-CO. The services givens (calendar, resources, WEB-1 and the month's entries) are
/// there too, for project billing (RDN57, RDN59), and the Contracts module for contract billing.
/// <para>
/// These tests live in the Projects test project because it is the one that references Sales, Purchasing, Projects and
/// Contracts together (through NewDay.Server).
/// </para>
/// </summary>
public static class DueDateKit
{
    public const string Slot = PendingDueDate.SlotName;

    /// <summary>Company B of G-CO.</summary>
    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    public const string ContractCode = "CT-DUE";

    public static readonly DateOnly Nov17 = new(2026, 11, 17);

    public static readonly DateOnly Nov19 = new(2026, 11, 19);

    public static readonly DateOnly Nov25 = new(2026, 11, 25);

    public static readonly DateOnly Nov28 = new(2026, 11, 28);

    public static readonly DateOnly Dec1 = new(2026, 12, 1);

    public static readonly DateOnly Jan4 = new(2027, 1, 4);

    public static readonly DateOnly Feb3 = new(2027, 2, 3);

    public static readonly DateOnly Feb28 = new(2027, 2, 28);

    /// <summary>The texts of the slot's checks (Model §2, Checks).</summary>
    public static readonly IReadOnlyDictionary<int, string> CheckText = new Dictionary<int, string>
    {
        [1] = "The due date must not be before the document date.",
        [2] = "The due date must be at most 999 days after the document date.",
    };

    /// <summary>Person P in company A.</summary>
    public static CommandContext P => TestContexts.Default;

    /// <summary>Person P in company B.</summary>
    public static CommandContext InB => TestContexts.Default with { Company = CompanyB };

    public static PartyRef C => SalesStreams.Party(CustomerC);

    public static PartyRef V => PurchaseStreams.Party(VendorV);

    // ---- worlds -----------------------------------------------------------------------------------------------------------

    public static IModule[] ShippedModules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new ProjectsModule(), new ContractsModule(),
        new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    public static IModule[] ModulesWith(DueDateSpy? spy, bool law = false) =>
    [
        .. ShippedModules(),
        .. spy is null ? [] : new IModule[] { new DueDateToys(spy) },
        .. law && spy is not null ? new IModule[] { new LawToys(spy) } : [],
    ];

    /// <summary>Vendor V: DOMESTIC, 14 days.</summary>
    public static CreateVendor NewVendorV() =>
        new(Id(), VendorV, "Paberimaailm OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 2, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>The month-ly contract of C, from 1 Nov, billed in advance: Support 1 × 100.00.</summary>
    public static CreateContract NewContract() =>
        new(Id(), ContractCode, CustomerC, "Support", new DateOnly(2026, 11, 1), BillingInterval.Monthly, BillingTiming.InAdvance,
            [new ContractLine("Support", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]);

    /// <summary>G-DUE in <paramref name="company"/>: the company, the pack and customer C (and vendor V in A).</summary>
    public static Command[] GDue(CompanyId company) =>
    [
        NewCompany() with { CompanyId = company.Value }, ApplyPack(), NewCustomer(), NewVendorV(),
    ];

    /// <summary>
    /// G-DUE in company A (and B when <paramref name="withB"/>), with G-TOY-DUE unless <paramref name="toys"/> is false and
    /// toy.law when <paramref name="law"/>; then <paramref name="more"/> as P in A. The spy is reset.
    /// </summary>
    public static DueWorld World(bool toys = true, bool law = false, bool withB = false, params Command[] more)
    {
        var spy = new DueDateSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ModulesWith(toys || law ? spy : null, law)));
        Given(kernel, P, GDue(Company));
        if (withB)
        {
            Given(kernel, InB, GDue(CompanyB));
        }

        Given(kernel, P, more);
        spy.Reset();
        return new DueWorld(kernel, spy);
    }

    /// <summary>G-DUE with the services givens (calendar, resources, WEB-1, the month recorded and approved) and contract CT-DUE.</summary>
    public static DueWorld Billing(bool toys = true) =>
        World(toys, more: [NewCalendar(), NewR1(), NewR2(), NewWeb1(), .. RecordMonth(), ApproveMonth(), NewContract()]);

    /// <summary>The same world over another catalog: a restart with the toy modules uninstalled.</summary>
    public static DueWorld WithoutToys(DueWorld w) => new(w.Kernel.Replay(ModuleCatalog.Build(ShippedModules())), new DueDateSpy());

    /// <summary>P binds the slot to <paramref name="provider"/>; must commit.</summary>
    public static ExecutionResult Bind(DueWorld w, string provider, CommandContext? context = null)
    {
        var result = Run(w.Kernel, new SetRuleBinding(Id(), Slot, provider), context ?? P);
        w.Spy.Reset();
        return result;
    }

    /// <summary>Saves <c>toy-due-day/{company}:{party.kind}:{party.id}</c>; must commit.</summary>
    public static void SetDueDay(DueWorld w, PartyRef party, int day, CommandContext? context = null)
    {
        Run(w.Kernel, new SetToyDueDay(Id(), party.Kind, party.Id, day), context ?? P);
        w.Spy.Reset();
    }

    /// <summary>RDN50's givens: bound to toy.month-end.</summary>
    public static DueWorld Rdn50(bool withB = false)
    {
        var w = World(withB: withB);
        Bind(w, DueDateToys.MonthEnd);
        return w;
    }

    // ---- commands ---------------------------------------------------------------------------------------------------------

    /// <summary>V1: <c>sales.post-invoice</c> for C posting 5 Nov, 3 × 100.00 and 1 × 50.00 at STANDARD, no due date unless given.</summary>
    public static PostSalesInvoice V1(DateOnly? dueDate = null) =>
        new(Id(), CustomerC, Nov5,
            [
                new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard),
                new SalesLine("Travel", 1m, 50.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard),
            ],
            DueDate: dueDate);

    /// <summary>P21: <c>purchase.post-invoice</c> for V, A-1001 dated 3 Nov, posting 5 Nov, no due date unless given.</summary>
    public static PostPurchaseInvoice P21(DateOnly? dueDate = null, string vendorInvoiceNo = "A-1001") =>
        new(Id(), VendorV, vendorInvoiceNo, Nov3, Nov5,
            [
                new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
                new PurchaseLine("Courier", 1m, 40.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
            ],
            DueDate: dueDate);

    // ---- running ----------------------------------------------------------------------------------------------------------

    /// <summary>What simulate and execute must agree on: each step's command, events, numbers, errors and read set.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
        reads = s.Reads.Select(r => r.ToString()).Order(StringComparer.Ordinal),
    }));

    /// <summary>What a refusal or a simulation must leave as it was: the log, the journal, every stream and the SI and PI counters.</summary>
    public static string Footprint(InMemoryKernel kernel) => Json(new
    {
        log = kernel.Log.Count,
        journal = kernel.Journal.Count,
        streams = kernel.Streams().Count,
        series = new[] { "SI", "PI", "SC", "PC" }.Select(s => kernel.LastSequence(Company, s)).ToArray(),
    });

    /// <summary>Simulates (which must write nothing), resets the spy, executes; both must agree, read sets included.</summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Both(DueWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var simulated = w.Kernel.Simulate(context ?? P, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(w.Kernel));
        w.Spy.Reset();
        var executed = w.Kernel.Execute(context ?? P, CommandPlan.Of(command));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; must commit. The spy holds the execute run's calls.</summary>
    public static ExecutionResult Commit(DueWorld w, Command command, CommandContext? context = null)
    {
        var (_, executed) = Both(w, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; must be refused, write nothing and draw no number.</summary>
    public static ExecutionResult Refuse(DueWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var (_, executed) = Both(w, command, context);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.DoesNotContain(executed.Numbers, n => n.Series is "SI" or "PI");
        Assert.Equal(before, Footprint(w.Kernel));
        return executed;
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------

    public static SalesInvoicePosted SalesPosted(ExecutionResult result) => Assert.Single(Events<SalesInvoicePosted>(result));

    public static PurchaseInvoicePosted PurchasePosted(ExecutionResult result) => Assert.Single(Events<PurchaseInvoicePosted>(result));

    /// <summary>The read set of every step, as <c>category/key@version</c>.</summary>
    public static string[] Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.ToString()!)];

    public static string BindingOf(CompanyId company) => RuleBindings.RecordOf(company, Slot).ToString();

    public static bool ReadsBinding(ExecutionResult result, CompanyId company) =>
        result.Steps.SelectMany(s => s.Reads).Any(r => r.Stream == RuleBindings.RecordOf(company, Slot));

    public static string? ArgOf(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    /// <summary>A kernel rule refusal naming the slot and the provider, suggesting <c>rule-binding.set</c>.</summary>
    public static TypedError RuleRefusal(ExecutionResult result, string code, string provider)
    {
        var error = result.Errors.FirstOrDefault(e => e.Code == code);
        Assert.True(error is not null, $"Expected {code}, got {Json(result.Errors)}");
        Assert.Equal(Slot, ArgOf(error!, "slot"));
        Assert.Equal(provider, ArgOf(error!, "provider"));
        Assert.Equal("rule-binding.set", error!.Suggestion?.Command);
        return error;
    }
}
