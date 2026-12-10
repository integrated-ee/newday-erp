using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// The month-end invariants (spec "Invariants") over random sequences (CsCheck, in memory).
/// <see cref="KernelProperties.Check"/> also proves for every sequence that simulate equals execute, a refused plan
/// changes nothing, every entry balances, every entry is audited and replay rebuilds identical state. On top:
/// <list type="bullet">
/// <item>GJ numbers are GJ-1..GJ-n, no gap, no duplicate, and none drawn without a journal;</item>
/// <item>a reversed journal nets to zero on every account; one not reversed adds exactly its lines (and nets to zero
/// when it reversed itself, with its lines in force before the reversal date);</item>
/// <item>a template is posted at most once per date among the journals that hold;</item>
/// <item>retrying any committed command with its id changes nothing;</item>
/// <item>revaluation: each item's line is round(open × rate) − open base amount, the parties' balances on the date
/// are at the closing rate, and after the next day every account is back where it was.</item>
/// </list>
/// </summary>
public sealed class LedgerPropertyTests
{
    private static readonly string[] Allowed = [Bank, Loans, Expenses, OtherReceivables, "4200", "2200"];
    private static readonly string[] Numbers = ["GJ-1", "GJ-2", "GJ-3", "GJ-4", "GJ-5", "GJ-6"];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, 1).AddDays(d - 1));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 1_000_000].Select(c => c / 100m);

    private static readonly Gen<JournalLineInput[]> BalancedLines =
        Gen.Select(Gen.OneOf(Allowed), Gen.OneOf(Allowed), Gen.OneOf(Allowed), Cents, Cents, Gen.Bool, (a, b, c, x, y, three) =>
            three ? new[] { L(a, x), L(b, y), L(c, -(x + y)) } : [L(a, x), L(b, -x)]);

    // Mostly valid; sometimes a control account or a cent off, which must be refused without changing anything.
    private static readonly Gen<JournalLineInput[]> Lines = Gen.Frequency(
        (8, BalancedLines),
        (1, Gen.Select(Cents, x => new[] { L(Receivables, x), L(Bank, -x) })),
        (1, Gen.Select(Cents, x => new[] { L(Expenses, x), L(Loans, -x + 0.01m) })));

    private static readonly Gen<Command> PostGen =
        Gen.Select(Gen.Guid, Day(1, 30), Lines, Gen.Int[0, 3], (id, day, lines, reverse) =>
            (Command)new PostJournal(id, day, "Random journal", lines, reverse == 0 ? null : day.AddDays(reverse)));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Numbers), Day(1, 40), (id, no, day) => (Command)new ReverseJournal(id, no, day));

    private static readonly Gen<Command> RecurringGen =
        Gen.Select(Gen.Guid, Day(28, 31), (id, day) => (Command)PostRent(day, id));

    private static readonly Gen<Command> Commands = Gen.OneOf(PostGen, PostGen, PostGen, ReverseGen, ReverseGen, RecurringGen);

    private static InMemoryKernel NewJournalKernel() => NewKernel(RentTemplate());

    [Fact]
    public void Random_journals_reversals_and_recurring_postings_keep_numbers_gapless_and_reversals_net_to_zero() =>
        KernelProperties.Check(NewJournalKernel, Commands, JournalInvariants, iterations: 50, maxLength: 12);

    [Fact]
    public void Retrying_every_committed_journal_command_with_its_id_changes_nothing() =>
        KernelProperties.Sequences(Commands, maxLength: 12, maxPlanSize: 1).Sample(
            plans =>
            {
                var kernel = NewJournalKernel();
                var committed = new List<Command>();
                foreach (var command in plans.SelectMany(p => p).DistinctBy(c => c.CommandId))
                {
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (result.Committed && result.Succeeded && !result.Duplicate)
                    {
                        committed.Add(command);
                    }
                }

                var before = (kernel.Log.Count, kernel.Journal.Count, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
                foreach (var command in committed)
                {
                    var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.True(retry.Duplicate && retry.Succeeded, $"A retry of {ContractNameAttribute.Of(command.GetType())} was not a duplicate: {Json(retry.Errors)}");
                }

                Assert.Equal(before, (kernel.Log.Count, kernel.Journal.Count, kernel.LastSequence(Company, LedgerNumberSeries.Journal)));
            },
            iter: 30,
            threads: 1,
            print: plans => Json(plans));

    private static void JournalInvariants(InMemoryKernel kernel)
    {
        var posted = kernel.Log.Select(e => e.Event).OfType<JournalPosted>().ToArray();
        var reversed = kernel.Log.Select(e => e.Event).OfType<JournalReversed>().ToArray();

        // Gapless and unique, and no number drawn without its journal.
        Assert.Equal(Enumerable.Range(1, posted.Length).Select(i => $"GJ-{i}"), posted.Select(p => p.No).OrderBy(n => int.Parse(n[3..], System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(posted.Length, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        Assert.Equal(reversed.Length, reversed.Select(r => r.No).Distinct(StringComparer.Ordinal).Count());

        foreach (var journal in posted)
        {
            var entries = Entries(kernel, journal.No);
            var isReversed = reversed.Any(r => r.No == journal.No);
            var accounts = journal.Lines.Select(l => l.Account).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var account in accounts)
            {
                var lines = journal.Lines.Where(l => l.Account == account).Sum(l => l.Amount);
                var net = entries.SelectMany(e => e.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount);
                var expected = isReversed || journal.ReverseOn is not null ? 0m : lines;
                Assert.True(expected == net, $"{journal.No} nets {net} on {account}, expected {expected} (reversed: {isReversed}, reverseOn: {journal.ReverseOn})");

                var original = entries.Where(e => e.PostingDate == journal.PostingDate).Take(1).SelectMany(e => e.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount);
                Assert.Equal(lines, original);
            }
        }

        // A template posts at most once per date among the journals that hold.
        var recurring = posted.Where(p => p.RecurringCode == "RENT" && reversed.All(r => r.No != p.No)).Select(p => p.PostingDate).ToArray();
        Assert.Equal(recurring.Length, recurring.Distinct().Count());
    }

    // --- revaluation ------------------------------------------------------------------------------------------------

    /// <summary>One USD document: a sale or a purchase, part paid (on 29 Nov or after the date, 3 Dec), maybe credited.</summary>
    private sealed record ItemSpec(bool Sale, int Cents, int Day, int PaidPercent, bool PaidAfter, bool Credited);

    private static readonly Gen<ItemSpec> ItemGen =
        Gen.Select(Gen.Bool, Gen.Int[1, 2_000_000], Gen.Int[1, 28], Gen.OneOf(Gen.Const(0), Gen.Const(0), Gen.Int[1, 99], Gen.Const(100)), Gen.Bool, Gen.Int[0, 3],
            (sale, cents, day, paid, after, credit) => new ItemSpec(sale, cents, day, paid, after, sale && credit == 0 && paid < 100));

    private static readonly Gen<decimal> RateGen = Gen.Int[8_000, 11_000].Select(r => r / 10_000m);

    /// <summary>An item's amounts open on <paramref name="date"/>: minus the settlements dated on or before it that were not unapplied by then.</summary>
    private static (decimal Remaining, decimal RemainingAccounting) OpenOn(OpenItemState item, DateOnly date)
    {
        var holding = item.Settlements.Where(s => s.PostingDate <= date && (s.UnappliedOn is null || s.UnappliedOn > date)).ToArray();
        return (item.Item.Amount - holding.Sum(s => s.Amount), item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting));
    }

    private static decimal RevaluedOn(OpenItemState item, decimal rate) =>
        decimal.Round(OpenOn(item, Nov30).Remaining * rate, 2, MidpointRounding.AwayFromZero);

    [Fact]
    public void Revaluation_lines_are_round_of_open_times_rate_minus_booked_and_reverse_to_the_original_balances() =>
        Gen.Select(ItemGen.Array[1, 6], RateGen, RateGen, (items, bookRate, closing) => (items, bookRate, closing)).Sample(
            sample =>
            {
                var (items, bookRate, closing) = sample;
                var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), bookRate), UsdRate(Nov30, closing));
                int sales = 0, purchases = 0;
                foreach (var item in items)
                {
                    var amount = item.Cents / 100m;
                    var payDate = item.PaidAfter ? Dec(3) : Nov(29);
                    string no;
                    if (item.Sale)
                    {
                        _ = Run(kernel, SalesInvoice(net: amount, postingDate: Nov(item.Day)));
                        no = "SI-" + (++sales).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        _ = Run(kernel, PurchaseInvoice(amount, postingDate: Nov(item.Day), vendorInvoiceNo: "V-" + Guid.NewGuid().ToString("N")[..8]));
                        no = "PI-" + (++purchases).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    }

                    var total = Math.Abs(kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, no))!.Item.Amount);
                    var pay = decimal.Round(total * item.PaidPercent / 100m, 2, MidpointRounding.AwayFromZero);
                    if (pay > 0m)
                    {
                        _ = Run(kernel, item.Sale
                            ? Receive(pay, payDate, no)
                            : new RecordMadePayment(Id(), VendorV, payDate, Bank, pay, Usd, null, [new PaymentApplication(no, null)]));
                    }

                    if (item.Credited)
                    {
                        // The credit memo applies itself to what is left of the invoice; the part already paid stays open on it.
                        _ = Run(kernel, new Sales.PostSalesCreditMemo(Id(), no, item.PaidAfter ? Dec(4) : Nov(29)));
                    }
                }

                var all = kernel.Streams()
                    .Where(s => s.Key.Category == PaymentStreams.OpenItemCategory)
                    .Select(s => s.Value.State)
                    .OfType<OpenItemState>()
                    .Where(i => i.Item.PostingDate <= Nov30)
                    .ToArray();
                var revalued = all
                    .Where(i => i.Item.Role != OpenItemRole.Payment && i.Item.Currency == Usd && OpenOn(i, Nov30).Remaining != 0m)
                    .ToDictionary(i => i.Item.DocumentNo, StringComparer.Ordinal);
                var differences = revalued.Values.ToDictionary(
                    i => i.Item.DocumentNo,
                    i => RevaluedOn(i, closing) - OpenOn(i, Nov30).RemainingAccounting,
                    StringComparer.Ordinal);
                var accounts = new[] { Receivables, Payables, UnrealizedGains, UnrealizedLosses };
                var beforeDec1 = accounts.ToDictionary(a => a, a => BalanceOn(kernel, a, Dec1), StringComparer.Ordinal);

                var command = new PostRevaluation(Id(), Nov30);
                var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
                var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                Assert.Equal(Json(simulated.JournalEntries), Json(result.JournalEntries));
                Assert.Equal(Json(simulated.Events), Json(result.Events));

                if (differences.Values.All(d => d == 0m))
                {
                    Assert.Contains(result.Errors, e => e.Code == LedgerErrors.NothingToRevalue);
                    return;
                }

                Assert.True(result.Succeeded, Json(result.Errors));
                var entry = result.JournalEntries[0];
                foreach (var (no, difference) in differences)
                {
                    var lines = entry.Lines.Where(l => l.Description == no).ToArray();
                    if (difference == 0m)
                    {
                        Assert.Empty(lines);
                        continue;
                    }

                    var line = Assert.Single(lines);
                    Assert.Equal((revalued[no].Item.Account, difference, revalued[no].Item.Party), (line.Account, line.Amount.Amount, line.Party));
                }

                Assert.Equal(differences.Values.Count(d => d != 0m), entry.Lines.Count(l => l.Party is not null));
                var gains = differences.Values.Where(d => d > 0m).Sum();
                var losses = -differences.Values.Where(d => d < 0m).Sum();
                Assert.Equal(-gains, entry.Lines.Where(l => l.Account == UnrealizedGains).Sum(l => l.Amount.Amount));
                Assert.Equal(losses, entry.Lines.Where(l => l.Account == UnrealizedLosses).Sum(l => l.Amount.Amount));

                // Every party's control-account balance on the date is its open items, the foreign ones at the closing rate.
                foreach (var (party, account) in new[] { (C, Receivables), (V, Payables) })
                {
                    var expected = all.Where(i => i.Item.Party == party)
                        .Sum(i => revalued.ContainsKey(i.Item.DocumentNo) ? RevaluedOn(i, closing) : OpenOn(i, Nov30).RemainingAccounting);
                    var ledger = PartyBalanceOn(kernel, account, party, Nov30);
                    Assert.True(expected == ledger, $"{party} on {account}: expected {expected}, the ledger has {ledger}");
                }

                foreach (var account in accounts)
                {
                    Assert.Equal(beforeDec1[account], BalanceOn(kernel, account, Dec1));
                }

                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 25,
            threads: 1,
            print: sample => Json(new { sample.items, sample.bookRate, sample.closing }));
}
