using NewDay.Kernel.Testing;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Test fixture: an in-memory kernel with the sales and tax test modules, a controllable clock,
/// number series SI and SC (SI-1, SC-1, ...), and the standard tax rate table: 22% valid from
/// 1 Jan 2024 and 24% valid from 1 Jul 2025. The rate table is seeded (no command, so no audit).
/// </summary>
internal sealed class Books
{
    public static readonly DateTimeOffset T0 = new(2026, 11, 5, 8, 0, 0, TimeSpan.Zero);

    public static readonly DateOnly OldRateFrom = new(2024, 1, 1);

    public static readonly DateOnly NewRateFrom = new(2025, 7, 1);

    /// <summary>
    /// A person in the test tenant and company, without provenance: the audit tests check what a command without a
    /// reason records (the shared default context gives the reason "test", #368).
    /// </summary>
    public static readonly CommandContext Person = TestContexts.WithoutReason();

    /// <summary>An agent acting for <see cref="Person"/>.</summary>
    public static readonly CommandContext Agent = TestContexts.AgentForUser;

    /// <summary>The same person in a second company of the same tenant.</summary>
    public static readonly CommandContext OtherCompany = TestContexts.Default with
    {
        Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")),
    };

    private Books(IModule[] modules)
    {
        Kernel = new InMemoryKernel(ModuleCatalog.Build(modules), Clock)
            .DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0))
            .DefineNumberSeries(new NumberSeriesDefinition(CreditMemoSeries, "SC-", 0))
            .Seed(
                TaxTestModule.RateTable(StandardCategory),
                new TaxRateSet(StandardCategory, 22m, OldRateFrom),
                new TaxRateSet(StandardCategory, 24m, NewRateFrom));
    }

    public TestClock Clock { get; } = new(T0);

    public InMemoryKernel Kernel { get; }

    /// <summary>Sales and tax modules, then <paramref name="more"/>.</summary>
    public static Books With(params IModule[] more) => new([new SalesTestModule(), new TaxTestModule(), .. more]);

    /// <summary>Exactly these modules, in this order (the tax module must be among them).</summary>
    public static Books WithModules(params IModule[] modules) => new(modules);

    public static DateTimeOffset At(int hour, int minute = 0) => new(2026, 11, 5, hour, minute, 0, TimeSpan.Zero);

    public static CreateCustomer NewCustomer(string id, string name = "Customer", string? street = "Main 1", string city = "Tallinn", int paymentDays = 14) =>
        new(Guid.NewGuid(), id, name, street, city, paymentDays);

    public static PostInvoice NewInvoice(string customerId, decimal net, DateOnly? postingDate = null) =>
        new(Guid.NewGuid(), customerId, postingDate ?? new DateOnly(2026, 11, 5), net);

    /// <summary>Executes the commands as one plan at time <paramref name="at"/>; fails the test unless it commits.</summary>
    public ExecutionResult Run(DateTimeOffset at, CommandContext context, params Command[] commands)
    {
        Clock.Now = at;
        return Run(context, commands);
    }

    /// <summary>Executes the commands as one plan; fails the test unless it commits.</summary>
    public ExecutionResult Run(CommandContext context, params Command[] commands)
    {
        var result = Kernel.Execute(context, CommandPlan.Of(commands));
        Assert.True(result.Committed && result.Succeeded, "Test setup: the plan must commit, but got " + KernelJson.Canonical(result.Errors));
        return result;
    }

    /// <summary>The one committed journal entry with this document number.</summary>
    public PostedEntry Entry(string documentNo) =>
        Kernel.Journal.Single(e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal));

    public Task<Explanation?> Explain(CommandContext context, ExplainTarget target, int maxEntries = 200, long? after = null, bool includeFreeText = false) =>
        Kernel.Explainer().ExplainAsync(context, new ExplainRequest(target, maxEntries, after, includeFreeText), TestContext.Current.CancellationToken);

    public Task<Explanation?> Explain(ExplainTarget target, int maxEntries = 200, long? after = null, bool includeFreeText = false) =>
        Explain(Person, target, maxEntries, after, includeFreeText);

    public Task<RecordHistory> History(StreamId record, bool includeFreeText = false) =>
        Kernel.Explainer().GetHistoryAsync(Person, new HistoryRequest(record, includeFreeText), TestContext.Current.CancellationToken);
}
