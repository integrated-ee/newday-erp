using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The review of #370 on <c>bank-entry.post-to-account</c> (docs/specs/bank-web.md BW10a, the model's "Foreign currency"
/// and the line limits): the entry's own bank G/L account is refused, another bank account's is a transfer; a line's
/// description is bounded; the lines' currency is the entry's; a vendor's snapshot rides on the event; and, in a foreign
/// currency, every posting balances, its tax bases equal the converted contra lines and a reversal restores every balance.
/// </summary>
public sealed class PostToAccountReviewTests
{
    [Fact]
    public void BW10a_posting_to_the_bank_accounts_own_gl_account_is_refused_and_draws_nothing()
    {
        // [SCENARIO] BW10a
        var kernel = WithS9();

        var error = Refused(kernel, P, Post(EM3, To(BankGl)), BankErrors.EntryOwnBankAccount, "lines[0].account");

        Assert.Equal(BankGl, error.Args!["account"]);
        Assert.Equal(0L, kernel.LastSequence(Company, BankNumberSeries.Posting));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EM3).Status);
    }

    [Fact]
    public void BW10a_another_bank_accounts_gl_account_is_a_transfer_and_allowed()
    {
        // [SCENARIO] BW10a: to SEB's G/L 1021.
        var kernel = WithS9();
        Given(kernel, P, new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset), NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"));

        var result = Ok(kernel, P, Post(EM3, To(SecondBank)));

        Assert.Equal("BP-1", Assert.Single(result.Numbers).Value);
        Assert.Equal(new[] { (BankGl, -700.00m), (SecondBank, 700.00m) }, Lines(result).Select(l => (l.Account, l.Amount)).ToArray());
    }

    [Fact]
    public void A_line_description_longer_than_200_characters_is_refused_on_its_line()
    {
        var kernel = WithS9();

        Refused(kernel, P, Post(EM3, To(TaxPrepayment, description: new string('x', 201))), BankErrors.EntryDescriptionTooLong, "lines[0].description");
        Ok(kernel, P, Post(EM3, To(TaxPrepayment, description: new string('x', 200))));
    }

    [Fact]
    public void The_lines_currency_is_the_entrys_and_the_record_prefills_it()
    {
        var kernel = WithS9();

        Refused(kernel, P, new PostBankEntryToAccount(Id(), EM3, [To(TaxPrepayment)], Currency: Usd), BankErrors.EntryCurrencyMismatch, "currency");
        Ok(kernel, P, new PostBankEntryToAccount(Id(), EM3, [To(TaxPrepayment)], Currency: "eur"));

        var record = BankReads.Record(kernel, BankReadNames.Entry);
        Assert.All(record.Actions.Where(a => a.Command == "bank-entry.post-to-account"), a => Assert.Equal("currency", a.Prefill["currency"]));
    }

    [Fact]
    public void A_named_vendor_rides_on_the_event_as_at_posting_and_on_its_reversal()
    {
        // [SCENARIO] BW79 (the event side; the return side is in the tax returns tests).
        var kernel = WithS9();

        var posted = One<BankEntryPostedToAccount>(Ok(kernel, P, new PostBankEntryToAccount(Id(), EM5, [To(OperatingExpenses, tax: ReverseCharge)], VendorId: VendorV)));
        var reversed = One<BankEntryPostingReversed>(Ok(kernel, P, Reverse(EM5, Nov30)));

        Assert.Equal((VendorV, VendorName), (posted.VendorId, posted.Vendor?.Name));
        Assert.Equal((posted.VendorId, posted.Vendor, posted.VendorVatTreatment, posted.ExchangeRate), (reversed.VendorId, reversed.Vendor, reversed.VendorVatTreatment, reversed.ExchangeRate));
        Assert.Equal(Json(posted.Lines), Json(reversed.Lines));

        var plain = One<BankEntryPostedToAccount>(Ok(kernel, P, Post(EM1, To(OperatingExpenses, tax: Standard))));
        Assert.Equal((null, null, null), (plain.VendorId, plain.Vendor, plain.VendorVatTreatment));
    }

