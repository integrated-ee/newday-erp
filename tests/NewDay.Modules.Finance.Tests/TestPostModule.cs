using NewDay.Kernel;

namespace NewDay.Modules.Finance.Tests;

// A stand-in for a posting module (sales, purchase): its handlers call the finance helpers that need
// a read context (DimensionSets.Resolve, PostingSetup, TaxEngine) exactly the way a real posting
// handler will, and turn their answers into events, journal entries or a refusal.
// Accounts used by its journal entries: 1200 receivables, 2100 payables, 3000 revenue, 4000 expense.

/// <summary>Resolves the dimension values of one document line (field <c>lines[0].dimensions</c>).</summary>
[ContractName("testpost.resolve-dimensions")]
public sealed record ResolveDimensions(Guid CommandId, IReadOnlyList<DimensionValueRef> Values) : Command(CommandId);

/// <summary>Looks up a customer group's receivables account (field <c>customerGroup</c>).</summary>
[ContractName("testpost.lookup-receivables")]
public sealed record LookupReceivables(Guid CommandId, string CustomerGroup) : Command(CommandId);

/// <summary>Looks up the sales account of a business and product group (field <c>lines[0].productGroup</c>).</summary>
[ContractName("testpost.lookup-sales")]
public sealed record LookupSales(Guid CommandId, string BusinessGroup, string ProductGroup) : Command(CommandId);

/// <summary>Looks up the purchase account of a business and product group (field <c>lines[0].productGroup</c>).</summary>
[ContractName("testpost.lookup-purchase")]
public sealed record LookupPurchase(Guid CommandId, string BusinessGroup, string ProductGroup) : Command(CommandId);

/// <summary>Calculates the tax of each line (field <c>lines[i].taxCategory</c>) and posts net plus tax lines.</summary>
[ContractName("testpost.calculate-tax")]
public sealed record CalculateTax(Guid CommandId, TaxDirection Direction, IReadOnlyList<TestTaxLine> Lines) : Command(CommandId);

/// <summary>One line of <see cref="CalculateTax"/>; a credit memo line passes the original invoice's tax date as <paramref name="RateDate"/>.</summary>
public sealed record TestTaxLine(string Category, decimal Base, TaxPointFacts Facts, DateOnly? RateDate = null);

[ContractName("testpost.dimensions-resolved")]
public sealed record DimensionsResolved(Dimensions Dimensions, bool Registered) : Event;

[ContractName("testpost.account-looked-up")]
public sealed record AccountLookedUp(string Account) : Event;

[ContractName("testpost.tax-calculated")]
public sealed record TaxCalculated(int Line, TaxCalculation Calculation) : Event;

public sealed record TestDocState(int Events);

public sealed class TestPostModule : IModule
{
    public const string DocCategory = "testpost.doc";

    /// <summary>The JSON path the module passes for line dimensions.</summary>
    public const string DimensionsField = "lines[0].dimensions";

    /// <summary>The JSON path the module passes for a customer group lookup.</summary>
    public const string CustomerGroupField = "customerGroup";

    /// <summary>The JSON path the module passes for a sales or purchase account lookup.</summary>
    public const string ProductGroupField = "lines[0].productGroup";

    public string Name => "testpost";

    public static StreamId Doc(Guid commandId) => StreamId.For(DocCategory, commandId);

    public static string TaxField(int line) => FormattableString.Invariant($"lines[{line}].taxCategory");

    public void Register(IModuleBuilder builder) => builder
        .Event<DimensionsResolved>()
        .Event<AccountLookedUp>()
        .Event<TaxCalculated>()
        .Projection<TestDocState>(DocCategory, (state, _) => new TestDocState((state?.Events ?? 0) + 1))
        .Handle<ResolveDimensions>(Resolve)
        .Handle<LookupReceivables>((c, reads) =>
            Found(c.CommandId, PostingSetup.ReceivablesAccount(reads.Context.Company, c.CustomerGroup, CustomerGroupField, reads)))
        .Handle<LookupSales>((c, reads) =>
            Found(c.CommandId, PostingSetup.SalesAccount(reads.Context.Company, c.BusinessGroup, c.ProductGroup, ProductGroupField, reads)))
        .Handle<LookupPurchase>((c, reads) =>
            Found(c.CommandId, PostingSetup.PurchaseAccount(reads.Context.Company, c.BusinessGroup, c.ProductGroup, ProductGroupField, reads)))
        .Handle<CalculateTax>(Calculate);

