using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c>, invariants: for random sequences of product group default changes,
/// customer treatment changes, invoices (lines with and without a category) and credit memos, every posted line's
/// category is its own ?? map(the customer's treatment at posting, the group's default at posting); <c>taxDefault</c>
/// is set exactly when the line named none; refusals are the spec's; simulate equals commit, every entry balances,
/// replay rebuilds identical state and a credit memo carries its invoice's lines. Amended 30 Nov 2026 (#194 item 59):
/// customers X (non-EU business) and P (non-EU private person) join, and a defaulted line mapped outside the scope for
/// a party without a registration or VAT number is refused (decision 12): refuse rather than guess.
/// </summary>
public sealed class VatFromItemPropertyTests
{
    private static readonly Guid CustomerN = VatFromItemTests.CustomerN;

    private static readonly Guid CustomerX = VatFromItemTests.CustomerX;

    private static readonly Guid CustomerP = VatRefuseRatherThanGuessTests.CustomerP;

    private static readonly Guid[] Customers = [CustomerC, CustomerN, CustomerX, CustomerP];

    private static readonly string[] Groups = [EstonianPostingGroups.Services, EstonianPostingGroups.Goods];

    private static readonly string?[] Defaults = [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Press, EstonianTaxCategories.Accommodation, null];

    private static readonly string?[] LineCategories = [null, null, EstonianTaxCategories.Standard, EstonianTaxCategories.Zero];

    /// <summary>The Estonian pack's sales mapping (spec decision 10, T26 with open questions 1 and 3), as the model.</summary>
    private static string? EstonianSalesMap(PartyVatTreatment treatment, string category, string group) =>
        treatment == PartyVatTreatment.Domestic ? category
        : category is not (EstonianTaxCategories.Standard or EstonianTaxCategories.Reduced9 or EstonianTaxCategories.Press) ? null
        : (treatment, group) switch
        {
            (PartyVatTreatment.Eu, EstonianPostingGroups.Services) => EstonianTaxCategories.EuServices,
            (PartyVatTreatment.Eu, EstonianPostingGroups.Goods) => EstonianTaxCategories.EuGoods,
            (PartyVatTreatment.NonEu, EstonianPostingGroups.Services) => EstonianTaxCategories.OutsideScope,
            (PartyVatTreatment.NonEu, EstonianPostingGroups.Goods) => EstonianTaxCategories.Export,
            _ => null,
        };

