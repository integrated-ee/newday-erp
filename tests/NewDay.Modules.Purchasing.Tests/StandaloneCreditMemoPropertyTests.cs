using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The invariants of docs/specs/standalone-credit-memos.md (#405) for purchasing, over random sequences of purchase
/// invoices, credit memos of invoices, standalone credit memos (STANDARD, reverse charge, exempt; EUR and USD; with and
/// without an original invoice date) and their reversals. <see cref="KernelProperties.Check"/> proves for every sequence
/// that simulate equals execute, refusals change nothing, every entry balances and is audited, and replay rebuilds
/// identical state. On top:
/// <list type="bullet">
/// <item>a vendor's payables are minus its uncredited invoices plus its standalone credit memos that are not reversed;</item>
/// <item>every reverse-charged tax line of a standalone credit memo debits and credits the same amount;</item>
/// <item>a standalone credit memo and its reversal net to zero on every account;</item>
/// <item>PC numbers have no gaps; vendor credit memo numbers are unique per vendor across both kinds.</item>
/// </list>
/// </summary>
public sealed class StandaloneCreditMemoPropertyTests
{
    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorA];

    private static readonly string[] Numbers = ["CN-1", "CN-2", "CN-3", "cn-1 "];

    private static readonly string[] Categories = [EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.Exempt];

    private static readonly decimal[] Prices = [0.15m, 10.00m, 99.99m, 216.20m, 1234.56m];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<PurchaseLine> LineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.OneOf(Categories), Gen.Bool, (q, p, c, other) => Line(q, p, "Item", other ? OtherExpenses : EstonianAccounts.Purchases, c));

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.OneOf(Numbers), Day(1, 10), LineGen.Array[1, 2], Gen.Bool, (id, vendor, no, day, lines, usd) =>
            (Command)new PostPurchaseInvoice(id, vendor, "INV-" + no.Trim(), day, day, lines, Currency: usd ? Usd : null));

    private static readonly Gen<Command> CreditOfInvoiceGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 4], Day(10, 20), Gen.OneOf(Numbers), Gen.Bool, (id, no, day, number, withNumber) =>
            (Command)new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{no}"), day, VendorCreditMemoNo: withNumber ? number : null));

    private static readonly Gen<Command> StandaloneGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.OneOf(Numbers), Day(5, 25), LineGen.Array[1, 3], Gen.Bool, Gen.Bool, (id, vendor, number, day, lines, usd, original) =>
            (Command)new PostStandalonePurchaseCreditMemo(id, vendor, number, day, day, lines, "ORIG-1", original ? day.AddDays(-30) : null, usd ? Usd : null));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 4], Day(5, 30), (id, no, day) => (Command)new ReversePurchaseCreditMemo(id, FormattableString.Invariant($"PC-{no}"), day));

    private static readonly Gen<Command> Commands = Gen.Frequency((2, InvoiceGen), (1, CreditOfInvoiceGen), (4, StandaloneGen), (2, ReverseGen));

    private static int standaloneSeen;
    private static int reversedSeen;

    private static InMemoryKernel NewPurchasingKernel() => NewKernel(
        null,
        NewVendor(),
        NewVendorW(),
        NewVendorA(),
        CreateUsd(),
        UsdRate(Nov1, UsdRate0865),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m));

    [Fact]
    public void Standalone_credit_memos_keep_payables_numbers_reverse_charge_and_reversals_consistent()
    {
        standaloneSeen = 0;
        reversedSeen = 0;

        KernelProperties.Check(NewPurchasingKernel, Commands, Invariants, iterations: 60, maxLength: 12);

        // Guards the property: random sequences must have posted and reversed standalone credit memos, or the
        // invariants above held over nothing.
        Assert.True(standaloneSeen > 0, "No standalone credit memo was committed in any sequence.");
        Assert.True(reversedSeen > 0, "No standalone credit memo was reversed in any sequence.");
    }

    private static void Invariants(InMemoryKernel kernel)
    {
        var invoices = States<PurchaseInvoiceState>(kernel, PurchaseStreams.InvoiceCategory);
        var memos = States<PurchaseCreditMemoState>(kernel, PurchaseStreams.CreditMemoCategory);
        var standalone = memos.Where(m => m.CreditMemo.InvoiceNo is null).Select(m => m.CreditMemo).ToArray();
        var reversed = kernel.Log
            .Where(r => ContractNameAttribute.Of(r.Event.GetType()) == "purchase.credit-memo-reversed")
            .Select(r => (string?)JsonNode.Parse(Json(r.Event))!["no"])
            .ToHashSet(StringComparer.Ordinal);
        standaloneSeen += standalone.Length;
        reversedSeen += reversed.Count;

        // Payables: minus the uncredited invoices plus the standalone credit memos not reversed, per vendor.
        foreach (var vendor in Vendors)
        {
            var expected = -invoices.Where(i => i.Invoice.VendorId == vendor && i.CreditMemoNo is null).Sum(i => i.Invoice.TotalAccounting)
                + standalone.Where(m => m.VendorId == vendor && !reversed.Contains(m.No)).Sum(m => m.TotalAccounting);
            Assert.Equal(expected, Balance(kernel, EstonianAccounts.Payables, vendor));
        }

        foreach (var memo in standalone)
        {
            var entries = EntriesOf(kernel, memo.No);
            Assert.Equal(reversed.Contains(memo.No) ? 2 : 1, entries.Length);
            Assert.Equal(memo.TotalAccounting, entries[0].Lines[0].Amount.Amount);
            Assert.Equal(PurchaseStreams.Party(memo.VendorId), entries[0].Lines[0].Party);

            // Reverse charge: the deductible line and the self-assessed line are equal and opposite.
            foreach (var tax in memo.TaxLines.Where(t => t.Treatment == TaxTreatment.ReverseCharge && t.AmountAccounting != 0m))
            {
                Assert.Equal(-tax.AmountAccounting, entries[0].Lines[tax.DeductibleEntryLine!.Value].Amount.Amount);
                Assert.Equal(tax.AmountAccounting, entries[0].Lines[tax.ReverseChargeEntryLine!.Value].Amount.Amount);
            }

            // Post then reverse restores: the two entries net to zero on every account and party.
            if (entries.Length == 2)
            {
                var net = entries.SelectMany(e => e.Lines).GroupBy(l => (l.Account, l.Party)).Where(g => g.Sum(l => l.Amount.Amount) != 0m).Select(g => g.Key).ToArray();
                Assert.Empty(net);
                Assert.True(entries[1].PostingDate >= entries[0].PostingDate);
            }
        }

        // PC numbers have no gaps: every number drawn is a credit memo, PC-1 … PC-n.
        var last = kernel.LastSequence(Company, PurchaseNumberSeries.CreditMemo);
        Assert.Equal(
            Enumerable.Range(1, (int)last).Select(n => FormattableString.Invariant($"PC-{n}")).ToArray(),
            memos.Select(m => m.CreditMemo.No).OrderBy(n => int.Parse(n[3..], System.Globalization.CultureInfo.InvariantCulture)).ToArray());

        // A vendor's credit memo numbers are unique per vendor (trimmed, case-insensitive) among those that hold.
        var holding = memos.Select(m => m.CreditMemo)
            .Where(m => m.VendorCreditMemoNo is not null && !reversed.Contains(m.No))
            .GroupBy(m => (m.VendorId, m.VendorCreditMemoNo!.Trim().ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();
        Assert.Empty(holding);
    }

    private static T[] States<T>(InMemoryKernel kernel, string category)
        where T : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => s.Value.State).OfType<T>()];
}
