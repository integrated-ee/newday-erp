using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// The givens of docs/specs/issued-numbers-and-annex-warnings.md (#409, #410) on top of the tax-returns test data:
/// customer F "Foxtrot Net OÜ" without numbers, its November invoices of 4774.00 and 2604.00, customer P (a natural
/// person), vendor G without numbers, C's migrated invoice issued as MA2600040, and the test definition CONF (TEST with
/// annexes that need a missing identifier confirmed).
/// </summary>
public static class IssuedNumbersTestData
{
    public static readonly Guid CustomerF = new("00000000-0000-4000-8000-0000000c4001");

    public static readonly Guid CustomerP = new("00000000-0000-4000-8000-0000000c4002");

    public static readonly Guid VendorG = new("00000000-0000-4000-8000-0000000f4001");

    public const string Foxtrot = "Foxtrot Net OÜ";

    public const string Maasikas = "Mari Maasikas";

    public const string GarageTools = "Garage Tools OÜ";

    /// <summary>
    /// The confirm key of a partner without a registration number: <c>{annex}:p:{party kind}:{party id}</c> (#409 review m2:
    /// the key is the partner key the annex groups by).
    /// </summary>
    public static string Key(string annex, string kind, Guid id) => $"{annex}:p:{kind}:{id:D}";

    /// <summary>
    /// The confirm key of a group with a registration number (that does not match): <c>{annex}:r:{kind}:{id}</c>, id the
    /// lowest partner id (ordinal string order of the <c>D</c> form) among the partners of the group's documents (decision
    /// 9). No registration number, nor a hash of one, is ever in a key.
    /// </summary>
    public static string RegKey(string annex, string kind, params Guid[] partners) =>
        $"{annex}:r:{kind}:{partners.Select(p => p.ToString("D")).Order(StringComparer.Ordinal).First()}";

    public static string FKey(string annex = KmdReturn.SalesAnnex) => Key(annex, "customer", CustomerF);

    public static string GKey(string annex = KmdReturn.PurchasesAnnex) => Key(annex, "vendor", VendorG);

    /// <summary>Customer F: domestic, no registration or VAT number; <paramref name="naturalPerson"/> as given (not set by default).</summary>
    public static CreateCustomer NewF(string? registrationNumber = null, bool? naturalPerson = null) =>
        new(Id(), CustomerF, Foxtrot, EstonianPostingGroups.Domestic, 14, registrationNumber, null, "Pärnu mnt 1, Tallinn", PartyVatTreatment.Domestic, NaturalPerson: naturalPerson);

    /// <summary>Customer P: a natural person without numbers.</summary>
    public static CreateCustomer NewP() =>
        new(Id(), CustomerP, Maasikas, EstonianPostingGroups.Domestic, 14, null, null, "Tamme 3, Tartu", PartyVatTreatment.Domestic, NaturalPerson: true);

    /// <summary>Vendor G: domestic, no numbers, natural person not set.</summary>
    public static CreateVendor NewG() =>
        new(Id(), VendorG, GarageTools, EstonianPostingGroups.Domestic, 14, null, null, "Peterburi tee 9, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>F's November (spec test data): 1 × 4774.00 dated 12 Nov and 1 × 2604.00 dated 19 Nov, both SERVICES at 24 %.</summary>
    public static Command[] FNovember() =>
    [
        Sale(CustomerF, Nov(12), Services(1m, 4774.00m)),
        Sale(CustomerF, Nov(19), Services(1m, 2604.00m)),
    ];

    /// <summary>An invoice to <paramref name="customer"/> issued elsewhere under <paramref name="issuedNo"/>.</summary>
    public static PostSalesInvoice Issued(Guid customer, DateOnly postingDate, string issuedNo, params SalesLine[] lines) =>
        Sale(customer, postingDate, lines) with { IssuedNo = issuedNo };

    /// <summary><c>vat.file-return</c> confirming <paramref name="keys"/>.</summary>
    public static FileTaxReturn FileConfirming(string returnCode, DateOnly periodStart, string? expectedHash, params string[] keys) =>
        File(returnCode, periodStart, expectedHash: expectedHash) with { ConfirmedWarnings = keys };

    /// <summary><c>vat.amend-return</c> confirming <paramref name="keys"/>.</summary>
    public static AmendTaxReturn AmendConfirming(string returnCode, DateOnly periodStart, params string[] keys) =>
        Amend(returnCode, periodStart) with { ConfirmedWarnings = keys };

    /// <summary>The <c>vat.annex-identifier-missing</c> warnings of a list, in order.</summary>
    public static TypedError[] Missing(IEnumerable<TypedError> warnings) =>
        [.. warnings.Where(w => w.Code == TaxReturnErrors.AnnexIdentifierMissing)];

    /// <summary>An error's args as canonical JSON (sorted by name), for exact comparison.</summary>
    public static string ArgsJson(TypedError error) => Json(error.Args ?? new Dictionary<string, string>());

    public static string ExpectedArgs(params (string Name, string Value)[] args) =>
        Json(args.OrderBy(a => a.Name, StringComparer.Ordinal).ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal));

