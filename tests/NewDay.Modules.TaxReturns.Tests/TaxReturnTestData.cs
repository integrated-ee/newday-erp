using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// The givens of docs/specs/slice-3/tax-returns.md: company Demo OÜ (EE, EUR, fiscal year 2026) with the Estonian pack,
/// customers C, D, N, X and vendors V, W, Z, E, and the November 2026 documents (SI-1…SI-6, SC-1, PI-1…PI-5). Core
/// scenarios file the test definition <see cref="TestReturnModule.Code"/>; every command runs as the person of
/// <see cref="TestContexts.Default"/> signed in (<see cref="DefaultContext"/>) unless a test says otherwise.
/// </summary>
public static class TaxReturnTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>
    /// The context commands run in unless a test says otherwise: the person of <see cref="TestContexts.Default"/> signed in
    /// at a fixed time, since filing, amending and setting the first period run only for a person signed in now (#813).
    /// </summary>
    public static CommandContext DefaultContext { get; } = TestContexts.SignedIn(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000c0c01");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-0000000c0d01");
    public static readonly Guid CustomerN = new("00000000-0000-4000-8000-0000000c0e01");
    public static readonly Guid CustomerX = new("00000000-0000-4000-8000-0000000c0f01");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-0000000f0a01");
    public static readonly Guid VendorW = new("00000000-0000-4000-8000-0000000f0b01");
    public static readonly Guid VendorZ = new("00000000-0000-4000-8000-0000000f0c01");
    public static readonly Guid VendorE = new("00000000-0000-4000-8000-0000000f0d01");

    public const string Test = TestReturnModule.Code;

    public const string Kmd = "KMD";

    public static readonly DateOnly October = new(2026, 10, 1);
    public static readonly DateOnly November = new(2026, 11, 1);
    public static readonly DateOnly December = new(2026, 12, 1);

    public static DateOnly Oct(int day) => new(2026, 10, day);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static Guid Id() => Guid.NewGuid();

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Finance, sales, purchasing, tax returns and the EU and Estonian packs, in hook order, plus <paramref name="more"/>.</summary>
    public static IModule[] Modules(params IModule[] more) =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new TaxReturnsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), .. more];

    /// <summary>The modules of the core scenarios: <see cref="Modules"/> and the test return definition.</summary>
    public static IModule[] CoreModules() => Modules(new TestReturnModule());

    public static CreateCompany NewCompany(string? registrationNo = "12345678") =>
        new(Id(), Company.Value, "Demo OÜ", registrationNo, "EUR", "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack() => new(Id(), EstonianLocalizationModule.PackCode);

    /// <summary>Customers C, D, N, X and vendors V, W, Z, E of the spec's test data.</summary>
    public static Command[] Parties() =>
    [
        new CreateCustomer(Id(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), CustomerD, "Beta OÜ", EstonianPostingGroups.Domestic, 14, "10000003", "EE100000003", "Narva mnt 2, Tallinn", PartyVatTreatment.Domestic),
        new CreateCustomer(Id(), CustomerN, "Nordic Design AB", EstonianPostingGroups.EuropeanUnion, 30, null, "SE556677889901", "Storgatan 1, Stockholm", PartyVatTreatment.Eu),
        new CreateCustomer(Id(), CustomerX, "Example Inc", EstonianPostingGroups.Foreign, 30, "C-4471901", null, "1 Main St, Springfield", PartyVatTreatment.NonEu),
        new CreateVendor(Id(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        new CreateVendor(Id(), VendorW, "Cloudware Ltd", EstonianPostingGroups.EuropeanUnion, 30, null, "IE6388047V", "1 Dock Road, Dublin", VatTreatment: PartyVatTreatment.Eu),
        new CreateVendor(Id(), VendorZ, "Globex LLC", EstonianPostingGroups.Foreign, 30, null, null, "2 Elm St, Austin", VatTreatment: PartyVatTreatment.NonEu),
        new CreateVendor(Id(), VendorE, "Väike OÜ", EstonianPostingGroups.Domestic, 14, "10000004", "EE100000004", "Väike 1, Tartu", VatTreatment: PartyVatTreatment.Domestic),
    ];

    /// <summary>A SERVICES line; the category defaults from the group and the customer's treatment when not named.</summary>
    public static SalesLine Services(decimal quantity, decimal price, string? category = null, string description = "Consulting") =>
        new(description, quantity, price, EstonianPostingGroups.Services, category);

    /// <summary>A GOODS line.</summary>
    public static SalesLine Goods(decimal quantity, decimal price, string? category = null, string description = "Goods") =>
        new(description, quantity, price, EstonianPostingGroups.Goods, category);

    public static PostSalesInvoice Sale(Guid customer, DateOnly postingDate, params SalesLine[] lines) => new(Id(), customer, postingDate, lines);

    public static PostSalesInvoice SaleDated(Guid customer, DateOnly postingDate, DateOnly documentDate, params SalesLine[] lines) =>
        new(Id(), customer, postingDate, lines, DocumentDate: documentDate);

    public static PostSalesCreditMemo SalesCredit(string invoiceNo, DateOnly postingDate, DateOnly? documentDate = null) =>
        new(Id(), invoiceNo, postingDate, documentDate);

    /// <summary>A purchase line to <paramref name="account"/>; the category is named unless <paramref name="productGroup"/> defaults it.</summary>
    public static PurchaseLine Bought(decimal quantity, decimal price, string account = EstonianAccounts.Purchases, string? category = EstonianTaxCategories.Standard, string? productGroup = null, string description = "Paper") =>
        new(description, quantity, price, account, category, null, productGroup);

    public static PostPurchaseInvoice Purchase(Guid vendor, string vendorInvoiceNo, DateOnly documentDate, DateOnly postingDate, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorInvoiceNo, documentDate, postingDate, lines);

    public static PostPurchaseInvoice PurchaseSupplied(Guid vendor, string vendorInvoiceNo, DateOnly supplyDate, DateOnly documentDate, DateOnly postingDate, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorInvoiceNo, documentDate, postingDate, lines, SupplyDate: supplyDate);

    public static PostPurchaseCreditMemo PurchaseCredit(string invoiceNo, DateOnly postingDate, DateOnly? documentDate = null, string? vendorCreditMemoNo = null) =>
        new(Id(), invoiceNo, postingDate, documentDate, vendorCreditMemoNo);

    /// <summary>The November documents of the spec's test data, in posting order (so the numbers are SI-1…SI-6, SC-1, PI-1…PI-5).</summary>
    public static Command[] NovemberDocuments() =>
    [
        Sale(CustomerC, Nov(5), Services(3m, 100.00m), Services(1m, 50.00m, description: "Travel")),
        Sale(CustomerC, Nov(12), Services(1m, 1500.00m), Services(1m, 100.00m, EstonianTaxCategories.Reduced9, "Books")),
        Sale(CustomerD, Nov(20), Services(1m, 900.00m)),
        Sale(CustomerN, Nov(10), Services(3m, 100.00m), Goods(2m, 500.00m)),
        Sale(CustomerX, Nov(18), Goods(1m, 1000.00m), Services(3m, 100.00m)),
        Sale(CustomerC, Nov(25), Services(1m, 200.00m, EstonianTaxCategories.Exempt, "Training")),
        SalesCredit("SI-1", Nov(26)),
        Purchase(VendorV, "A-1001", Nov(3), Nov(5), Bought(2m, 150.00m), Bought(1m, 40.00m, "4100", description: "Courier")),
        Purchase(VendorV, "A-1002", Nov(16), Nov(17), Bought(1m, 900.00m)),
        Purchase(VendorW, "IE-77", Nov(2), Nov(5), Bought(1m, 200.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")),
        PurchaseSupplied(VendorW, "IE-80", Oct(20), Nov(20), Nov(21), Bought(1m, 1000.00m, category: EstonianTaxCategories.ReverseChargeEuGoods, description: "Servers")),
        Purchase(VendorZ, "G-15", Nov(9), Nov(10), Bought(1m, 100.00m, "4100", category: null, productGroup: EstonianPostingGroups.Services, description: "Support")),
    ];

    public static FileTaxReturn File(string returnCode, DateOnly periodStart, string? channel = null, string? expectedHash = null) =>
        new(Id(), returnCode, periodStart, channel, expectedHash);

    public static AmendTaxReturn Amend(string returnCode, DateOnly periodStart, string? channel = null, string? expectedHash = null) =>
        new(Id(), returnCode, periodStart, channel, expectedHash);

    /// <summary>
    /// <see cref="KernelProperties.Check"/> as a person who is signed in, for nobody else may file or amend a return
    /// (#813), then the same checks with <paramref name="amendment"/> between random commands, which on their own amend
    /// a return only now and then. Fails unless returns were filed and amended: without that the property says nothing
    /// about either.
    /// </summary>
    /// <param name="newKernel">Creates a kernel with the modules and givens under test.</param>
    /// <param name="commands">A generator for one command; it files returns too.</param>
    /// <param name="amendment">A filing, a late document of its period and the amendment, each its own plan.</param>
    /// <param name="invariants">Extra checks on the final kernel; they may file and amend themselves, which does not count.</param>
    /// <param name="iterations">How many random sequences to try.</param>
    /// <param name="maxLength">The most plans in a random sequence.</param>
    public static void CheckWithFilings(
        Func<InMemoryKernel> newKernel, Gen<Command> commands, Gen<Command[]> amendment, Action<InMemoryKernel> invariants, long iterations, int maxLength)
    {
        var filed = 0;
        var amended = 0;
        void CountedInvariants(InMemoryKernel kernel)
        {
            filed += kernel.Log.Count(e => e.Event is TaxReturnFiled);
            amended += kernel.Log.Count(e => e.Event is TaxReturnAmended);
            invariants(kernel);
        }

        KernelProperties.Check(newKernel, commands, CountedInvariants, iterations, maxLength, context: _ => DefaultContext);
        Assert.True(filed > 0, "The random commands must file some return.");

        var some = KernelProperties.Sequences(commands, maxLength: 4);
        KernelProperties.CheckSequences(
            newKernel,
            Gen.Select(some, amendment, some, (before, steps, after) => (Command[][])[.. before, .. steps.Select(s => (Command[])[s]), .. after]),
            CountedInvariants,
            iterations: 10,
            context: _ => DefaultContext);
        Assert.True(amended > 0, "Some return must be amended.");
    }

    /// <summary>A kernel with the company, the pack, the parties and <paramref name="more"/>, each executed as its own plan.</summary>
    public static InMemoryKernel NewKernel(IModule[] modules, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()).Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>A core kernel (test definition installed) with the givens and <paramref name="more"/>.</summary>
    public static InMemoryKernel CoreKernel(params Command[] more) => NewKernel(CoreModules(), more);

    /// <summary>A core kernel with the November documents posted.</summary>
    public static InMemoryKernel NovemberKernel(params Command[] more) => CoreKernel([.. NovemberDocuments(), .. more]);

    /// <summary>Executes one command as a plan in <paramref name="context"/> (<see cref="DefaultContext"/> by default); fails unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? DefaultContext, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Executes one command as a plan; returns the result whatever it is.</summary>
    public static ExecutionResult Try(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
        kernel.Execute(context ?? DefaultContext, CommandPlan.Of(command));

    /// <summary>Simulates one command; fails if the simulation changed anything.</summary>
    public static ExecutionResult Simulate(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);
        var result = kernel.Simulate(context ?? DefaultContext, CommandPlan.Of(command));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
        return result;
    }

    public static string StatesJson(InMemoryKernel kernel) =>
        Json(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { s = s.Key.ToString(), v = s.Value.Version, x = s.Value.State }).ToArray());

    /// <summary>The one event of type <typeparamref name="T"/> in a result.</summary>
    public static T OneEvent<T>(ExecutionResult result)
        where T : Event => Assert.Single(result.Events.Select(e => e.Event).OfType<T>());

    /// <summary>The filed return of a <c>vat.file-return</c> result.</summary>
    public static TaxReturnFiled Filed(ExecutionResult result) => OneEvent<TaxReturnFiled>(result);

    /// <summary>The amount of a box of a return; fails if the return has no such box.</summary>
    public static decimal Box(TaxReturn taxReturn, string code) => BoxValue(taxReturn, code).Amount;

    public static TaxReturnBoxValue BoxValue(TaxReturn taxReturn, string code) =>
        taxReturn.Boxes.SingleOrDefault(b => b.Code == code) ?? throw new Xunit.Sdk.XunitException($"The return has no box {code}.");

    public static TaxReturnAnnex Annex(TaxReturn taxReturn, string code) =>
        taxReturn.Annexes.SingleOrDefault(a => a.Code == code) ?? throw new Xunit.Sdk.XunitException($"The return has no annex {code}.");

    /// <summary>The state of a period stream (null when it has no events).</summary>
    public static TaxPeriodState? Period(InMemoryKernel kernel, string returnCode, DateOnly start) =>
        kernel.State<TaxPeriodState>(TaxReturnStreams.Period(Company, returnCode, start));

    /// <summary>The number the result's posted document got (invoice or credit memo, sales or purchase).</summary>
    public static TaxDocumentRef Posted(ExecutionResult result) => result.Events.Select(e => e.Event).Select(e => e switch
    {
        SalesInvoicePosted i => new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, i.No),
        SalesCreditMemoPosted m => new TaxDocumentRef(TaxDocumentKinds.SalesCreditMemo, m.No),
        PurchaseInvoicePosted i => new TaxDocumentRef(TaxDocumentKinds.PurchaseInvoice, i.No),
        PurchaseCreditMemoPosted m => new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, m.No),
        _ => null,
    }).OfType<TaxDocumentRef>().Single();

    /// <summary><c>sha256:</c> and the lowercase hex SHA-256 of the UTF-8 bytes of <paramref name="content"/>.</summary>
    public static string Sha256(string content) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static string Text(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>A context of another kind of actor in the default tenant and company.</summary>
    public static CommandContext As(ActorKind kind) => TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null };
}