[Fact]
    public void The_vendor_document_number_is_at_most_50_characters_and_rides_on_the_posting_and_its_reversal()
    {
        // Review of #370 (M1).
        var kernel = WithS9();

        Refused(kernel, P, new PostBankEntryToAccount(Id(), EM1, [To(OperatingExpenses, tax: Standard)], VendorId: VendorV, VendorDocumentNo: new string('9', 51)), BankErrors.EntryVendorDocumentNoTooLong, "vendorDocumentNo");
        var posted = One<BankEntryPostedToAccount>(Ok(kernel, P, new PostBankEntryToAccount(Id(), EM1, [To(OperatingExpenses, tax: Standard)], VendorId: VendorV, VendorDocumentNo: " K-1001 ")));
        var reversed = One<BankEntryPostingReversed>(Ok(kernel, P, Reverse(EM1, Nov30)));

        Assert.Equal(("K-1001", "K-1001"), (posted.VendorDocumentNo, reversed.VendorDocumentNo));
    }

        // ---- foreign currency ---------------------------------------------------------------------------------------

    private static readonly string?[] Categories = [null, Standard, ReverseCharge];

    /// <summary>A USD bank account USD1 on 1021 at <paramref name="rate"/> from 1 Nov, with one statement of <paramref name="cents"/> lines.</summary>
    private static InMemoryKernel UsdKernel(decimal rate, int[] cents)
    {
        var kernel = WithParties();
        var lines = cents.Select((c, i) => new BankStatementLine(new DateOnly(2026, 11, 1 + (i % 28)), c / 100m, null, "U" + i)).ToArray();
        Given(
            kernel,
            P,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, rate),
            new CreateAccount(Id(), SecondBank, "Pank USD", AccountCategory.Asset),
            NewLhv(code: "USD1", iban: SebIban, glAccount: SecondBank, currency: Usd, bic: null, name: "USD konto"),
            new ImportBankStatement(Id(), "USD1", SebIban, "USD-11", Nov1, Nov30, Usd, 0m, lines.Sum(l => l.Amount), lines));
        return kernel;
    }

    /// <summary>Lines of the entry's sign that sum to it, over up to three parts, with categories picked by <paramref name="pick"/>.</summary>
    private static BankEntryPostingLine[] Split(decimal amount, int parts, int pick)
    {
        var cents = (long)Math.Abs(amount * 100m);
        parts = (int)Math.Max(1, Math.Min(parts, cents));
        var sign = Math.Sign(amount);
        var lines = new List<BankEntryPostingLine>();
        var left = cents;
        for (var i = 0; i < parts; i++)
        {
            var part = i == parts - 1 ? left : Math.Max(1, left / (parts - i));
            left -= part;
            lines.Add(To(OperatingExpenses, sign * part / 100m, null, Categories[(pick + i) % Categories.Length]));
        }

        return [.. lines];
    }

    [Fact]
    public void In_a_foreign_currency_every_posting_balances_its_tax_bases_equal_the_ledger_and_a_reversal_restores_every_balance()
    {
        // [INVARIANT] bank-web "Post then reverse restores" and "Foreign currency" with random rates, amounts and splits.
        var runs = 0;
        Gen.Select(Gen.Int[5000, 20000], Gen.Int[-500_000, 500_000].Where(c => c != 0).Array[1, 4], Gen.Int[1, 3], Gen.Int[0, 5], (r, c, s, p) => (Rate: r / 10000m, Cents: c, Split: s, Pick: p)).Sample(
            input =>
            {
                var kernel = UsdKernel(input.Rate, input.Cents);
                for (var i = 0; i < input.Cents.Length; i++)
                {
                    var entry = EntryId("USD-11", i + 1, "USD1");
                    var e = Entry(kernel, entry).Entry;
                    var before = Balances(kernel);

                    var posted = Ok(kernel, P, Post(entry, Split(e.Amount, input.Split, input.Pick + i)));

                    var journal = posted.JournalEntries.Single();
                    Assert.Equal(0m, journal.Lines.Sum(l => l.Amount.Amount));
                    Assert.Equal(decimal.Round(e.Amount * input.Rate, 2, MidpointRounding.AwayFromZero), journal.Lines[0].Amount.Amount);
                    var @event = One<BankEntryPostedToAccount>(posted);
                    foreach (var tax in @event.TaxLines)
                    {
                        // The accounting base is what the ledger holds on the contra lines the tax line covers.
                        var covered = @event.Lines.Select((l, k) => (l, k)).Where(x => x.l.TaxCategory == tax.Category && x.l.TaxRate == tax.Rate).Select(x => x.k + 1);
                        Assert.Equal(covered.Sum(k => journal.Lines[k].Amount.Amount), tax.BaseAccounting);
                    }

                    Ok(kernel, P, Reverse(entry, e.BookingDate));
                    var after = Balances(kernel);
                    foreach (var account in before.Keys.Union(after.Keys))
                    {
                        Assert.Equal(before.GetValueOrDefault(account), after.GetValueOrDefault(account));
                    }

                    runs++;
                }
            },
            iter: 30,
            threads: 1);

        Assert.True(runs > 0);
    }

    [Fact]
    public void In_a_foreign_currency_the_rounding_cent_goes_to_the_largest_line_in_the_entrys_currency()
    {
        // Spec bank-web model "Foreign currency": −100.01 USD at 0.92 is −92.01; the lines convert to 0.01 + 30.66 + 30.66
        // + 30.67 = 92.00, so the cent goes to the largest line in USD (33.34), not to the first line.
        var kernel = UsdKernel(0.92m, [-10001]);
        var entry = EntryId("USD-11", 1, "USD1");

        var result = Ok(kernel, P, Post(entry, To(OperatingExpenses, -0.01m), To(OperatingExpenses, -33.33m), To(OperatingExpenses, -33.33m), To(OperatingExpenses, -33.34m)));

        var lines = result.JournalEntries.Single().Lines;
        Assert.Equal(0m, lines.Sum(l => l.Amount.Amount));
        Assert.Equal(new[] { -92.01m, 0.01m, 30.66m, 30.66m, 30.68m }, lines.Select(l => l.Amount.Amount).ToArray());
    }
}
