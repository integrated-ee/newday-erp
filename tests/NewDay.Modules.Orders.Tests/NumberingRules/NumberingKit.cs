using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>A kernel on G-NUM (with G-TOY-NUM when installed) and the spy of the toy providers.</summary>
public sealed record NumWorld(InMemoryKernel Kernel, NumberingSpy Spy);

/// <summary>
/// The givens of docs/specs/reservation-due-date-numbering-rules.md for <c>numbering.series</c>: G-NUM (the orders givens:
/// Demo OÜ, the Estonian pack, locations MAIN and SHOP, customers C1 and C2; <c>number-series.prefixes/{A}</c> indexed, the
/// pack's series as <c>Base</c>; no binding record), G-TOY-NUM (<see cref="NumberingToys"/>) and G-CO (company B with the
/// same givens). The in-memory kernel has no host, so the kit does what the host does (Model §3, "Building it once"): it
/// runs <c>number-series.index-prefixes</c> as the system right after <c>company.create</c>, passing the codes of the
/// company's definition streams.
/// </summary>
public static class NumberingKit
{
    public const string Slot = PendingNumbering.SlotName;

    /// <summary>Company B of G-CO.</summary>
    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>Person P (setup.admin) in company A.</summary>
    public static CommandContext Person => TestContexts.Default;

    /// <summary>Person P in company B.</summary>
    public static CommandContext InB => Person with { Company = CompanyB };

    /// <summary>The host: the system actor in <paramref name="company"/>.</summary>
    public static CommandContext HostContext(CompanyId company) =>
        TestContexts.Default with { Company = company, Actor = new Actor("kernel.host", ActorKind.System) };

    // ---- worlds -----------------------------------------------------------------------------------------------------------

    public static IModule[] ModulesWith(NumberingSpy? spy) =>
        [.. TestModules(), .. spy is null ? [] : new IModule[] { new NumberingToys(spy) }];

    /// <summary>The codes of <paramref name="company"/>'s definition streams (what the host passes to the index).</summary>
    public static string[] DefinitionCodes(InMemoryKernel kernel, CompanyId company) =>
    [
        .. kernel.Streams().Keys
            .Where(s => s.Category == NumberSeries.DefinitionCategory)
            .Select(NumberSeries.ParseDefinition)
            .Where(d => d.Company == company)
            .Select(d => d.Code)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>The host indexes <paramref name="company"/>: <c>number-series.index-prefixes</c> as the system; must commit.</summary>
    public static ExecutionResult Index(InMemoryKernel kernel, CompanyId company) =>
        Run(kernel, PendingNumbering.IndexPrefixes(Id(), DefinitionCodes(kernel, company)), HostContext(company));

    /// <summary>G-NUM's commands in <paramref name="company"/>, run as <paramref name="context"/>; the index right after the company.</summary>
    public static void GivenNum(InMemoryKernel kernel, CompanyId company, CommandContext context, bool indexed = true)
    {
        var givens = SalesGivens();
        var create = (CreateCompany)givens[0];
        Run(kernel, create with { CompanyId = company.Value }, context);
        if (indexed)
        {
            Index(kernel, company);
        }

        foreach (var command in givens.Skip(1))
        {
            Run(kernel, command, context);
        }
    }

    /// <summary>G-NUM in A (and B when <paramref name="withB"/>), G-TOY-NUM unless <paramref name="toys"/> is false, then <paramref name="more"/> as Person.</summary>
    public static NumWorld World(bool toys = true, bool withB = false, bool indexed = true, params Command[] more)
    {
        var spy = new NumberingSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ModulesWith(toys ? spy : null)));
        GivenNum(kernel, Company, Person, indexed);
        if (withB)
        {
            GivenNum(kernel, CompanyB, InB, indexed);
        }

        foreach (var command in more)
        {
            Run(kernel, command, Person);
        }

