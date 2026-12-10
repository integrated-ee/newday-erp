using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §7 (BW75–BW78): a bank entry posted to an account with a VAT category is a purchase
/// document of kind <c>bank-posting</c> for the VAT return, without a party; its reversal counts negative on the
/// reversal's date; the VAT it booked is what a settlement clears.
/// </summary>
public sealed class BankPostingTaxLinesTests
{
    private static readonly Guid EntryId = new("00000000-0000-4000-8000-0000000b0001");
    private static readonly DateOnly Nov15 = new(2026, 11, 15);
    private static readonly DateOnly Nov20 = new(2026, 11, 20);
    private static readonly DateOnly Dec1 = new(2026, 12, 1);

    private static readonly StreamId Stream = StreamId.For("bank.entry", "c:" + EntryId.ToString("D"));

    private static PostedBankEntryTaxLine Standard(DateOnly date) => new("STANDARD", TaxTreatment.Normal, 24m, date, 10.00m, 2.40m, 10.00m, 2.40m, "1310", null);

    /// <summary>BW3: M1 −12.40 to 4100 at STANDARD on 15 Nov.</summary>
    private static BankEntryPostedToAccount M1() => new(
        EntryId, "BP-1", Nov15, "LHV", "1020", -12.40m, "EUR", 1m, null,
        [new PostedBankEntryLine("4100", -12.40m, -10.00m, -2.40m, "STANDARD", 24m, null, null)],
        [Standard(Nov15)]);

    [Fact]
    public void BW75_a_card_purchase_with_vat_is_a_purchase_line_of_the_return()
    {
        // [SCENARIO] BW75
        var line = Assert.Single(TaxReturnLines.From(Stream, M1()));

        Assert.Equal(
            new TaxReturnLine(TaxDocumentKinds.BankPosting, "BP-1", Nov15, null, TaxDirection.Purchase, Nov15, "STANDARD", TaxTreatment.Normal, 24m, 10.00m, 2.40m, 10.00m, 12.40m, null, PostingDate: Nov15),
            line);
        Assert.Equal(new TaxDocumentRef(TaxDocumentKinds.BankPosting, "BP-1"), TaxReturnLines.DocumentOf(M1()));
        Assert.Equal(new TaxBookedAmount(TaxDocumentKinds.BankPosting, "BP-1", Nov15, 0, "1310", 2.40m), Assert.Single(TaxReturnLines.Booked(M1())));
    }

    [Fact]
    public void BW76_the_reversal_counts_negative_on_its_own_date()
    {
        // [SCENARIO] BW76 (amended by the VAT re-review, B1): the reversal is a document of its own kind under the posting's
        // number, counted negative like a credit memo, so annexes and the settlement never merge it with the posting.
        var reversal = new BankEntryPostingReversed(EntryId, "BP-1", Dec1, [Standard(Dec1)]);

        var line = Assert.Single(TaxReturnLines.From(Stream, reversal));

        Assert.Equal((TaxDocumentKinds.BankPostingReversal, "BP-1", Dec1, -10.00m, -2.40m, TaxDirection.Purchase), (line.DocumentKind, line.DocumentNo, line.TaxDate, line.Base, line.Tax, line.Direction));
        Assert.Equal(new TaxDocumentRef(TaxDocumentKinds.BankPostingReversal, "BP-1"), TaxReturnLines.DocumentOf(reversal));
        Assert.Equal(new TaxBookedAmount(TaxDocumentKinds.BankPostingReversal, "BP-1", Dec1, 0, "1310", -2.40m), Assert.Single(TaxReturnLines.Booked(reversal)));
    }

    [Fact]
    public void BW77_a_reverse_charged_card_purchase_books_both_vat_accounts()
    {
        // [SCENARIO] BW77
        var posted = new BankEntryPostedToAccount(
            EntryId, "BP-4", Nov20, "LHV", "1020", -25.00m, "EUR", 1m, null,
            [new PostedBankEntryLine("4100", -25.00m, -25.00m, 0m, "RC-PURCHASE", 24m, null, null)],
            [new PostedBankEntryTaxLine("RC-PURCHASE", TaxTreatment.ReverseCharge, 24m, Nov20, 25.00m, 6.00m, 25.00m, 6.00m, "1310", "2411")]);

        var line = Assert.Single(TaxReturnLines.From(Stream, posted));

        Assert.Equal((TaxTreatment.ReverseCharge, 25.00m, 6.00m), (line.Treatment, line.Base, line.Tax));
        Assert.Equal(
            new[] { ("1310", 6.00m), ("2411", -6.00m) },
            TaxReturnLines.Booked(posted).Select(b => (b.Account, b.Amount)).ToArray());
    }

    [Fact]
    public void BW78_a_posting_without_a_tax_category_gives_no_return_lines()
    {
        // [SCENARIO] BW78
        var fee = new BankEntryPostedToAccount(EntryId, "BP-2", Nov20, "LHV", "1020", -2.50m, "EUR", 1m, null, [new PostedBankEntryLine("4500", -2.50m, -2.50m, 0m, null, 0m, null, null)], []);

        Assert.Empty(TaxReturnLines.From(Stream, fee));
        Assert.Empty(TaxReturnLines.Booked(fee));
    }
}