    /// <summary>The number of customer <paramref name="id"/>'s record now, or null without one (command-warnings.md section 7).</summary>
    public static string? CustomerNo(InMemoryKernel kernel, Guid id) => kernel.State<CustomerState>(SalesStreams.Customer(Company, id))?.Number;

    /// <summary>The number of vendor <paramref name="id"/>'s record now, or null without one.</summary>
    public static string? VendorNo(InMemoryKernel kernel, Guid id) => kernel.State<VendorState>(PurchaseStreams.Vendor(Company, id))?.Number;

    /// <summary>
    /// The party args an annex warning names its party by (docs/specs/command-warnings.md section 7, #324):
    /// <c>partyKind</c>, <c>partyId</c> and <c>partyNumber</c>, the last left out when the party has no number. Never a name.
    /// </summary>
    public static (string Name, string Value)[] PartyArgs(string kind, Guid id, string? number) =>
        number is null
            ? [("partyKind", kind), ("partyId", id.ToString("D"))]
            : [("partyKind", kind), ("partyId", id.ToString("D")), ("partyNumber", number)];

    /// <summary><see cref="PartyArgs(string, Guid, string?)"/> with the number read from the party's record in <paramref name="kernel"/>.</summary>
    public static (string Name, string Value)[] PartyArgs(InMemoryKernel kernel, string kind, Guid id) =>
        PartyArgs(kind, id, kind == "vendor" ? VendorNo(kernel, id) : CustomerNo(kernel, id));

    /// <summary>The number the result's posted sales invoice got.</summary>
    public static string InvoiceNo(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).No;

    /// <summary>The number the result's posted purchase invoice got.</summary>
    public static string PurchaseNo(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>()).No;
}

/// <summary>
/// The test definition CONF: TEST (spec slice-3/tax-returns §1) whose annexes CONF-A (sales) and CONF-B (purchases) need a
/// missing identifier confirmed (<see cref="TaxReturnMissingIdentifier.Confirm"/>): the core rule of decisions 8–10 without
/// any localization. Uses TEST's format <c>test-json</c>, so <see cref="TestReturnModule"/> must be installed too.
/// </summary>
public sealed class ConfirmReturnModule : IModule
{
    public const string Code = "CONF";

    public const string SalesAnnex = "CONF-A";

    public const string PurchasesAnnex = "CONF-B";

    public string Name => "confirm-returns";

    public static TaxReturnDefinition Definition { get; } = TestReturnModule.Definition with
    {
        Code = Code,
        Annexes =
        [
            TestReturnModule.Definition.Annexes[0] with { Code = SalesAnnex, MissingIdentifier = TaxReturnMissingIdentifier.Confirm },
            TestReturnModule.Definition.Annexes[1] with { Code = PurchasesAnnex, MissingIdentifier = TaxReturnMissingIdentifier.Confirm },
        ],
    };

    public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, new Definitions());

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            [.. previous, Definition];
    }
}
