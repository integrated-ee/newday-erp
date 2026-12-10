using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia;

/// <summary>
/// The late purchase rule of spec slice-3/tax-returns K27–K27e (#194 item 84, 81c, narrowed by the orchestrator after
/// review) over random purchase invoices: KMD October is filed and November is not; every invoice is dated in October
/// and posted in November. Every line except reverse charge (normal, zero-rated, exempt, outside the scope) is reported
/// on its posting date and raises nothing; every reverse-charge line keeps its tax point in October; October's late
/// documents are exactly the invoices with a reverse-charge line. <see cref="KernelProperties.Check"/> also proves simulate equals execute and replay.
/// </summary>
public sealed class LatePurchasePropertyTests
{
    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorZ];

    private static readonly decimal[] Prices = [0.15m, 99.99m, 1000.00m, 1234.56m];

    private static readonly string?[] Categories =
    [
        null, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods,
        EstonianTaxCategories.Zero, EstonianTaxCategories.Exempt, EstonianTaxCategories.OutsideScope,
    ];

    private static readonly Gen<PurchaseLine> LineGen =
        Gen.Select(Gen.OneOf(Prices), Gen.OneOf(Categories), (price, category) =>
            Bought(1m, price, category == EstonianTaxCategories.ReverseChargePurchase ? "4100" : EstonianAccounts.Purchases, category, category is null ? EstonianPostingGroups.Services : null));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.Int[1, 31], Gen.Int[1, 30], LineGen.Array[1, 2], (id, vendor, dated, posted, lines) =>
            (Command)new PostPurchaseInvoice(id, vendor, "L-" + id.ToString("N")[..8], Oct(dated), Nov(posted), lines));

    [Fact]
    public void Only_reverse_charge_lines_stay_at_their_tax_point_and_raise_the_amendment() =>
        KernelProperties.Check(() => NewKernel(TaxReturnTestData.Modules(), File(Kmd, October)), InvoiceGen, Invariants, iterations: 40, maxLength: 6);

    private static void Invariants(InMemoryKernel kernel)
    {
        var invoices = kernel.Log.Select(r => r.Event).OfType<PurchaseInvoicePosted>().ToArray();
        foreach (var invoice in invoices)
        {
            foreach (var line in invoice.TaxLines)
            {
                if (line.Treatment == TaxTreatment.ReverseCharge)
                {
                    // [INVARIANT] Self-assessed VAT is due at the §11 tax point (here the invoice date) whether or not the invoice arrived.
                    Assert.True(line.TaxDate == invoice.DocumentDate, $"{invoice.No} {line.Category}: a reverse-charge line dated {invoice.DocumentDate} posted {invoice.PostingDate} has tax date {line.TaxDate}.");
                }
                else
                {
                    // [INVARIANT] KMS §31(9) for input VAT; zero-rated, exempt and outside-scope lines follow so a mixed invoice
                    // raises no false amendment: every other line of an invoice arriving after October was filed goes to November.
                    Assert.True(line.TaxDate == invoice.PostingDate, $"{invoice.No} {line.Category} ({line.Treatment}): a line dated {invoice.DocumentDate} posted {invoice.PostingDate} has tax date {line.TaxDate}.");
                }
            }
        }

        // [INVARIANT] October's amendment is due for exactly the invoices with a reverse-charge line; nothing else is due.
        var expected = invoices
            .Where(i => i.TaxLines.Any(t => t.Treatment == TaxTreatment.ReverseCharge))
            .Select(i => new TaxDocumentRef(TaxDocumentKinds.PurchaseInvoice, i.No))
            .ToHashSet();
        var due = kernel.Log.Select(r => r.Event).OfType<TaxReturnAmendmentDue>().ToArray();
        Assert.All(due, d => Assert.Equal((Kmd, October), (d.ReturnCode, d.PeriodStart)));
        Assert.Equal(expected, due.Select(d => d.Document).ToHashSet());
        Assert.Equal(expected, Period(kernel, Kmd, October)!.LateDocuments.ToHashSet());
    }
}
