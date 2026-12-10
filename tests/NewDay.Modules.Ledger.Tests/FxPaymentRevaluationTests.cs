using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec fx-payments-write-off FX12 and the invariant "realised + unrealised = booking minus payment": a USD item paid
/// from the EUR account with the bank's EUR amount (<c>bankAmount</c>), with or without a month-end revaluation in
/// between. Revaluation reverses itself the next day (month-end decision 7), so the settlement realises the full
/// difference against the booked amount, and over the item's life the realised and unrealised accounts together end at
/// exactly the base difference between booking and payment.
/// </summary>
public sealed class FxPaymentRevaluationTests
{
    private const string RealizedLosses = EstonianAccounts.RealizedExchangeLosses;

    private static readonly string[] ExchangeAccounts = [RealizedGains, RealizedLosses, UnrealizedGains, UnrealizedLosses];

    private static RecordMadePayment PayUsd(decimal amount, decimal bankAmount, DateOnly date, string applyTo = "PI-1") =>
        new(Id(), VendorV, date, Bank, amount, Usd, null, [new PaymentApplication(applyTo)], null, bankAmount);

    private static RecordReceivedPayment ReceiveUsd(decimal amount, decimal bankAmount, DateOnly date, string applyTo = "SI-1") =>
        new(Id(), CustomerC, date, Bank, amount, Usd, null, [new PaymentApplication(applyTo)], null, bankAmount);

    private static decimal Exchange(InMemoryKernel kernel) => ExchangeAccounts.Sum(a => Balance(kernel, a));

