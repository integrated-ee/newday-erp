using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation;

/// <summary>
/// The books "VAT-data" of docs/specs/standard-reports.md: company Näidis OÜ (EUR, the Estonian pack, fiscal years 2026 and
/// 2027), monthly KMD from November 2026 at 24 %, customers Acme OÜ and Beta AS, vendor Tarnija AS, today 15 Jan 2027, and
/// the documents SI-11, PI-11, GJ-1, KMD-2026-11-1 (November filed by hand) and SI-12; and SR68's company Näidis Kaks OÜ.
/// The same commands run on both kernels.
/// </summary>
/// <remarks>
/// GJ-1 (4100 +10.00, 2410 −10.00) is posted by a test module: the spec calls it a general journal, but
/// <c>journal.post</c> refuses a tax account (<c>journal.control-account</c>). The entry is the spec's.
/// </remarks>
public static class VatData
{
    public const string Output = "output-vat";

    public const string Input = "input-vat";

    /// <summary>The output check's accounts as rendered: 2410 and 2411.</summary>
    public const string OutputAccounts = "2410, 2411";

    public const string InputAccounts = "1310";

    /// <summary>Näidis Kaks OÜ of SR68, in the same tenant.</summary>
    public static readonly CompanyId SecondCompany = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    public static readonly DateOnly Today = new(2027, 1, 15);

    public static readonly DateOnly Dec31 = new(2026, 12, 31);

    public static readonly DateOnly January = new(2027, 1, 1);

    public static readonly Guid Acme = CustomerC;

    public static readonly Guid Beta = CustomerD;

    public static readonly Guid Tarnija = VendorV;

    /// <summary>The Estonian modules and the test posting module, with the tax returns module of <paramref name="options"/> when given.</summary>
    public static IModule[] Modules(TaxReturnReadOptions? options = null) =>
        [.. TaxReturnTestData.Modules(new LedgerPostingModule()).Select(m => m is TaxReturnsModule && options is not null ? new TaxReturnsModule(options) : m)];

    /// <summary>A company with the pack, fiscal years 2026 and 2027, KMD from November 2026 and the three parties; the next invoices are SI-11 and PI-11.</summary>
    public static Command[] CompanySetup(CompanyId company, string name, string registrationNo) =>
    [
        new CreateCompany(Id(), company.Value, name, registrationNo, "EUR", "EE", new DateOnly(2026, 1, 1)),
        new OpenFiscalYear(Id(), January),
        new DefineNumberSeries(Id(), EstonianNumberSeries.SalesInvoice, "SI-", 0, 10),
        new DefineNumberSeries(Id(), EstonianNumberSeries.PurchaseInvoice, "PI-", 0, 10),
        ApplyPack(),
        new SetTaxFirstPeriod(Id(), Kmd, November),
        new CreateCustomer(Id(), Acme, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), Beta, "Beta AS", EstonianPostingGroups.Domestic, 14, "10000003", "EE100000003", "Narva mnt 2, Tallinn", PartyVatTreatment.Domestic),
        new CreateVendor(Id(), Tarnija, "Tarnija AS", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
    ];

    /// <summary>SI-11: 10 Nov 2026, Acme OÜ, 1000.00 + 240.00.</summary>
    public static Command Si11(decimal net = 1000.00m) => Sale(Acme, Nov(10), Services(1m, net));

    /// <summary>PI-11: 12 Nov 2026, Tarnija AS, 500.00 + 120.00.</summary>
    public static Command Pi11() => Purchase(Tarnija, "T-11", Nov(12), Nov(12), Bought(1m, 500.00m));

    /// <summary>GJ-1: 30 Nov 2026, 4100 +10.00, 2410 −10.00, no tax date and no tax line.</summary>
    public static Command Gj1() =>
        new PostLedgerEntry(Id(), Nov(30), "GJ-1", "Rounding", [new LedgerLine("4100", 10.00m), new LedgerLine(EstonianAccounts.VatPayable, -10.00m)]);

    /// <summary>KMD-2026-11-1: November filed through the manual channel.</summary>
    public static Command FileNovember() => File(Kmd, November, "manual");

    /// <summary>SI-12: 5 Dec 2026, Beta AS, 2000.00 + 480.00.</summary>
    public static Command Si12() => Sale(Beta, Dec(5), Services(1m, 2000.00m));

    /// <summary>PI-12 (SR62): Tarnija AS, 100.00 + 24.00, posted 4 Jan 2027, its VAT dated 28 Dec 2026.</summary>
    public static Command Pi12() => Purchase(Tarnija, "T-12", Dec(28), new DateOnly(2027, 1, 4), Bought(1m, 100.00m));

