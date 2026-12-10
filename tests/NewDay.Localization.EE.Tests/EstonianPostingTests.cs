namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec V1 and V3 with the Estonian pack: the finance setup gives a sales posting rule everything it
/// needs (receivables, revenue and VAT accounts, the VAT rate on the tax date) and the entry balances.
/// </summary>
public sealed class EstonianPostingTests
{
    private static readonly DateOnly InvoiceDate = new(2026, 11, 5);

    private static PostTestInvoice Invoice(params decimal[] lines) => new(
        Guid.NewGuid(),
        EstonianPostingGroups.Domestic,
        EstonianPostingGroups.Services,
        EstonianTaxCategories.Standard,
        InvoiceDate,
        lines);

    [Fact]
    public void A_domestic_service_of_350_carries_84_vat_at_24_percent_and_balances()
    {
        // V1: DOMESTIC -> receivables 1200; DOMESTIC x SERVICES -> revenue 3000; STANDARD on 5 Nov 2026 -> 24% to 2410.
        EstonianPackTests.WithPack()
            .When(Invoice(350.00m))
            .ThenEvents(new TestInvoicePosted([84.00m]))
            .ThenLines(
                (EstonianAccounts.Receivables, 434.00m),
                (EstonianAccounts.Revenue, -350.00m),
                (EstonianAccounts.VatPayable, -84.00m))
            .ThenLedgerBalances();
    }

    [Fact]
    public void Spec_V1_two_invoice_lines_of_3_times_100_and_1_times_50_post_434_350_and_84()
    {
        // V1 exactly: line 1 is 3 x 100.00 = 300.00 (VAT 72.00), line 2 is 1 x 50.00 (VAT 12.00); quantity
        // times price is the sales module's job, the test invoice takes line amounts. VAT is per line.
        var result = EstonianPackTests.WithPack()
            .When(Invoice(3 * 100.00m, 1 * 50.00m))
            .ThenEvents(new TestInvoicePosted([72.00m, 12.00m]))
            .ThenLedgerBalances();

        var byAccount = result.Executed.JournalEntries.Single().Lines
            .GroupBy(l => l.Account, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount), StringComparer.Ordinal);
        Assert.Equal(3, byAccount.Count);
        Assert.Equal(434.00m, byAccount[EstonianAccounts.Receivables]);
        Assert.Equal(-350.00m, byAccount[EstonianAccounts.Revenue]);
        Assert.Equal(-84.00m, byAccount[EstonianAccounts.VatPayable]);
    }

    [Fact]
    public void Three_lines_of_0_15_carry_0_04_vat_each_and_0_12_in_total()
    {
        // V3: VAT is rounded per line (0.036 -> 0.04), not on the document total (0.108 -> 0.11).
        EstonianPackTests.WithPack()
            .When(Invoice(0.15m, 0.15m, 0.15m))
            .ThenEvents(new TestInvoicePosted([0.04m, 0.04m, 0.04m]))
            .ThenLines(
                (EstonianAccounts.Receivables, 0.57m),
                (EstonianAccounts.Revenue, -0.15m),
                (EstonianAccounts.VatPayable, -0.04m),
                (EstonianAccounts.Revenue, -0.15m),
                (EstonianAccounts.VatPayable, -0.04m),
                (EstonianAccounts.Revenue, -0.15m),
                (EstonianAccounts.VatPayable, -0.04m))
            .ThenLedgerBalances();
    }
}