    private static readonly Gen<Command> DefaultGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Groups), Gen.Int[0, Defaults.Length - 1], (id, group, d) =>
            (Command)new UpdateProductPostingGroup(id, group, DefaultTaxCategory: Defaults[d] is { } c ? Optional.Of(c) : Optional.Clear<string?>()));

    private static readonly Gen<Command> TreatmentGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.OneOf(PartyVatTreatment.Domestic, PartyVatTreatment.Eu, PartyVatTreatment.NonEu), (id, customer, treatment) =>
            (Command)new UpdateCustomer(id, customer, VatTreatment: treatment));

    private static readonly Gen<SalesLine> LineGen =
        Gen.Select(Gen.OneOf(Groups), Gen.Int[0, LineCategories.Length - 1], Gen.Int[1, 5], (group, c, qty) =>
            new SalesLine("Line", qty, 100.00m, group, LineCategories[c]));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), LineGen.Array[1, 3], Gen.Int[1, 30], (id, customer, lines, day) =>
            (Command)new PostSalesInvoice(id, customer, new DateOnly(2026, 11, day), lines));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 5], Gen.Int[1, 30], (id, invoice, day) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), new DateOnly(2026, 11, day)));

    private static InMemoryKernel NewVatKernel() =>
        NewKernel(null, NewCustomer(), VatFromItemTests.NewCustomerN(), VatFromItemTests.NewCustomerX(), VatRefuseRatherThanGuessTests.NewCustomerP());

    /// <summary>A treatment as the model sees it; every customer here was created with one (spec decision 5).</summary>
    private static PartyVatTreatment TreatmentOf(CustomerState state) =>
        (PartyVatTreatment?)state.VatTreatment ?? throw new Xunit.Sdk.XunitException("Every customer of this test states a treatment.");

    /// <summary>Spec decision 12: a party with a registration or a VAT number is a business.</summary>
    private static bool IsBusiness(CustomerState state) => !string.IsNullOrWhiteSpace(state.RegistrationNumber) || !string.IsNullOrWhiteSpace(state.VatNumber);

    [Fact]
    public void Every_posted_line_category_is_its_own_or_the_mapped_default_at_posting()
    {
        // [INVARIANT] One command per plan against a model read from the kernel just before each invoice.
        Gen.OneOf(DefaultGen, TreatmentGen, InvoiceGen, InvoiceGen, InvoiceGen).Array[1, 15].Sample(
            commands =>
            {
                var kernel = NewVatKernel();
                foreach (var command in commands)
                {
                    if (command is not PostSalesInvoice invoice)
                    {
                        kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                        continue;
                    }

                    var customer = kernel.State<CustomerState>(SalesStreams.Customer(Company, invoice.CustomerId))!;
                    var treatment = TreatmentOf(customer);
                    var expected = invoice.Lines.Select((line, i) =>
                    {
                        if (line.TaxCategory is { } own)
                        {
                            return (Category: own, Default: (TaxCategoryDefault?)null, Error: (string?)null, Index: i);
                        }

                        var groupDefault = kernel.State<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(Company, line.ProductGroup))!.DefaultTaxCategory;
                        if (groupDefault is null)
                        {
                            return (null!, null, FinanceErrors.TaxNoDefaultCategory, i);
                        }

                        var mapped = EstonianSalesMap(treatment, groupDefault, line.ProductGroup);
                        if (mapped is null)
                        {
                            return (null!, null, FinanceErrors.TaxNoTreatmentMapping, i);
                        }

                        // Decision 12: OUTSIDE-SCOPE (treatment outside the scope) only for a business.
                        return mapped == EstonianTaxCategories.OutsideScope && !IsBusiness(customer)
                            ? (null!, null, VatRefuseRatherThanGuessTests.BusinessPartyRequired, i)
                            : (mapped, new TaxCategoryDefault(line.ProductGroup, groupDefault, treatment), null, i);
                    }).ToArray();

                    var plan = CommandPlan.Of(invoice);
                    var simulated = kernel.Simulate(TestContexts.Default, plan);
                    var result = kernel.Execute(TestContexts.Default, plan);
                    Assert.Equal(Json(result.Errors), Json(simulated.Errors));
                    var errors = expected.Where(e => e.Error is not null).ToArray();
                    if (errors.Length > 0)
                    {
                        // Refuse rather than guess: exactly the expected error on each unresolvable line's category,
                        // none on a line that resolves, and nothing committed.
                        Assert.False(result.Committed, "An invoice with an unresolvable line must be refused.");
                        Assert.Equal(
                            errors.Select(e => (FormattableString.Invariant($"lines[{e.Index}].taxCategory"), e.Error!)).Order().ToArray(),
                            result.Errors.Where(x => x.Field?.EndsWith(".taxCategory", StringComparison.Ordinal) == true).Select(x => (x.Field!, x.Code)).Order().ToArray());
                        continue;
                    }

                    Assert.True(result.Committed, "A resolvable invoice must post: " + Json(result.Errors));
                    Assert.Equal(
                        Json(Assert.Single(simulated.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Lines),
                        Json(Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Lines));
                    var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                    Assert.Equal(
                        Json(expected.Select(e => new { e.Category, e.Default }).ToArray()),
                        Json(posted.Lines.Select(l => new { Category = l.TaxCategory, Default = l.TaxDefault }).ToArray()));
                }
            },
            iter: 60,
            threads: 1);
    }

    [Fact]
    public void Simulate_equals_commit_entries_balance_replay_is_identical_and_credit_memos_copy_their_invoices_lines()
    {
        // [INVARIANT] Plans of up to three commands, so a default change and an invoice may share a plan (T15).
        KernelProperties.Check(
            NewVatKernel,
            Gen.OneOf(DefaultGen, TreatmentGen, InvoiceGen, InvoiceGen, CreditMemoGen),
            kernel =>
            {
                foreach (var memo in kernel.Log.Select(e => e.Event).OfType<SalesCreditMemoPosted>())
                {
                    var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, memo.InvoiceNo!))!.Invoice;
                    Assert.Equal(Json(invoice.Lines), Json(memo.Lines));
                }

                foreach (var line in kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>().SelectMany(i => i.Lines))
                {
                    if (line.TaxDefault is { } d)
                    {
                        Assert.Equal(line.ProductGroup, d.ProductGroup);
                        Assert.Equal(EstonianSalesMap(d.Treatment, d.DefaultCategory, d.ProductGroup), line.TaxCategory);
                    }
                }

                // Decision 12: no posted line of the private person P was defaulted to OUTSIDE-SCOPE.
                foreach (var invoice in kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>().Where(i => i.CustomerId == CustomerP))
                {
                    Assert.DoesNotContain(invoice.Lines, l => l.TaxDefault is not null && l.TaxCategory == EstonianTaxCategories.OutsideScope);
                }
            },
            iterations: 40,
            maxLength: 10);
    }
}
