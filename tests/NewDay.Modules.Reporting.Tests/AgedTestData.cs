using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Section 6 of docs/specs/slice-4/reporting.md: the Estonian pack (test data only), sales, purchases and payments.
/// Customers C "Acme OÜ" and D "Beta AS", vendor V "Tarnija AS" (14 days each). SI-1 C 434.00 (5 Nov), SI-2 D 124.00
/// (1 Sep), SI-3 C 124.00 (25 Nov), PR-1 C 200.00 (10 Nov, applying SI-1), PI-1 V 1000.00 (5 Nov), PM-1 V 400.00
/// (12 Nov, applying PI-1).
/// </summary>
public static class AgedTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000d0e1");

    public const string Bank = EstonianAccounts.Bank;
    public const string Receivables = EstonianAccounts.Receivables;
    public const string Payables = EstonianAccounts.Payables;

    /// <summary>The command id of PR-1, which is also its settlement's id.</summary>
    public static readonly Guid Pr1Id = new("00000000-0000-4000-8000-0000000a0001");

    public static PartyRef C => SalesStreams.Party(CustomerC);

    public static PartyRef D => SalesStreams.Party(CustomerD);

    public static PartyRef V => PurchaseStreams.Party(VendorV);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static IModule[] AllModules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PurchasePaymentsModule(), new PaymentsModule(),
        new EuLocalizationModule(), new EstonianLocalizationModule(), new ReportingModule(), new TestJournalModule(),
    ];

    public static Guid Id() => Guid.NewGuid();

    public static SalesLine Line(decimal quantity, decimal unitPrice) => new("Consulting", quantity, unitPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    public static PostSalesInvoice Invoice(Guid customer, DateOnly date, params SalesLine[] lines) => new(Id(), customer, date, lines);

    public static Command[] Setup() =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
        new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
        new CreateCustomer(Id(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), CustomerD, "Beta AS", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Narva mnt 2, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        new CreateVendor(Id(), VendorV, "Tarnija AS", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
    ];

    /// <summary>SI-1, SI-2, SI-3 (numbered in this order), PR-1, PI-1, PM-1.</summary>
    public static Command[] Documents() =>
    [
        Invoice(CustomerC, Nov(5), Line(3m, 100.00m), Line(1m, 50.00m)),                                                     // SI-1 434.00
        Invoice(CustomerD, new DateOnly(2026, 9, 1), Line(1m, 100.00m)),                                                     // SI-2 124.00
        Invoice(CustomerC, Nov(25), Line(1m, 100.00m)),                                                                       // SI-3 124.00
        new RecordReceivedPayment(Pr1Id, CustomerC, Nov(10), Bank, 200.00m, null, null, [new PaymentApplication("SI-1", null)]), // PR-1
        new PostPurchaseInvoice(Id(), VendorV, "V-1", Nov(5), Nov(5), [new PurchaseLine("Goods", 1m, 1000.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)]), // PI-1
        new RecordMadePayment(Id(), VendorV, Nov(12), Bank, 400.00m, null, null, [new PaymentApplication("PI-1", null)]),     // PM-1
    ];

    public static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        ReportingTestData.Given(kernel, [.. Setup(), .. Documents(), .. more]);
        return kernel;
    }

    public static ReportService Reports(InMemoryKernel kernel) =>
        new(new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()));

    public static Task<AgedReport> AgedReceivables(InMemoryKernel kernel, DateOnly asOf, IReadOnlyList<int>? buckets = null) =>
        Reports(kernel).AgedAsync(new AgedRequest(AgedKind.Receivables, asOf, buckets), ReportingTestData.Ct);

    public static Task<AgedReport> AgedPayables(InMemoryKernel kernel, DateOnly asOf) =>
        Reports(kernel).AgedAsync(new AgedRequest(AgedKind.Payables, asOf), ReportingTestData.Ct);

    /// <summary>A control account's ledger balance at a date (primary ledger, debit positive).</summary>
    public static decimal Ledger(InMemoryKernel kernel, string account, DateOnly asOf) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= asOf).SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);

    public static AgedParty Party(AgedReport report, string name) => Assert.Single(report.Parties, p => p.Name == name);

    public static AgedItem Item(AgedReport report, string documentNo) => Assert.Single(report.Parties.SelectMany(p => p.Items), i => i.DocumentNo == documentNo);
}
