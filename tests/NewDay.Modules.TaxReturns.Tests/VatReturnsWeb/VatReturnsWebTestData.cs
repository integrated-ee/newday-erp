using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// The givens of docs/specs/vat-returns-web.md (#373) on top of the tax-returns test data: today 21 Jan 2027, customers
/// M and N2, the December EU sales (SI-a, SI-b, SC-b, SI-c), a stray tax posting, an <c>emta</c> channel that rejects,
/// and the reader of tax periods over an in-memory kernel.
/// </summary>
public static class VatReturnsWebTestData
{
    /// <summary>The company's today in the examples: the day after the first KMD from New Day was due.</summary>
    public static readonly DateOnly Today = new(2027, 1, 21);

    public static readonly DateOnly January2027 = new(2027, 1, 1);

    public static readonly Guid CustomerM = new("00000000-0000-4000-8000-0000000c1001");

    public static readonly Guid CustomerN2 = new("00000000-0000-4000-8000-0000000c1002");

    /// <summary>The golden KMD November file of tax-returns K47.</summary>
    public static string GoldenKmdNovember() =>
        System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", "kmd", "kmd-2026-11.xml"), new System.Text.UTF8Encoding(false));

    /// <summary>The tax period reader of the default company (or <paramref name="company"/>) at <paramref name="today"/>.</summary>
    public static TaxReturnReader Reader(InMemoryKernel kernel, DateOnly? today = null, CompanyId? company = null) =>
        new(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, company ?? Company, kernel, kernel, kernel.Explainer()) { Today = today ?? Today });

    /// <summary>
    /// The reader of the default company at <see cref="Today"/> whose ledger reads fail as a read over its cap does
    /// (<see cref="ReadLimitExceededException"/>; review M1): reconciliation cannot read the ledger.
    /// </summary>
    public static TaxReturnReader ReaderWithoutLedger(InMemoryKernel kernel) =>
        new(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new LedgerUnavailableExplain()) { Today = Today });

    public static async Task<IReadOnlyList<TaxPeriodSummary>> PeriodsAsync(InMemoryKernel kernel, DateOnly? today = null) =>
        await Reader(kernel, today).PeriodsAsync(Ct);

    public static async Task<TaxPeriodDetail> DetailAsync(InMemoryKernel kernel, string returnCode, DateOnly start, DateOnly? today = null) =>
        await Reader(kernel, today).PeriodAsync(returnCode, start, Ct);

    /// <summary>A company that files KMD and VD (the Estonian pack, no test definition), with the givens and <paramref name="more"/>.</summary>
    public static InMemoryKernel EstonianKernel(params Command[] more) => NewKernel(TaxReturnTestData.Modules(new StrayPostingModule()), more);

    /// <summary>The Estonian company with the November documents.</summary>
    public static InMemoryKernel KmdNovember(params Command[] more) => EstonianKernel([.. NovemberDocuments(), .. more]);

    /// <summary>Customers M (DE123456789) and N2 (the same taxable person as N, VAT number typed as <c>se 556677889901</c>).</summary>
    public static Command[] EuCustomers() =>
    [
        new CreateCustomer(Id(), CustomerM, "Müller GmbH", EstonianPostingGroups.EuropeanUnion, 30, null, "DE123456789", "Hauptstraße 1, Berlin", PartyVatTreatment.Eu),
        new CreateCustomer(Id(), CustomerN2, "Nordic Design AB (Malmö)", EstonianPostingGroups.EuropeanUnion, 30, null, "se 556677889901", "Stortorget 2, Malmö", PartyVatTreatment.Eu),
    ];

    /// <summary>SI-a to M (3 Dec), SI-b to N (10 Dec), SC-b crediting SI-b (15 Dec), SI-c to N2 (20 Dec). <paramref name="siB"/> is SI-b's number.</summary>
    public static Command[] DecemberEuSales(string siB) =>
    [
        Sale(CustomerM, Dec(3), Goods(2m, 400.00m), Services(1m, 250.00m)),
        Sale(CustomerN, Dec(10), Services(1m, 150.00m)),
        SalesCredit(siB, Dec(15)),
        Sale(CustomerN2, Dec(20), Services(1m, 200.00m)),
    ];

    /// <summary>The stray tax posting: 2410 −50.00, 1000 +50.00 on <paramref name="date"/>, no tax date.</summary>
    public static PostStrayEntry StrayEntry(DateOnly date, decimal amount = 50.00m) =>
        new(Id(), date, "STRAY-1", [new StrayLine(EstonianAccounts.VatPayable, -amount), new StrayLine(EstonianAccounts.Bank, amount)]);

    /// <summary>The filing worker of the default tenant with <paramref name="channel"/>, run on the last filing event.</summary>
    public static async Task<TaxFilingOutcome?> WorkAsync(InMemoryKernel kernel, ITaxFilingChannel channel) =>
        await new TaxFilingWorker(kernel, kernel, [channel], TestContexts.Default.Tenant)
            .HandleAsync(kernel.Log.Last(e => e.Event is TaxReturnFiled or TaxReturnAmended), Ct);

    /// <summary>Canonical JSON of a list of tax period rows as (code, start, end, due, status, overdue, ended, required) tuples.</summary>
    public static string Rows(IEnumerable<TaxPeriodSummary> rows) =>
        Json(rows.Select(r => new { r.ReturnCode, r.Start, r.End, r.DueDate, Status = r.Status.ToString(), r.Overdue, r.Ended, r.Required }).ToArray());

    public static string Row(string code, DateOnly start, DateOnly end, DateOnly? due, TaxPeriodStatus status, bool overdue, bool ended, bool required = true) =>
        Json(new { ReturnCode = code, Start = start, End = end, DueDate = due, Status = status.ToString(), Overdue = overdue, Ended = ended, Required = required });
}