    [Fact]
    public void FX12_a_card_payment_after_a_revaluation_realises_23_21_against_the_booked_amount_not_the_revalued_one()
    {
        // [SCENARIO] FX12: PI-1 1116.43 USD booked 1027.12; RV-1 on 30 Nov at 0.95 revalues it to 1060.61 (4520 +33.49) and
        // reverses on 1 Dec. Paid on 10 Dec by card for 1003.91 EUR: the gain is 1027.12 - 1003.91 = 23.21 on 3510.
        var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), PurchaseInvoice(1116.43m));
        Assert.Equal((-1116.43m, -1027.12m), (Item(kernel, "PI-1").Remaining, Item(kernel, "PI-1").RemainingAccounting));
        _ = Run(kernel, new PostRevaluation(Id(), Nov30));
        Assert.Equal(33.49m, BalanceOn(kernel, UnrealizedLosses, Nov30));

        var paid = Run(kernel, PayUsd(1116.43m, 1003.91m, Dec(10)));

        Assert.Equal(-1003.91m, paid.JournalEntries[0].Lines.Single(l => l.Account == Bank).Amount.Amount);
        Assert.Equal((0m, 0m), (Item(kernel, "PI-1").Remaining, Item(kernel, "PI-1").RemainingAccounting));
        Assert.Equal(-23.21m, Balance(kernel, RealizedGains));
        Assert.Equal(0m, Balance(kernel, RealizedLosses));
        Assert.Equal(0m, Balance(kernel, UnrealizedLosses) + Balance(kernel, UnrealizedGains));
        Assert.Equal(-23.21m, Exchange(kernel));
        Assert.Equal(0m, PartyBalanceOn(kernel, Payables, V, Dec(10)));
        LedgerAssert.Balanced(kernel);
    }

    /// <summary>One random life of a USD item: its kind and size, the revaluation rate (or none), and up to three payments.</summary>
    private sealed record Life(bool Sales, decimal Net, decimal? RevaluationRate, (bool December, int Cents, int RatePerMille)[] Parts);

    private static readonly Gen<Life> Lives =
        Gen.Select(
            Gen.Bool,
            Gen.Int[100, 500_000].Select(c => c / 100m),
            Gen.OneOf(Gen.Const((decimal?)null), Gen.Int[8500, 10000].Select(r => (decimal?)(r / 10000m))),
            Gen.Select(Gen.Bool, Gen.Int[1, 10_000], Gen.Int[850, 1000]).Array[1, 3],
            (sales, net, rate, parts) => new Life(sales, net, rate, parts));

    [Fact]
    public void Over_an_items_life_realised_plus_unrealised_equals_booking_minus_the_bank_amounts_paid() =>
        Lives.Sample(
            life =>
            {
                var givens = new List<Command> { NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m) };
                if (life.RevaluationRate is { } closing)
                {
                    givens.Add(UsdRate(Nov30, closing));
                }

                // The sales invoice is net at 24 % VAT; the purchase invoice is exempt, so its total is the net.
                givens.Add(life.Sales ? SalesInvoice(life.Net) : PurchaseInvoice(life.Net));
                var kernel = NewKernel([.. givens]);
                var no = life.Sales ? "SI-1" : "PI-1";
                var booked = Item(kernel, no).Item;

                // Parts in date order: November ones on 20 Nov, then the revaluation on 30 Nov, then December ones on 10 Dec.
                // Every part but the last pays a share of what is open; the last pays the rest. Bank amounts at 0.85-1.00.
                var parts = life.Parts.OrderBy(p => p.December).ToArray();
                var bankPaid = 0m;
                var revalued = false;
                for (var i = 0; i < parts.Length; i++)
                {
                    if (parts[i].December && !revalued)
                    {
                        Revalue(kernel, life.RevaluationRate);
                        revalued = true;
                    }

                    var open = Math.Abs(Item(kernel, no).Remaining);
                    var usd = i == parts.Length - 1 ? open : Math.Max(0.01m, Math.Round(open * parts[i].Cents / 20_000m, 2, MidpointRounding.AwayFromZero));
                    if (usd >= open)
                    {
                        usd = open;
                    }

                    var bank = Math.Max(0.01m, Math.Round(usd * parts[i].RatePerMille / 1000m, 2, MidpointRounding.AwayFromZero));
                    var date = parts[i].December ? Dec(10) : Nov(20);
                    var result = Run(kernel, life.Sales ? ReceiveUsd(usd, bank, date) : PayUsd(usd, bank, date));
                    var recorded = Assert.Single(result.Events.Select(e => e.Event).OfType<PaymentRecorded>());
                    Assert.Equal((bank, (decimal?)bank), (recorded.AmountAccounting, recorded.BankAmount));
                    bankPaid += bank;
                    if (usd == open)
                    {
                        break;
                    }
                }

                if (!revalued)
                {
                    Revalue(kernel, life.RevaluationRate);
                }

                var item = Item(kernel, no);
                Assert.Equal((0m, 0m), (item.Remaining, item.RemainingAccounting));

                // Debit positive: a receivable booked at B and paid P leaves B - P on the exchange accounts (a gain when P > B
                // is a credit); a payable booked at -B and paid P leaves P - B. Both are booked + paid, signed as on the
                // control account.
                var expected = life.Sales ? booked.AmountAccounting - bankPaid : booked.AmountAccounting + bankPaid;
                Assert.Equal(expected, Exchange(kernel));
                Assert.Equal(expected, Balance(kernel, RealizedGains) + Balance(kernel, RealizedLosses));
                Assert.Equal(0m, Balance(kernel, UnrealizedGains) + Balance(kernel, UnrealizedLosses));
                Assert.Equal(0m, PartyBalanceOn(kernel, life.Sales ? Receivables : Payables, life.Sales ? C : V, Dec(31)));
                LedgerAssert.Balanced(kernel);
            },
            iter: 60,
            threads: 1);

    /// <summary>Revalues on 30 Nov when a closing rate is given; a run with nothing open on that date has nothing to revalue.</summary>
    private static void Revalue(InMemoryKernel kernel, decimal? closing)
    {
        if (closing is null)
        {
            return;
        }

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostRevaluation(Id(), Nov30)));
        Assert.True(
            result.Succeeded || result.Errors.Any(e => e.Code == LedgerErrors.NothingToRevalue),
            $"revaluation.post must commit or have nothing to revalue, but got {Json(result.Errors)}");
    }

    private static OpenItemState Item(InMemoryKernel kernel, string documentNo) =>
        kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo)) ?? throw new InvalidOperationException($"No open item {documentNo}.");
}
