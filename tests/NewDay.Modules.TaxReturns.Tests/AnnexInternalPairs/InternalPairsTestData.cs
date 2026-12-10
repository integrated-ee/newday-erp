using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.AnnexInternalPairs;

/// <summary>
/// The givens of docs/specs/annex-internal-pairs.md (#435): the November case (SI-1 to D, SI-2 to C credited by SC-1 and
/// marked an internal correction, SI-3 to C issued as MA2600040), the mark commands, the issuing modules (documents and
/// e-invoicing), and the core definition PAIRS (TEST whose annexes leave marked pairs out), compared with TEST.
/// </summary>
public static class InternalPairsTestData
{
    public const string InfA = KmdReturn.SalesAnnex;

    public const string InfB = KmdReturn.PurchasesAnnex;

    public const string TestA = "TEST-A";

    public const string TestB = "TEST-B";

    /// <summary>The company's IBAN (as in the e-invoicing givens).</summary>
    public const string Iban = "EE382200221020145685";

    public const string Bic = "LHVBEE22";

    public static TaxDocumentRef SalesInvoice(string no) => new(TaxDocumentKinds.SalesInvoice, no);

    public static TaxDocumentRef SalesCreditMemo(string no) => new(TaxDocumentKinds.SalesCreditMemo, no);

    public static TaxDocumentRef PurchaseInvoice(string no) => new(TaxDocumentKinds.PurchaseInvoice, no);

    public static TaxDocumentRef PurchaseCreditMemo(string no) => new(TaxDocumentKinds.PurchaseCreditMemo, no);

    public static MarkSalesInternalCorrection Mark(string creditMemoNo) => new(Id(), creditMemoNo);

    public static UnmarkSalesInternalCorrection Unmark(string creditMemoNo) => new(Id(), creditMemoNo);

    public static MarkPurchaseInternalCorrection MarkPurchase(string creditMemoNo) => new(Id(), creditMemoNo);

    public static UnmarkPurchaseInternalCorrection UnmarkPurchase(string creditMemoNo) => new(Id(), creditMemoNo);

    /// <summary>
    /// The November case of the spec's test data, in posting order: SI-1 to D (2 Nov, 900.00), SI-2 to C (3 Nov,
    /// 3000.00), SC-1 credits SI-2 (30 Nov), SI-3 to C (3 Nov, 3000.00) issued as MA2600040; then SC-1 marked unless
    /// <paramref name="marked"/> is false.
    /// </summary>
    public static Command[] NovemberCase(bool marked = true) =>
    [
        Sale(CustomerD, Nov(2), Services(1m, 900.00m)),
        Sale(CustomerC, Nov(3), Services(1m, 3000.00m)),
        SalesCredit("SI-2", Nov(30)),
        Issued(CustomerC, Nov(3), "MA2600040", Services(1m, 3000.00m)),
        .. marked ? new Command[] { Mark("SC-1") } : [],
    ];

