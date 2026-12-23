using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md erratum #909: the shipped providers of the guarded slots keep what a module before them
/// reported, so the guard (<see cref="ChainedSlotGuardTests"/>) does not refuse a command because of one of ours. But for the four kinds
/// of person the books are empty here: about a filed period and a member of the company the one module that owns them answers alone.
/// </summary>
public sealed class ShippedProvidersKeepTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static readonly TypedError Error = new("test.reported", "Reported by a module before ours.", "lines[0]");

    private static readonly PersonalDataSubject Customer = new("customer", new Guid("11111111-1111-1111-1111-111111111111"));

    private static readonly PersonalDataSubject Linked = new("contact", new Guid("22222222-2222-2222-2222-222222222222"));

    /// <summary>Reports one thing in every guarded slot; registered before every shipped module. One of the slots takes only the host's modules.</summary>
    private sealed class First : IHostModule
    {
        public string Name => "first";

        public void Register(IModuleBuilder builder) => builder
            .Provide(PeriodSlots.CloseBlockers, new Reports<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>([new CloseBlocker(CloseBlockerSeverity.Hard, "here", Error)]))
            .Provide(FinanceSlots.AccountUses, new Reports<CompanyId, IReadOnlyList<AccountUse>>([new AccountUse("1", "use", "first", NoDirectPosting: true)]))
            .Provide(PartySlots.Numbers, new Reports<PartyNumbersRequest, IReadOnlyList<PartyNumberProblem>>([new PartyNumberProblem(PartyNumber.VatNumber, Error.Code, "Refused.", "test")]))
            .Provide(TaxReturnSlots.PeriodStatus, new Reports<TaxPeriodStatusRequest, TaxPeriodStatus>(TaxPeriodStatus.Amended))
            .Provide(PersonalDataSlots.Subjects, new Reports<PersonalDataSubject, PersonalDataSubjectFacts?>(new PersonalDataSubjectFacts(true, [Linked])))
            .Provide(KernelSlots.CompanyMember, new Reports<CompanyMemberRequest, CompanyMembership?>(new CompanyMembership("p", MembershipStatus.Revoked)))
            .Provide(InventorySlots.DocumentSources, new Reports<StockDocumentSourceRequest, string?>("first.reverse"))
            .Provide(PurchasingSlots.ReceiptMatch, new Reports<ReceiptMatchRequest, ReceiptMatchAnswer?>(new ReceiptMatchAnswer([], [Error])))
            .Provide(SalesSlots.ShipmentMatch, new Reports<ShipmentMatchRequest, ShipmentMatchAnswer?>(new ShipmentMatchAnswer([], [Error])))
            .Provide(OrderSlots.SubcontractLink, new Reports<SubcontractLinkRequest, SubcontractLinkAnswer?>(new SubcontractLinkAnswer([], [Error])));
    }

    private sealed class Reports<TRequest, TResult>(TResult answer) : IChainedProvider<TRequest, TResult>
    {
        public TResult Provide(TRequest request, TResult previous, IReadContext reads) => answer;
    }

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build([new First(), .. global::NewDay.Server.Distribution.Modules()]));

    private static readonly Lazy<InMemoryKernel> Shipped = new(() => new InMemoryKernel(Catalog.Value));

    private static Task<TResult> AskAsync<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request, InMemoryKernel? kernel = null) =>
        (kernel ?? Shipped.Value).ReadCommittedAsync(TestContexts.Default, reads => reads.Provide(slot, request), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Every_shipped_provider_of_a_guarded_slot_keeps_what_was_reported_before_it()
    {
        // [SCENARIO] Erratum #909: asking fails with kernel.provider-dropped-answer, naming the module, when one of ours drops it.
        Assert.Contains(await AskAsync(PeriodSlots.CloseBlockers, new CloseBlockersRequest(Company, Nov1, Nov30)), b => b.Error == Error && b.Severity == CloseBlockerSeverity.Hard);
        Assert.Contains(await AskAsync(FinanceSlots.AccountUses, Company), u => u is { Owner: "first", NoDirectPosting: true });
        Assert.Contains(await AskAsync(PartySlots.Numbers, new PartyNumbersRequest(Company, "customer", "EE", "1", "1")), p => p.Code == Error.Code);
        Assert.Equal(TaxPeriodStatus.Amended, await AskAsync(TaxReturnSlots.PeriodStatus, new TaxPeriodStatusRequest(Company, "test", Nov1)));
        Assert.Contains(Linked, (await AskAsync(PersonalDataSlots.Subjects, Customer))!.Linked);
        Assert.Equal(MembershipStatus.Revoked, (await AskAsync(KernelSlots.CompanyMember, new CompanyMemberRequest(Company, "p")))!.Status);
        Assert.Equal("first.reverse", await AskAsync(InventorySlots.DocumentSources, new StockDocumentSourceRequest(Company, "D-1")));
        Assert.Equal([Error], (await AskAsync(PurchasingSlots.ReceiptMatch, new ReceiptMatchRequest(Guid.NewGuid(), "EUR", [])))!.Errors);
        Assert.Equal([Error], (await AskAsync(SalesSlots.ShipmentMatch, new ShipmentMatchRequest(Guid.NewGuid(), "EUR", [])))!.Errors);
        Assert.Equal([Error], (await AskAsync(OrderSlots.SubcontractLink, new SubcontractLinkRequest(Guid.NewGuid(), SubcontractLinkPurpose.OrderLines, Nov1, [])))!.Errors);
    }

    [Fact]
    public async Task What_a_module_of_ours_holds_about_a_person_adds_to_what_was_reported_before_it()
    {
        // [SCENARIO] Erratum #909: ours says of the first three that they are companies, and of none that it is linked to another.
        var id = Customer.Id;
        var kernel = new InMemoryKernel(Catalog.Value)
            .SeedRecord(SalesStreams.Customer(Company, id), new CustomerState(id, "Acme", "domestic", 14, "1", "1", null, 1))
            .SeedRecord(PurchaseStreams.Vendor(Company, id), new VendorState(id, "Acme", "domestic", 14, "1", "1", null, [], null, 1))
            .SeedRecord(CrmStreams.Contact(Company, id), new ContactState(id, ContactKind.Company, "Acme", null, null, null, null, "1", null, [], 1))
            .SeedRecord(ProjectStreams.Resource(Company, id), new ResourceState(id, "Alice", "calendar", null, false, [], 1));

        foreach (var kind in new[] { "customer", "vendor", "contact", "resource" })
        {
            var facts = await AskAsync(PersonalDataSlots.Subjects, new PersonalDataSubject(kind, id), kernel);

            Assert.True(facts!.NaturalPerson, kind);
            Assert.Equal([Linked], facts.Linked);
        }
    }
}