        spy.Reset();
        return new NumWorld(kernel, spy);
    }

    /// <summary>The same world over the shipped modules only: a restart with the toy module uninstalled.</summary>
    public static NumWorld WithoutToys(NumWorld w) => new(w.Kernel.Replay(ModuleCatalog.Build(TestModules())), new NumberingSpy());

    /// <summary>Person binds <c>numbering.series</c> to <paramref name="provider"/>; must commit.</summary>
    public static ExecutionResult Bind(NumWorld w, string provider, CommandContext? context = null)
    {
        var result = Run(w.Kernel, new SetRuleBinding(Id(), Slot, provider), context ?? Person);
        w.Spy.Reset();
        return result;
    }

    /// <summary>Saves <c>toy-series/{company}:{location}</c>; must commit.</summary>
    public static void SetSeries(NumWorld w, string location, string series, CommandContext? context = null)
    {
        Run(w.Kernel, new SetToySeries(Id(), location, series), context ?? Person);
        w.Spy.Reset();
    }

    /// <summary><c>number-series.define</c>.</summary>
    public static DefineNumberSeries Define(string code, string prefix, int width = 0) => new(Id(), code, prefix, width);

    /// <summary>RDN70: G-NUM, G-TOY-NUM, <c>SI.2026</c> defined with prefix <c>SI-2026-</c>.</summary>
    public static NumWorld Rdn70() => World(more: Define("SI.2026", "SI-2026-"));

    /// <summary>RDN81's givens: RDN70, bound to <c>toy.yearly</c>.</summary>
    public static NumWorld Rdn81(bool withB = false)
    {
        var w = World(withB: withB, more: Define("SI.2026", "SI-2026-"));
        Bind(w, NumberingToys.Yearly);
        return w;
    }

    /// <summary>RDN84's givens: <c>SO.SHOP</c> (prefix <c>SO-SHOP-</c>), <c>toy-series/{A}:SHOP</c> = SO.SHOP (version 1), bound to <c>toy.by-location</c>.</summary>
    public static NumWorld Rdn84()
    {
        var w = World(more: Define("SO.SHOP", "SO-SHOP-"));
        SetSeries(w, Shop, "SO.SHOP");
        Bind(w, NumberingToys.ByLocation);
        return w;
    }

    // ---- commands ---------------------------------------------------------------------------------------------------------

    /// <summary>V1: <c>sales.post-invoice</c> for C1, posting 5 Nov 2026, one plain line.</summary>
    public static PostSalesInvoice V1Invoice(DateOnly? posting = null, string? issuedNo = null, DateOnly? documentDate = null) =>
        SalesInvoice(C1, posting ?? Nov(5), PlainLine("Service", 1m, 100.00m)) with { IssuedNo = issuedNo, DocumentDate = documentDate };

    /// <summary>V4: <c>sales.post-credit-memo</c> for <paramref name="invoiceNo"/> in full, 6 Nov.</summary>
    public static PostSalesCreditMemo V4(string invoiceNo) => SalesCreditMemo(invoiceNo, Nov(6));

    /// <summary><c>sales.create-order</c> for C1 at <paramref name="location"/>, 3 Nov, one line of W.</summary>
    public static Command OrderAt(string location, DateOnly? date = null) => CreateSo(C1, date ?? Nov(3), location, SoLine(W, 1m, 20.00m));

    /// <summary><c>customer.create</c> (no date).</summary>
    public static CreateCustomer NewCustomerC3() => NewCustomer(Guid.NewGuid(), "Kolmas OÜ", "10000003");

    // ---- running ----------------------------------------------------------------------------------------------------------

    /// <summary>What simulate and execute must agree on: each step's command, events, numbers (series and value), errors and read set.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Series + "|" + n.Sequence + "|" + n.Value),
        errors = s.Errors,
        reads = s.Reads.Select(r => r.ToString()).Order(StringComparer.Ordinal),
    }));

    /// <summary>What a refusal or a simulation must leave as it was: the log, the journal, every stream, every record version and every counter.</summary>
    public static string Footprint(InMemoryKernel kernel) => Json(new
    {
        log = kernel.Log.Count,
        journal = kernel.Journal.Count,
        streams = kernel.Streams().Count,
        records = kernel.RecordVersions.Count,
        counters = kernel.NumberSeries().OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Key + "=" + c.Value),
    });

    /// <summary>Simulates (which must write nothing), resets the spy, executes; both must agree, read sets and numbers included.</summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Both(NumWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var simulated = w.Kernel.Simulate(context ?? Person, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(w.Kernel));
        w.Spy.Reset();
        var executed = w.Kernel.Execute(context ?? Person, CommandPlan.Of(command));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; must commit.</summary>
    public static ExecutionResult Commit(NumWorld w, Command command, CommandContext? context = null)
    {
        var (_, executed) = Both(w, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; must be refused, write nothing and draw no number.</summary>
    public static ExecutionResult Refuse(NumWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var (_, executed) = Both(w, command, context);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.Empty(executed.Numbers);
        Assert.Equal(before, Footprint(w.Kernel));
        return executed;
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------

    /// <summary>The prefixes record of <paramref name="company"/>, or null when it does not exist.</summary>
    public static NumberSeriesPrefixesState? Prefixes(NumWorld w, CompanyId? company = null) => Prefixes(w.Kernel, company);

    public static NumberSeriesPrefixesState? Prefixes(InMemoryKernel kernel, CompanyId? company = null) =>
        kernel.State<NumberSeriesPrefixesState>(PendingNumbering.PrefixesOf(company ?? Company));

    /// <summary>The record's series as <c>code|prefix|kind</c>, in record order.</summary>
    public static string[] Entries(NumberSeriesPrefixesState? state) =>
        state is null ? [] : [.. state.Series.Select(s => s.Code + "|" + s.Prefix + "|" + s.Kind)];

    /// <summary>The one number a command drew.</summary>
    public static DrawnNumber Drawn(ExecutionResult result) => Assert.Single(result.Numbers);

    /// <summary>The read set of every step, as <c>category/key@version</c>.</summary>
    public static string[] Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.ToString()!)];

    public static string BindingOf(CompanyId company) => RuleBindings.RecordOf(company, Slot).ToString();

    public static bool ReadsBinding(ExecutionResult result, CompanyId company) =>
        result.Steps.SelectMany(s => s.Reads).Any(r => r.Stream == RuleBindings.RecordOf(company, Slot));

    public static bool ReadsPrefixes(ExecutionResult result, CompanyId company) =>
        result.Steps.SelectMany(s => s.Reads).Any(r => r.Stream == PendingNumbering.PrefixesOf(company));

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

    /// <summary>A <c>number-series.define</c> refusal: the code, the field, the rule.</summary>
    public static TypedError DefineRefusal(ExecutionResult result, string code, string field, string? rule = null)
    {
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
        if (rule is not null)
        {
            Assert.Equal(rule, error.Rule);
        }

        return error;
    }
}