    public static Command[] Documents() => [Si11(), Pi11(), Gj1(), FileNovember(), Si12()];

    /// <summary>Näidis OÜ with VAT-data and <paramref name="more"/>, in memory.</summary>
    public static async Task<InMemoryKernel> BooksAsync(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()));
        await GivenNaidisAsync(kernel);
        await GivenAsync(kernel, Company, more);
        return kernel;
    }

    public static Task GivenNaidisAsync(IKernel kernel) => GivenAsync(kernel, Company, [.. CompanySetup(Company, "Näidis OÜ", "12345678"), .. Documents()]);

    /// <summary>SR68: Näidis Kaks OÜ with its own SI-11 of 10 Nov 2026 to Acme OÜ (the same customer id), 5000.00 + 1200.00.</summary>
    public static Task GivenNaidisKaksAsync(IKernel kernel) => GivenAsync(kernel, SecondCompany, [.. CompanySetup(SecondCompany, "Näidis Kaks OÜ", "12345679"), Si11(5000.00m)]);

    /// <summary>The reader at 15 Jan 2027.</summary>
    public static TaxReturnReader Reader(InMemoryKernel kernel, CompanyId? company = null) => new(kernel.Catalog, Scope(kernel, Today, company));

    /// <summary>The reader whose ledger scan reads at most <paramref name="maxLedgerLines"/> lines.</summary>
    public static TaxReturnReader Capped(InMemoryKernel kernel, int maxLedgerLines) =>
        new(kernel.Catalog, Scope(kernel, Today), new TaxReturnReadOptions { MaxLedgerLines = maxLedgerLines });

    /// <summary>SR60's read: KMD, 1 Nov – 31 Dec 2026.</summary>
    public static Task<VatReconciliationReport> Sr60Async(TaxReturnReader reader) => reader.ReconciliationAsync(Kmd, November, Dec31, Ct);

    // ---- The spec's figures ------------------------------------------------------------------------------------------

    /// <summary>SR60's November.</summary>
    public static string[] NovemberLines() =>
    [
        Rendered.Period(November, Nov(30), TaxPeriodStatus.Filed, TaxReturnNextStep.None),
        Rendered.Check(Output, 240.00m, 240.00m, 240.00m, 250.00m, 0.00m, 10.00m, 0.01m, false),
        Rendered.Check(Input, 120.00m, 120.00m, 120.00m, 120.00m, 0.00m, 0.00m, 0.01m, true),
    ];

    /// <summary>SR60's December.</summary>
    public static string[] DecemberLines() =>
    [
        Rendered.Period(December, Dec31, TaxPeriodStatus.Open, TaxReturnNextStep.File),
        Rendered.Check(Output, 480.00m, null, 480.00m, 480.00m, 0.00m, 0.00m, 0.01m, true),
        Rendered.Check(Input, 0.00m, null, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, true),
    ];

    /// <summary>SR60's whole result: no warnings.</summary>
    public static string[] Sr60Lines() =>
    [
        .. NovemberLines(),
        .. DecemberLines(),
        Rendered.Total(Output, 720.00m, 240.00m, 720.00m, 730.00m),
        Rendered.Total(Input, 120.00m, 120.00m, 120.00m, 120.00m),
        Rendered.Accounts(Output, OutputAccounts, -1m, 0.00m, 730.00m, -240.00m, 490.00m, 730.00m, 0.00m),
        Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, 120.00m, -120.00m, 0.00m, 120.00m, 0.00m),
        Rendered.Reconciles(false),
    ];

    /// <summary>SR68's result of Näidis Kaks OÜ: its own SI-11 and nothing of Näidis OÜ's.</summary>
    public static string[] NaidisKaksLines() =>
    [
        Rendered.Period(November, Nov(30), TaxPeriodStatus.Open, TaxReturnNextStep.File),
        Rendered.Check(Output, 1200.00m, null, 1200.00m, 1200.00m, 0.00m, 0.00m, 0.01m, true),
        Rendered.Check(Input, 0.00m, null, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, true),
        Rendered.Period(December, Dec31, TaxPeriodStatus.Open, TaxReturnNextStep.File),
        Rendered.Check(Output, 0.00m, null, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, true),
        Rendered.Check(Input, 0.00m, null, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, true),
        Rendered.Total(Output, 1200.00m, 0.00m, 1200.00m, 1200.00m),
        Rendered.Total(Input, 0.00m, 0.00m, 0.00m, 0.00m),
        Rendered.Accounts(Output, OutputAccounts, -1m, 0.00m, 1200.00m, 0.00m, 1200.00m, 1200.00m, 0.00m),
        Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m, 0.00m),
        Rendered.Reconciles(true),
    ];
}