    private static Decision Resolve(ResolveDimensions c, IReadContext reads)
    {
        var resolution = DimensionSets.Resolve(reads.Context.Company, c.Values, DimensionsField, reads);
        if (!resolution.Succeeded)
        {
            return Decision.Refuse(resolution.Errors);
        }

        var decision = Decision.Emit(Doc(c.CommandId), new DimensionsResolved(resolution.Dimensions!, resolution.Registration is not null));
        return resolution.Registration is { } registration ? decision.AndEmit(registration.Stream, registration.Event) : decision;
    }

    private static Decision Found(Guid commandId, AccountLookup lookup) =>
        lookup.Error is { } error
            ? Decision.Refuse(error)
            : Decision.Emit(Doc(commandId), new AccountLookedUp(lookup.Account!));

    private static Decision Calculate(CalculateTax c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var results = c.Lines
            .Select((line, i) => TaxEngine.Calculate(
                new TaxLineRequest(company, line.Category, c.Direction, line.Base, TestData.Eur, line.Facts, TaxField(i), line.RateDate),
                reads))
            .ToArray();
        var errors = results.SelectMany(r => r.Errors).ToArray();
        if (errors.Length > 0)
        {
            return Decision.Refuse(errors);
        }

        var sales = c.Direction == TaxDirection.Sales;
        var decision = Decision.None;
        var entry = new JournalEntryBuilder(c.Lines[0].Facts.DocumentDate, TestData.Eur);
        for (var i = 0; i < results.Length; i++)
        {
            var calculation = results[i].Calculation!;
            decision = decision.AndEmit(Doc(c.CommandId), new TaxCalculated(i, calculation));
            var net = sales ? -c.Lines[i].Base : c.Lines[i].Base;
            entry.Line(new JournalLine(sales ? "3000" : "4000", new Money(net, TestData.Eur), Dimensions.None));
            foreach (var posting in calculation.Postings)
            {
                entry.Line(new JournalLine(posting.Account, new Money(posting.Amount, TestData.Eur), Dimensions.None));
            }
        }

        return decision.AndPost(entry.BalanceTo(sales ? "1200" : "2100").Build());
    }
}

/// <summary>A localization-style module that moves the tax date of category STD to the first day of the next month.</summary>
public sealed class NextMonthTaxPointModule : IModule
{
    public string Name => "testtax.next-month";

    public void Register(IModuleBuilder builder) => builder.Provide(TaxSlots.TaxPoint, new FirstOfNextMonth());

    private sealed class FirstOfNextMonth : IChainedProvider<TaxPointRequest, DateOnly>
    {
        public DateOnly Provide(TaxPointRequest request, DateOnly previous, IReadContext reads) =>
            request.Category == "STD" ? new DateOnly(previous.Year, previous.Month, 1).AddMonths(1) : previous;
    }
}

/// <summary>A localization-style module that replaces the report code of category STD.</summary>
public sealed class ReportCodeModule : IModule
{
    public const string Code = "SLOT-CODE";

    public string Name => "testtax.report-code";

    public void Register(IModuleBuilder builder) => builder.Provide(TaxSlots.Rate, new ReplaceCode());

    private sealed class ReplaceCode : IChainedProvider<TaxRateRequest, TaxRateAnswer>
    {
        public TaxRateAnswer Provide(TaxRateRequest request, TaxRateAnswer previous, IReadContext reads) =>
            request.Category == "STD" ? previous with { ReportCode = Code } : previous;
    }
}