    /// <summary>
    /// Finance, sales, payments, purchasing, banking, documents, e-invoicing, tax returns and the EU and Estonian packs,
    /// plus <paramref name="more"/>: a company that can send its documents (e-invoice and email).
    /// </summary>
    public static IModule[] IssuingModules(params IModule[] more) =>
    [
        new FinanceModule(), new SalesModule(), new PaymentsModule(), new PurchasingModule(), new BankModule(), new DocumentsModule(),
        new EInvoicingModule(), new TaxReturnsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), .. more,
    ];

    /// <summary>The seller details e-invoices and emails need (e-invoicing givens): bank account LHV, Estonian document profile, company details.</summary>
    public static Command[] SellerDetails() =>
    [
        new CreateBankAccount(Id(), "LHV", "LHV Pank", Iban, EstonianAccounts.Bank, null, Bic),
        new SetCompanyDocumentProfile(Id(), DocumentLanguages.Et),
        new SetCompanyDetails(Id(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", PostalCode: "10117", City: "Tallinn"), "arved@demo.ee", "+372 600 0000", "demo.ee", [Iban]),
    ];

    /// <summary><c>e-invoice.set-up</c> through the Estonian operator in e-arve 1.2.</summary>
    public static SetUpEInvoicing EInvoicingSetUp(bool autoSend) => new(Id(), EstonianOperator.ChannelCode, EArveFormat.FormatCode, autoSend);

    /// <summary>A person signed in now by the kernel's clock (seller and bank changes need a recent sign-in).</summary>
    public static CommandContext SignedIn(InMemoryKernel kernel) => TestContexts.Default with { SignedInAt = kernel.UtcNow };

    /// <summary>
    /// A kernel of <paramref name="modules"/> with the company, the pack, the parties (and P), the seller details and then
    /// <paramref name="more"/>, each as its own plan by a person signed in now.
    /// </summary>
    public static InMemoryKernel IssuingKernel(IModule[] modules, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()).Append(NewP()).Concat(SellerDetails()).Concat(more))
        {
            Run(kernel, command, SignedIn(kernel));
        }

        return kernel;
    }

    /// <summary>A core issuing kernel: TEST and PAIRS installed.</summary>
    public static InMemoryKernel CoreIssuingKernel(params Command[] more) =>
        IssuingKernel(IssuingModules(new TestReturnModule(), new PairsReturnModule()), more);

    /// <summary>A core kernel (no documents or e-invoicing) with TEST and PAIRS, the givens, P and <paramref name="more"/>.</summary>
    public static InMemoryKernel PairsKernel(params Command[] more) =>
        NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), new PairsReturnModule()), [NewP(), .. more]);

    /// <summary>The Estonian company (KMD and VD, no test definition) with the givens and <paramref name="more"/>.</summary>
    public static InMemoryKernel KmdKernel(params Command[] more) => NewKernel(TaxReturnTestData.Modules(), more);

    /// <summary>The return of an open period as filing would compute it now (a simulated <c>vat.file-return</c>).</summary>
    public static TaxReturn Live(InMemoryKernel kernel, string returnCode, DateOnly periodStart) =>
        Filed(Simulate(kernel, File(returnCode, periodStart))).Return;

    /// <summary>The document groups an annex records as left out, in order.</summary>
    public static TaxDocumentRef[][] OmittedDocuments(TaxReturnAnnex annex) =>
        [.. (annex.Omitted ?? []).Select(o => o.Documents.ToArray())];

    /// <summary>
    /// Refused with exactly one error <paramref name="code"/> on <paramref name="field"/> (and <paramref name="args"/>
    /// among its args), simulated and executed alike, and nothing written.
    /// </summary>
    public static TypedError AssertRefused(InMemoryKernel kernel, Command command, string code, string field, params (string Name, string Value)[] args)
    {
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var executed = Try(kernel, command);

        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused {code}.");
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        var error = Assert.Single(executed.Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
        foreach (var (name, value) in args)
        {
            Assert.Equal(value, error.Args?.GetValueOrDefault(name));
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
        return error;
    }

    /// <summary>
    /// The core comparison of the spec's section 3: PAIRS on the same books as TEST. Every box (amount and sources) is
    /// equal; PAIRS' rows are TEST's rows without the rows of <paramref name="pairs"/>' documents; PAIRS' <c>omitted</c>
    /// names exactly <paramref name="pairs"/> (null when none) with the rule <c>internal-correction</c>, the documents
    /// invoice first, and TEST's rows of the two documents (invoice first) when TEST lists them, else null.
    /// </summary>
    public static void AssertOmits(TaxReturn pairsReturn, TaxReturn testReturn, params (TaxDocumentRef Invoice, TaxDocumentRef CreditMemo)[] pairs)
    {
        Assert.Equal(
            Json(testReturn.Boxes.Select(b => new { b.Code, b.Amount, b.Sources })),
            Json(pairsReturn.Boxes.Select(b => new { b.Code, b.Amount, b.Sources })));

        foreach (var (pairsCode, testCode, invoiceKind) in new[]
        {
            (PairsReturnModule.SalesAnnex, TestA, TaxDocumentKinds.SalesInvoice),
            (PairsReturnModule.PurchasesAnnex, TestB, TaxDocumentKinds.PurchaseInvoice),
        })
        {
            var test = Annex(testReturn, testCode);
            var annex = Annex(pairsReturn, pairsCode);
            Assert.Null(test.Omitted);

            var mine = pairs.Where(p => p.Invoice.Kind == invoiceKind).ToArray();
            var left = mine.SelectMany(p => new[] { p.Invoice, p.CreditMemo }).ToHashSet();
            Assert.Equal(Json(test.Rows.Where(r => !left.Contains(new TaxDocumentRef(r.DocumentKind, r.DocumentNo)))), Json(annex.Rows));

            if (mine.Length == 0)
            {
                Assert.Null(annex.Omitted);
                continue;
            }

            Assert.NotNull(annex.Omitted);
            var expected = mine.Select(p =>
            {
                var rows = test.Rows.Where(r => Is(r, p.Invoice)).Concat(test.Rows.Where(r => Is(r, p.CreditMemo))).ToArray();
                return Json(new TaxReturnAnnexOmission(TaxReturnOmissionRules.InternalCorrection, [p.Invoice, p.CreditMemo], rows.Length == 0 ? null : rows));
            });
            Assert.Equal(expected.Order(StringComparer.Ordinal), annex.Omitted.Select(o => Json(o)).Order(StringComparer.Ordinal));
        }
    }

    /// <summary>PAIRS lists everything TEST lists: equal boxes, equal rows, nothing omitted.</summary>
    public static void AssertListsAll(TaxReturn pairsReturn, TaxReturn testReturn) => AssertOmits(pairsReturn, testReturn);

    private static bool Is(TaxReturnAnnexRow row, TaxDocumentRef document) => row.DocumentKind == document.Kind && row.DocumentNo == document.No;
}

/// <summary>
/// The test definition PAIRS: TEST (spec slice-3/tax-returns §1) whose annexes PAIRS-A (sales) and PAIRS-B (purchases)
/// leave marked internal pairs out (<see cref="TaxReturnInternalPairs.Omit"/>): the core rule of annex-internal-pairs
/// without any localization. Uses TEST's format, so <see cref="TestReturnModule"/> must be installed too.
/// </summary>
public sealed class PairsReturnModule : IModule
{
    public const string Code = "PAIRS";

    public const string SalesAnnex = "PAIRS-A";

    public const string PurchasesAnnex = "PAIRS-B";

    public string Name => "pairs-returns";

    public static TaxReturnDefinition Definition { get; } = TestReturnModule.Definition with
    {
        Code = Code,
        Annexes =
        [
            TestReturnModule.Definition.Annexes[0] with { Code = SalesAnnex, InternalPairs = TaxReturnInternalPairs.Omit },
            TestReturnModule.Definition.Annexes[1] with { Code = PurchasesAnnex, InternalPairs = TaxReturnInternalPairs.Omit },
        ],
    };

    public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, new Definitions());

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            [.. previous, Definition];
    }
}
