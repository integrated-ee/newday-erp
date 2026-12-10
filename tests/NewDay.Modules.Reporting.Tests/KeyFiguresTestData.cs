using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// The givens of docs/specs/home-key-figures.md section 2 (HK-data, #403): Esimene OÜ with its own chart
/// numbers as migrated from another accounting system (10111 Kassa and 10124 Maakleri raha marked cash, bank accounts LHV-EUR on
/// 10121 and LHV-USD on 10122, 10500 an asset that is not cash), the Estonian pack applied (test data only), fiscal
/// years 2025 and 2026, today 3 Dec 2026, and the postings J1–J5, SI-1…SI-4, PR-1, PR-2, PI-1…PI-3, PM-1 and the
/// statements S-11 and S-USD.
/// </summary>
public static class KeyFiguresTestData
{
    public static readonly TenantId Tenant = TestContexts.Default.Tenant;
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>The company's today in the examples.</summary>
    public static readonly DateOnly Today = new(2026, 12, 3);

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000004030c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-0000004030d1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-0000004030e1");

    public const string Kassa = "10111";
    public const string LhvEurGl = "10121";
    public const string LhvUsdGl = "10122";
    public const string Broker = "10124";
    public const string Loans = "10500";
    public const string ShareCapital = "30100";
    public const string OtherIncome = "40100";
    public const string OtherExpenses = "50100";

    public const string LhvEur = "LHV-EUR";
    public const string LhvUsd = "LHV-USD";
    public const string LhvEurIban = "EE367700771000000001";
    public const string LhvUsdIban = "EE231010220000000001";
    public const string SecondIban = "EE382200221020145685";

    public const string Usd = "USD";

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static Guid Id() => Guid.NewGuid();

