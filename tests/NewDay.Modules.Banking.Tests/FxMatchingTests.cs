using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec fx-payments-write-off FX20–FX23 (an amendment to bank.md B32 and B35): a USD payment that carries the EUR amount
/// the bank moved (<c>bankAmount</c>) matches a EUR statement entry of that amount, recorded or linked. Without a bank
/// amount, B32 is unchanged: a USD payment against a EUR entry is a currency mismatch. And the reason for it all: the
/// bank G/L account follows the statement.
/// LHV statement S5 (EUR): L5 20 Nov -1003.91 (the card payment of PI-1, 1116.43 USD), L6 20 Nov +116.50 (SI-1, 124.00 USD).
/// </summary>
public sealed class FxMatchingTests
{
    private const string S5Id = "LHV-2026-11-005";

    private static Guid E5 => EntryId(S5Id, 1);

    private static Guid E6 => EntryId(S5Id, 2);

    /// <summary>LHV, C, D, V; USD at 0.92 and 0.95 from 20 Nov; PI-1 1116.43 USD and SI-1 124.00 USD posted 5 Nov; S5 imported.</summary>
    private static InMemoryKernel WithS5()
    {
        var kernel = WithParties();
        Given(
            kernel,
            P,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new SetExchangeRate(Id(), Usd, Nov20, 0.95m),
            new PostPurchaseInvoice(Id(), VendorV, "INV-1116", Nov5, Nov5, [new PurchaseLine("Cloud API subscription", 1m, 1116.43m, Purchases, Localization.EE.EstonianTaxCategories.Exempt)], Currency: Usd),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)], Currency: Usd),
            Statement(S5Id, 5000.00m, Debit(1003.91m, date: Nov20, bankRef: "C5"), Credit(116.50m, date: Nov20, bankRef: "C6")));
        return kernel;
    }

    private static RecordMadePayment PayUsd(decimal amount, decimal? bankAmount, Guid? bankEntryId = null, params PaymentApplication[] applications) =>
        new(Id(), VendorV, Nov20, BankGl, amount, Usd, null, applications.Length == 0 ? null : applications, bankEntryId, bankAmount);

    [Fact]
    public void FX20_a_USD_card_payment_with_the_EUR_bank_amount_matches_the_EUR_statement_entry()
    {
        // [SCENARIO] FX20: PM-1 as payments FX1, and L5 matched to it in the same transaction.
        var kernel = WithS5();

        var result = Ok(kernel, P, PayUsd(1116.43m, 1003.91m, E5, Apply("PI-1")));

        Assert.Equal("PM-1", Assert.Single(result.Numbers).Value);
        Assert.Equal(new BankEntryMatched(E5, "PM-1", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        Assert.Equal((BankEntryStatus.Matched, "PM-1"), (Entry(kernel, E5).Status, Entry(kernel, E5).PaymentNo));
        Assert.Equal(-1003.91m, Balance(kernel, BankGl));
        Assert.Equal(0m, Item(kernel, "PI-1").Remaining);
    }

    [Fact]
    public void FX21_a_bank_amount_other_than_the_entrys_is_refused_on_the_bank_amount()
    {
        // [SCENARIO] FX21
        var kernel = WithS5();

        Refused(kernel, P, PayUsd(1116.43m, 1003.90m, E5, Apply("PI-1")), BankErrors.EntryAmountMismatch, "bankAmount");

        Assert.Equal(0L, kernel.LastSequence(Company, PaymentNumberSeries.Made));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E5).Status);
    }

    [Fact]
    public void FX21_a_USD_payment_without_a_bank_amount_still_does_not_match_a_EUR_entry() =>
        // [SCENARIO] FX21 / B32 unchanged: without the bank's amount nothing says the payment is that EUR line.
        Refused(WithS5(), P, PayUsd(1116.43m, null, E5, Apply("PI-1")), BankErrors.EntryCurrencyMismatch, "currency");

    [Fact]
    public void FX22_a_USD_receipt_with_the_EUR_bank_amount_matches_the_EUR_credit()
    {
        // [SCENARIO] FX22
        var kernel = WithS5();

        var result = Ok(kernel, P, new RecordReceivedPayment(Id(), CustomerC, Nov20, BankGl, 124.00m, Usd, null, [Apply("SI-1")], E6, 116.50m));

        Assert.Equal(new BankEntryMatched(E6, "PR-1", BankMatchKind.Recorded), One<BankEntryMatched>(result));
        Assert.Equal(116.50m, Balance(kernel, BankGl));
    }

    [Fact]
    public void FX23_a_recorded_card_payment_is_linked_to_the_entry_of_its_bank_amount()
    {
        // [SCENARIO] FX23: recorded first (from the card receipt), linked when the statement arrives.
        var kernel = WithS5();
        Given(kernel, P, PayUsd(1116.43m, 1003.91m, applications: Apply("PI-1")));
        var journal = kernel.Journal.Count;

        var result = Ok(kernel, P, new MatchBankEntryToPayment(Id(), E5, "PM-1"));

        Assert.Equal(new BankEntryMatched(E5, "PM-1", BankMatchKind.Linked), One<BankEntryMatched>(result));
        Assert.Equal(journal, kernel.Journal.Count);
    }

    [Fact]
    public void FX23_a_recorded_card_payment_of_another_bank_amount_is_not_linked() =>
        Refused(
            WithS5().Also(k => Given(k, P, PayUsd(1116.43m, 1003.90m))),
            P,
            new MatchBankEntryToPayment(Id(), E5, "PM-1"),
            BankErrors.EntryAmountMismatch,
            "paymentNo");

    /// <summary>The proposal a statement line gets on import (bank §3).</summary>
    private static BankEntryProposal? ProposalOf(InMemoryKernel kernel, BankStatementLine line)
    {
        var result = Ok(kernel, P, Statement("S-" + Guid.NewGuid().ToString("N")[..8], 0m, line));
        return All<BankEntryImported>(result)[0].Proposal;
    }

    [Fact]
    public void FX24_a_EUR_debit_with_a_card_payments_number_and_bank_amount_proposes_linking_it()
    {
        // [SCENARIO] FX24: rule end-to-end-id (B27) compares the entry with the payment's bank amount.
        var kernel = WithS5();
        Given(kernel, P, PayUsd(1116.43m, 1003.91m));

        var proposal = ProposalOf(kernel, Debit(1003.91m, endToEndId: "PM-1", date: Nov20));

        Assert.Equal(Json(new BankEntryProposal(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1", [])), Json(proposal));
    }

    [Fact]
    public void FX24_a_EUR_debit_of_another_amount_than_the_bank_amount_proposes_nothing()
    {
        // [SCENARIO] FX24: one cent off the bank amount is another payment; neither the USD amount nor a conversion matches.
        var kernel = WithS5();
        Given(kernel, P, PayUsd(1116.43m, 1003.91m));

        Assert.Null(ProposalOf(kernel, Debit(1003.90m, endToEndId: "PM-1", date: Nov20)));
        Assert.Null(ProposalOf(kernel, Debit(1116.43m, endToEndId: "PM-1", date: Nov20)));
    }

    /// <summary>S5's givens and the company bank account LHV-USD in USD on G/L 1021.</summary>
    private static InMemoryKernel WithUsdAccount()
    {
        var kernel = WithS5();
        Given(kernel, P, new CreateAccount(Id(), SecondBank, "LHV USD", AccountCategory.Asset), NewLhv(code: "LHV-USD", iban: SebIban, glAccount: SecondBank, currency: Usd, name: "LHV USD"));
        return kernel;
    }

    [Fact]
    public void FX25_a_bank_amount_is_refused_for_a_bank_account_in_another_currency()
    {
        // [SCENARIO] FX25: a USD account posts in USD at the table rate; a EUR amount for it would make 1021 a EUR account.
        var kernel = WithUsdAccount();

        Refused(kernel, P, PayUsd(1116.43m, 1003.91m, applications: Apply("PI-1")) with { BankAccount = SecondBank }, "bank-account.not-base-currency", "bankAmount");

        Assert.Equal(0L, kernel.LastSequence(Company, PaymentNumberSeries.Made));
    }

    [Fact]
    public void FX25_without_a_bank_amount_a_USD_account_pays_in_USD_at_the_table_rate_as_before()
    {
        var kernel = WithUsdAccount();

        var result = Ok(kernel, P, PayUsd(1116.43m, null, applications: Apply("PI-1")) with { BankAccount = SecondBank });

        var bankLine = result.JournalEntries[0].Lines.Single(l => l.Account == SecondBank);
        Assert.Equal((-1060.61m, -1116.43m), (bankLine.Amount.Amount, bankLine.SourceAmount?.Amount));
    }

    [Fact]
    public void The_bank_GL_account_follows_the_statement_for_USD_payments_recorded_with_their_EUR_amounts()
    {
        // The gap this closes: USD card payments matched to EUR statement lines move 1020 by exactly the lines.
        var payments = Gen.Select(Gen.Int[1, 500_000], Gen.Int[850, 1000], (cents, perMille) => (Usd: cents / 100m, PerMille: perMille)).Array[1, 5];

        payments.Sample(
            drawn =>
            {
                var kernel = WithParties();
                Given(kernel, P, new CreateCurrency(Id(), Usd, "US dollar", 2), new SetExchangeRate(Id(), Usd, Nov1, 0.92m));
                var eur = drawn.Select(p => Math.Max(0.01m, Math.Round(p.Usd * p.PerMille / 1000m, 2, MidpointRounding.AwayFromZero))).ToArray();
                Given(kernel, P, Statement("LHV-P", 100_000.00m, [.. eur.Select((a, i) => Debit(a, date: Nov20, bankRef: $"P{i}"))]));

                for (var i = 0; i < drawn.Length; i++)
                {
                    var result = kernel.Execute(P, CommandPlan.Of(PayUsd(drawn[i].Usd, eur[i], EntryId("LHV-P", i + 1))));
                    Assert.True(result.Committed && result.Succeeded, $"{drawn[i].Usd} USD for {eur[i]} EUR must match line {i + 1}: {Json(result.Errors)}");
                }

                Assert.Equal(-eur.Sum(), Balance(kernel, BankGl));
                Assert.All(Enumerable.Range(1, drawn.Length), line => Assert.Equal(BankEntryStatus.Matched, Entry(kernel, EntryId("LHV-P", line)).Status));
                Assert.DoesNotContain(kernel.Journal.SelectMany(e => e.Entry.Lines), l => l.Account == BankGl && l.SourceAmount is not null);
            },
            iter: 25,
            threads: 1);
    }
}

/// <summary>Small fluent helper for givens in expression-bodied tests.</summary>
internal static class KernelExtensions
{
    public static InMemoryKernel Also(this InMemoryKernel kernel, Action<InMemoryKernel> act)
    {
        act(kernel);
        return kernel;
    }
}