/// <summary>An <c>emta</c> channel that answers like the authority rejecting the filing.</summary>
public sealed class RejectingEmtaChannel(params string[] problems) : ITaxFilingChannel
{
    public string Code => KmdReturn.ChannelCode;

    public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) =>
        Task.FromResult(new TaxFilingReceipt(TaxFilingOutcome.Rejected, null, problems));

    /// <summary>Knows no earlier submission (spec durable-filing-answer: the worker submits after asking).</summary>
    public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) => Task.FromResult(TaxFilingLookup.Unknown);
}

/// <summary>One line of <see cref="PostStrayEntry"/>: debit positive.</summary>
public sealed record StrayLine(string Account, decimal Amount);

/// <summary>
/// Posts an entry that is not a document (spec vat-returns-web, the stray tax posting): a stand-in for any posting on a
/// VAT account that no posted document's tax line carries.
/// </summary>
[ContractName("straytest.post")]
public sealed record PostStrayEntry(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<StrayLine> Lines) : Command(CommandId);

[ContractName("straytest.posted")]
public sealed record StrayEntryPosted(string DocumentNo) : Event;

public sealed record StrayEntryState(string DocumentNo);

public sealed class StrayPostingModule : IModule
{
    public const string Category = "straytest.entry";

    private static readonly Currency Eur = new("EUR", 2);

    public string Name => "straytest";

    public void Register(IModuleBuilder builder) => builder
        .Event<StrayEntryPosted>()
        .Projection<StrayEntryState>(Category, (_, e) => e is StrayEntryPosted p ? new StrayEntryState(p.DocumentNo) : null)
        .Handle<PostStrayEntry>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new StrayEntryPosted(c.DocumentNo))
            .AndPost(new JournalEntry(c.PostingDate, c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None)), c.DocumentNo, "Stray VAT posting")));
}

/// <summary>An explain service every ledger read of which fails as a read over its cap does (review M1).</summary>
public sealed class LedgerUnavailableExplain : IExplainService
{
    private static ReadLimitExceededException Capped() => new("journal", 10_000);

    public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default) => throw Capped();

    public Task<IReadOnlyDictionary<PartyRef, decimal>> PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default) => throw Capped();

    public Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default) => throw Capped();

    public Task<IReadOnlyList<AccountLine>> AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default) => throw Capped();

    public Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default) => throw Capped();

    public Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default) => throw Capped();

    public Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) => throw Capped();

    public Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default) => throw Capped();
}