    /// <summary>Finance, sales, purchasing, payments, bank, tax returns, the EU and Estonian packs, reporting and the test journal.</summary>
    public static IModule[] AllModules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(),
        new TaxReturnsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new ReportingModule(), new TestJournalModule(),
    ];

    public static CreateAccount Account(string no, string name, AccountCategory category, bool cash = false) => new(Id(), no, name, category, Cash: cash);

    /// <summary>The company, the pack, fiscal year 2025, the own accounts, USD and the parties; no postings.</summary>
    public static Command[] Setup() =>
    [
        new CreateCompany(Id(), Company.Value, "Esimene OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
        new OpenFiscalYear(Id(), new DateOnly(2025, 1, 1)),
        new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
        Account(Kassa, "Kassa", AccountCategory.Asset, cash: true),
        Account(LhvEurGl, "LHV EUR", AccountCategory.Asset),
        Account(LhvUsdGl, "LHV USD", AccountCategory.Asset),
        Account(Broker, "Maakleri raha", AccountCategory.Asset, cash: true),
        Account(Loans, "Antud laenud", AccountCategory.Asset),
        Account(ShareCapital, "Osakapital", AccountCategory.Equity),
        Account(OtherIncome, "Muud tulud", AccountCategory.Income),
        Account(OtherExpenses, "Muud kulud", AccountCategory.Expense),
        new CreateCurrency(Id(), Usd, "US dollar", 2),
        new SetExchangeRate(Id(), Usd, Nov(1), 0.92m),
        new CreateCustomer(Id(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), CustomerD, "Beta AS", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Narva mnt 2, Tallinn", PartyVatTreatment.Domestic),
        new CreateVendor(Id(), VendorV, "Tarnija AS", EstonianPostingGroups.Domestic, 14, "10000003", "EE100000003", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
    ];

    public static CreateBankAccount BankAccount(string code, string iban, string gl, string? currency = null, string? name = null) =>
        new(Id(), code, name ?? code, iban, gl, currency, null);

    public static SalesLine Services(decimal quantity, decimal price) =>
        new("Consulting", quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    public static PostSalesInvoice Sale(Guid customer, DateOnly date, DateOnly due, decimal net, string? currency = null) =>
        new(Id(), customer, date, [Services(1m, net)], DueDate: due, Currency: currency);

    public static PostPurchaseInvoice Bill(string vendorInvoiceNo, DateOnly date, DateOnly due, decimal amount) =>
        new(Id(), VendorV, vendorInvoiceNo, date, date, [new PurchaseLine("Goods", 1m, amount, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], DueDate: due);

    public static PostTestEntry Journal(DateOnly date, string documentNo, params TestLine[] lines) => new(Id(), date, documentNo, lines);

    /// <summary>J1–J5: the opening, last year's income and expenses, and an expense in March 2026 (test journal, EUR).</summary>
    public static Command[] JournalEntries() =>
    [
        Journal(new DateOnly(2025, 1, 2), "J1", new(LhvEurGl, 5000.00m), new(Kassa, 120.50m), new(Broker, 2500.00m), new(LhvUsdGl, 920.00m), new(Loans, 10000.00m), new(ShareCapital, -18540.50m)),
        Journal(new DateOnly(2025, 6, 10), "J2", new(Loans, 5000.00m), new(OtherIncome, -5000.00m)),
        Journal(new DateOnly(2025, 12, 2), "J3", new(Loans, 1000.00m), new(OtherIncome, -1000.00m)),
        Journal(new DateOnly(2025, 12, 4), "J4", new(OtherExpenses, 300.00m), new(Loans, -300.00m)),
        Journal(new DateOnly(2026, 3, 15), "J5", new(OtherExpenses, 250.00m), new(Loans, -250.00m)),
    ];

    /// <summary>
    /// The documents, posted in the order that draws the spec's numbers: SI-1 (1 Nov), SI-2 (25 Nov), SI-3 (1 Dec),
    /// SI-4 (USD, 20 Nov), PR-1, PR-2, PI-1, PM-1, PI-2, PI-3.
    /// </summary>
    public static Command[] HkDocuments() =>
    [
        Sale(CustomerC, Nov(1), Nov(15), 350.00m),                // SI-1 434.00
        Sale(CustomerD, Nov(25), Dec(9), 100.00m),                 // SI-2 124.00
        Sale(CustomerC, Dec(1), Dec(15), 200.00m),                 // SI-3 248.00
        Sale(CustomerC, Nov(20), Dec(4), 100.00m, Usd),            // SI-4 124.00 USD = 114.08 EUR
        new RecordReceivedPayment(Id(), CustomerC, Nov(10), LhvEurGl, 200.00m, null, null, [new PaymentApplication("SI-1", null)]), // PR-1
        new RecordReceivedPayment(Id(), CustomerD, Dec(2), Kassa, 50.00m),                                                          // PR-2, not applied
        Bill("A-1", Nov(1), Nov(15), 1000.00m),                                                                                     // PI-1
        new RecordMadePayment(Id(), VendorV, Nov(12), LhvEurGl, 400.00m, null, null, [new PaymentApplication("PI-1", null)]),     // PM-1
        Bill("A-2", Nov(20), Dec(4), 300.00m),                                                                                      // PI-2
        Bill("A-3", Dec(2), Dec(31), 500.00m),                                                                                      // PI-3
    ];

    /// <summary>S-11: LHV-EUR, 1–30 Nov, opening 5000.00, +200.00 (10 Nov), −400.00 (12 Nov, end-to-end id PM-1), −2.50 (30 Nov), closing 4797.50.</summary>
    public static ImportBankStatement S11() => new(
        Id(), LhvEur, LhvEurIban, "S-11", Nov(1), Nov(30), "EUR", 5000.00m, 4797.50m,
        [
            new BankStatementLine(Nov(10), 200.00m, Nov(10), "B1"),
            new BankStatementLine(Nov(12), -400.00m, Nov(12), "B2", "PM-1"),
            new BankStatementLine(Nov(30), -2.50m, Nov(30), "B3", RemittanceText: "Teenustasu"),
        ]);

    /// <summary>S-USD: LHV-USD, 1–30 Nov, 1000.00 USD, no lines.</summary>
    public static ImportBankStatement SUsd() => new(Id(), LhvUsd, LhvUsdIban, "S-USD", Nov(1), Nov(30), Usd, 1000.00m, 1000.00m, []);

    /// <summary>
    /// The person the givens run as: the default test user signed in a minute ago by the system clock (bank account
    /// commands need a recent sign-in), in <paramref name="company"/> (the default company when null).
    /// </summary>
    public static CommandContext Person(CompanyId? company = null) =>
        TestContexts.SignedIn(DateTimeOffset.UtcNow.AddMinutes(-1)) with { Company = company ?? Company };

    /// <summary>Executes each command as its own plan as <see cref="Person"/>; fails the test unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, params Command[] commands) => GivenIn(kernel, Person(), commands);

    /// <summary>Executes each command as its own plan in <paramref name="context"/>; fails the test unless each commits.</summary>
    public static void GivenIn(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>HK-data: everything of the givens table, in a kernel whose company's today is <see cref="Today"/>.</summary>
    public static InMemoryKernel HkData(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [
            .. Setup(),
            BankAccount(LhvEur, LhvEurIban, LhvEurGl, name: "LHV EUR arveldus"),
            BankAccount(LhvUsd, LhvUsdIban, LhvUsdGl, Usd, "LHV USD arveldus"),
            .. JournalEntries(),
            .. HkDocuments(),
            S11(),
            SUsd(),
            .. more,
        ]);
        return kernel;
    }

    /// <summary>A company with the pack and its chart only (HK21): nothing posted, no bank account, nothing marked.</summary>
    public static InMemoryKernel ChartOnly()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel,
            new CreateCompany(Id(), Company.Value, "Näidis Teenused OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));
        return kernel;
    }

    public static ReadScope Scope(InMemoryKernel kernel, DateOnly? today = null, CompanyId? company = null, IStateStore? state = null, IExplainService? explain = null) =>
        new(Tenant, company ?? Company, state ?? kernel, kernel, explain ?? kernel.Explainer()) { Today = today ?? Today };

    public static KeyFiguresService Service(InMemoryKernel kernel, Func<string, bool>? permits = null, DateOnly? today = null) =>
        new(kernel.Catalog, Scope(kernel, today), permits);

    public static Task<KeyFigures> ReadAsync(InMemoryKernel kernel, DateOnly? asOf = null, Func<string, bool>? permits = null) =>
        Service(kernel, permits).ReadAsync(new KeyFiguresRequest(asOf), ReportingTestData.Ct);

    /// <summary>A link of <paramref name="kind"/> to <paramref name="target"/> with these parameters, as (name, value) pairs.</summary>
    public static KeyFigureLink Link(KeyFigureLinkKind kind, string target, params (string Name, string Value)[] parameters) =>
        new(kind, target, [.. parameters.Select(p => new KeyFigureLinkParameter(p.Name, p.Value))]);

    /// <summary>A link as text, for equality across list instances.</summary>
    public static string Text(KeyFigureLink link) =>
        link.Kind + " " + link.Target + (link.Parameters.Count == 0 ? string.Empty : "?" + string.Join("&", link.Parameters.Select(p => p.Name + "=" + p.Value)));

    /// <summary>The primary-ledger balance of <paramref name="account"/> up to <paramref name="asOf"/>, from the journal (never from the kernel's reads).</summary>
    public static decimal LedgerBalance(InMemoryKernel kernel, string account, DateOnly asOf) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= asOf).SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);
}
