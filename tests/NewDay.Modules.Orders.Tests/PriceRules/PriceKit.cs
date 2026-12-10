using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>A kernel on G-PRICE with the spy of G-TOY-PRICE (its providers installed or not).</summary>
public sealed record PriceWorld(InMemoryKernel Kernel, PriceSpy Spy);

/// <summary>
/// The givens of docs/specs/price-rules.md on the orders kits: G-PRICE (the orders givens with C1 and C2; W/MAIN 15 at
/// 190.50 as OR12, W/SHOP empty; item K "KNOB" with K/MAIN 4 at 30.00; no binding record), G-TOY-PRICE
/// (<see cref="PriceToys"/>) and G-CO (company B with the same givens). Planning is not referenced by this project: the
/// scenarios with <c>planning.sourcing-price</c> and acceptance are in NewDay.Modules.Planning.Tests (PriceRules), which
/// links this kit and passes Manufacturing and Planning as <c>extra</c> modules.
/// </summary>
public static class PriceKit
{
    public const string SalesSlot = "sales.price";
    public const string PurchaseSlot = "purchase.price";
    public const string SourcingPrice = "planning.sourcing-price";

    public const string SalesPriceRequired = "sales.order-unit-price-required";
    public const string PurchasePriceRequired = "purchase.unit-price-required";
    public const string RuleResultInvalid = "kernel.rule-result-invalid";
    public const string RuleProviderFailed = "kernel.rule-provider-failed";
    public const string RuleProviderMissing = "kernel.rule-provider-missing";

    /// <summary>The rule of both <c>unit-price-required</c> refusals (Errors table).</summary>
    public const string PriceGivenRule = "order-unit-price-given";

    /// <summary>Item K of G-PRICE.</summary>
    public const string K = "KNOB";

    /// <summary>Person P (setup.admin) in company A (Demo OÜ): the orders kit's context.</summary>
    public static CommandContext Person => TestContexts.Default;

    /// <summary>Company A.</summary>
    public static CompanyId A => Company;

    /// <summary>Company B of G-CO.</summary>
    public static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>Person P in company B.</summary>
    public static CommandContext InB => Person with { Company = CompanyB };

    // ---- givens ----------------------------------------------------------------------------------------------------------

    /// <summary>OR12's stock: W/MAIN 10 × 12.50 into A-01 and 5 × 13.10 into A-02 (15, 190.50; average 12.700000).</summary>
    public static PostStockReceipt WStock() =>
        new(Id(), Nov(2), Main, [new StockReceiptLine(W, 10m, 12.50m, A01, OffsetAccount: OpeningBalances), new StockReceiptLine(W, 5m, 13.10m, A02, OffsetAccount: OpeningBalances)]);

    /// <summary>K/MAIN 4 at 30.00 (7.500000 each).</summary>
    public static PostStockReceipt KStock() =>
        new(Id(), Nov(2), Main, [new StockReceiptLine(K, 4m, 7.50m, A01, OffsetAccount: OpeningBalances)]);

    /// <summary>G-PRICE after the company: the sales givens (orders givens, C1, C2), K, and the stock.</summary>
    public static Command[] PriceGivens() => [.. SalesGivens(), Item(K, "Knob", "PCS"), WStock(), KStock()];

    /// <summary>The same givens for company B (its own company record first).</summary>
    public static Command[] PriceGivensInB() =>
        [new CreateCompany(Id(), CompanyB.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)), .. PriceGivens().Skip(1)];

    /// <summary>The orders test modules, then <paramref name="extra"/>, then G-TOY-PRICE when <paramref name="toys"/>.</summary>
    public static IModule[] PriceModules(PriceSpy spy, bool toys = true, IModule[]? extra = null) =>
        [.. TestModules(), .. extra ?? [], .. toys ? new IModule[] { new PriceToys(spy) } : []];

    /// <summary>G-PRICE (and G-TOY-PRICE unless <paramref name="toys"/> is false), then <paramref name="more"/>.</summary>
    public static PriceWorld World(bool toys = true, IModule[]? extra = null, TimeProvider? time = null, params Command[] more)
    {
        var spy = new PriceSpy();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(PriceModules(spy, toys, extra)), time);
        foreach (var command in PriceGivens().Concat(more))
        {
            Run(kernel, command);
        }

        spy.Reset();
        return new PriceWorld(kernel, spy);
    }

    /// <summary>G-PRICE with G-TOY-PRICE, then <paramref name="more"/>.</summary>
    public static PriceWorld Toys(params Command[] more) => World(true, null, null, more);

    /// <summary>G-PRICE without G-TOY-PRICE, then <paramref name="more"/>.</summary>
    public static PriceWorld Plain(params Command[] more) => World(false, null, null, more);

    /// <summary>G-CO: company B with the same givens (run as P in B).</summary>
    public static void AddCompanyB(PriceWorld w)
    {
        foreach (var command in PriceGivensInB())
        {
            Run(w.Kernel, command, InB);
        }

        w.Spy.Reset();
    }

    /// <summary>P binds <paramref name="slot"/> to <paramref name="provider"/>; must commit.</summary>
    public static ExecutionResult Bind(PriceWorld w, string slot, string provider, CommandContext? context = null)
    {
        var result = Run(w.Kernel, new SetRuleBinding(Id(), slot, provider), context ?? Person);
        w.Spy.Reset();
        return result;
    }

    /// <summary>Sets <c>toy-price/{company}:{item}</c>; must commit.</summary>
    public static void ToyPriceOf(PriceWorld w, string item, decimal price, string currency = "EUR", CommandContext? context = null)
    {
        Run(w.Kernel, new SetToyPrice(Id(), item, price, currency), context ?? Person);
        w.Spy.Reset();
    }

    /// <summary>PR10's given: <c>sales.price</c> bound to <c>toy.list-price</c>, and <c>toy-price/{A}:WIDGET</c> = 20.00 EUR (version 1).</summary>
    public static PriceWorld Pr10()
    {
        var w = Toys();
        Bind(w, SalesSlot, PriceToys.ListPrice);
        ToyPriceOf(w, W, 20.00m);
        return w;
    }

    // ---- commands ----------------------------------------------------------------------------------------------------------

    /// <summary>A sales order line (the price optional, the marker as sent).</summary>
    public static SalesOrderLineInput SLine(string item, decimal quantity, decimal? price = null, string? location = null, int? lineNo = null, string? priceRule = null, IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        PendingPrice.SoLine(item, quantity, price, location, dimensions, lineNo, priceRule: priceRule);

    /// <summary>A purchase order line (the price optional, the marker as sent).</summary>
    public static PurchaseOrderLineInput PLine(string item, decimal quantity, decimal? price = null, string? location = null, int? lineNo = null, string? priceRule = null) =>
        PendingPrice.PoLine(item, quantity, price, location, lineNo: lineNo, priceRule: priceRule);

    /// <summary>PR10's order: 12 Nov, C1, MAIN, the given lines.</summary>
    public static CreateSalesOrder SalesOrder(DateOnly date, params SalesOrderLineInput[] lines) => CreateSo(C1, date, Main, lines);

    /// <summary>A sales order in <paramref name="currency"/>.</summary>
    public static CreateSalesOrder SalesOrderIn(string currency, DateOnly date, params SalesOrderLineInput[] lines) => CreateSoIn(currency, C1, date, Main, lines);

    /// <summary>A purchase order: V1 at MAIN unless said otherwise.</summary>
    public static CreatePurchaseOrder PurchaseOrder(DateOnly date, Guid? vendor = null, string? currency = null, params PurchaseOrderLineInput[] lines) =>
        currency is null ? CreatePo(vendor ?? V1, date, Main, lines) : CreatePoIn(currency, vendor ?? V1, date, Main, lines);

    // ---- running: simulate first, then execute ---------------------------------------------------------------------------

    /// <summary>What a simulation must leave as it was: the log, the journal, the states, every series.</summary>
    public static string Footprint(InMemoryKernel kernel) =>
        Json(new { log = kernel.Log.Count, journal = kernel.Journal.Count, states = kernel.Streams().Count, series = kernel.NumberSeries() });

    /// <summary>What simulate and execute agree on: each step's decided command, events, numbers and errors.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
    }));

    /// <summary>
    /// Simulates (which must write nothing), resets the spy, executes; both must agree. The spy then holds the calls of the
    /// execute run only, so a count is "one run of the decision" (G-TOY-PRICE).
    /// </summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) Both(PriceWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        w.Spy.Reset();
        var simulated = w.Kernel.Simulate(context ?? Person, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(w.Kernel));
        w.Spy.Reset();
        var executed = w.Kernel.Execute(context ?? Person, CommandPlan.Of(command));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; must commit.</summary>
    public static ExecutionResult Commit(PriceWorld w, Command command, CommandContext? context = null)
    {
        var (_, executed) = Both(w, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; must be refused, write nothing and draw no number.</summary>
    public static ExecutionResult Refused(PriceWorld w, Command command, CommandContext? context = null)
    {
        var before = Footprint(w.Kernel);
        var (_, executed) = Both(w, command, context);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.Equal(before, Footprint(w.Kernel));
        return executed;
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------

    public static SalesOrderLine[] SalesLines(ExecutionResult result) =>
        result.Events.Select(e => e.Event).Select(e => e switch
        {
            SalesOrderCreated c => c.Lines,
            SalesOrderChanged c => c.Lines,
            _ => null,
        }).OfType<IReadOnlyList<SalesOrderLine>>().Single().ToArray();

    public static PurchaseOrderLine[] PurchaseLines(ExecutionResult result) =>
        result.Events.Select(e => e.Event).Select(e => e switch
        {
            PurchaseOrderCreated c => c.Lines,
            PurchaseOrderChanged c => c.Lines,
            _ => null,
        }).OfType<IReadOnlyList<PurchaseOrderLine>>().Single().ToArray();

    /// <summary>A sales line as "lineNo item quantity×price=amount rule" (numbers as written by <see cref="N"/>).</summary>
    public static string Text(SalesOrderLine l) => $"{l.LineNo} {l.ItemNo} {N(l.Quantity)}x{N(l.UnitPrice)}={N(l.Amount)} {PendingPrice.PriceRuleOf(l) ?? "-"}";

    /// <summary>A purchase line as "lineNo item quantity×price=amount rule".</summary>
    public static string Text(PurchaseOrderLine l) => $"{l.LineNo} {l.ItemNo} {N(l.Quantity)}x{N(l.UnitPrice)}={N(l.Amount)} {PendingPrice.PriceRuleOf(l) ?? "-"}";

    /// <summary>A number without trailing zeros (20.000000 and 20.00 both "20").</summary>
    public static string N(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The one step's read set, as <c>category/key@version</c> (and <c>stream=value</c> for value reads).</summary>
    public static string[] Reads(ExecutionResult result, int step = 0) => [.. result.Steps[step].Reads.Select(r => r.ToString()!)];

    /// <summary>The streams of a step's read set, versions and values left out.</summary>
    public static string[] ReadStreams(ExecutionResult result, int step = 0) => [.. result.Steps[step].Reads.Select(r => r.Stream.ToString()).Distinct(StringComparer.Ordinal)];

    public static string BindingOf(CompanyId company, string slot) => RuleBindings.RecordOf(company, slot).ToString();

    /// <summary>The audit record of a committed command.</summary>
    public static AuditRecord AuditOf(InMemoryKernel kernel, Guid commandId) => Assert.Single(kernel.Audit, a => a.CommandId == commandId);

    /// <summary>The error with <paramref name="code"/>; fails with every error when there is none.</summary>
    public static TypedError ErrorOf(ExecutionResult result, string code, string? field)
    {
        var error = result.Errors.FirstOrDefault(e => e.Code == code && e.Field == field);
        Assert.True(error is not null, $"Expected {code} on {field ?? "(no field)"}, got {Json(result.Errors)}");
        return error;
    }

    /// <summary>The arg, or null.</summary>
    public static string? ArgOf(TypedError error, string name) => error.Args?.GetValueOrDefault(name);

    /// <summary>A <c>kernel.rule-*</c> refusal: the code, the slot, the provider and field null (rule-bindings §5).</summary>
    public static TypedError AssertRuleRefusal(ExecutionResult result, string code, string slot, string provider)
    {
        var error = ErrorOf(result, code, null);
        Assert.Equal((slot, provider), (ArgOf(error, "slot"), ArgOf(error, "provider")));
        return error;
    }

    /// <summary>A <c>unit-price-required</c> refusal on line <paramref name="index"/>; checks the args and the rule arg (absent when <paramref name="rule"/> is null).</summary>
    public static TypedError AssertPriceRequired(ExecutionResult result, string code, int index, string item, string? location, string? rule)
    {
        var error = ErrorOf(result, code, $"lines[{index}].unitPrice");
        if (code == SalesPriceRequired)
        {
            // The new code's rule (Errors table). The purchase refusal keeps today's rule byte for byte (decision 8).
            Assert.Equal(PriceGivenRule, error.Rule);
        }

        Assert.Equal(item, ArgOf(error, "item"));
        if (location is not null)
        {
            Assert.Equal(location, ArgOf(error, "location"));
        }

        Assert.Equal(rule, ArgOf(error, "rule"));
        if (rule is not null)
        {
            Assert.Contains(rule, error.Message, StringComparison.Ordinal);
        }

        return error;
    }
}
