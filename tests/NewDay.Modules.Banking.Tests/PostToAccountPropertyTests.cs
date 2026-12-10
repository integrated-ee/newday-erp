using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The invariants of docs/specs/bank-web.md over random command sequences (CsCheck, in memory): an entry is cleared at
/// most once at a time; a posting followed by its reversal restores the entry and every balance; once every entry of
/// statements imported in order is cleared, the bank's G/L balance is the last statement's closing balance and the VAT
/// accounts hold exactly the VAT of the postings that stand. Every command runs through <see cref="BankTestData.Exec"/>
/// (simulate equals execute and writes nothing) and the final state must replay identically.
/// </summary>
public sealed class PostToAccountPropertyTests
{
    private static readonly string[] Contras = [OperatingExpenses, FinancialCosts, FinancialIncome, TaxPrepayment, EmployeePayables, "3100"];
    private static readonly string?[] TaxCategories = [null, null, Standard, ReverseCharge];

    /// <summary>One random step: what to do, to which entry, and two numbers that pick its details.</summary>
    private sealed record Step(int Kind, int Entry, int Pick, int Split);

    private static readonly Gen<Step> Steps = Gen.Select(Gen.Int[0, 7], Gen.Int[0, 8], Gen.Int[0, 11], Gen.Int[1, 3], (k, e, p, s) => new Step(k, e, p, s));

    private static BankEntryState[] Entries(InMemoryKernel kernel) =>
        [.. kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().OrderBy(e => e.Entry.StatementId, StringComparer.Ordinal).ThenBy(e => e.Entry.Line)];

    /// <summary>
    /// The posting lines for <paramref name="amount"/>: <paramref name="parts"/> lines (fewer for a tiny amount) of the
    /// entry's sign that sum to it exactly, to accounts and tax categories picked by <paramref name="pick"/>; one line
    /// leaves the amount out (the entry's amount).
    /// </summary>
    private static BankEntryPostingLine[] Split(decimal amount, int parts, int pick)
    {
        var cents = (long)Math.Abs(amount * 100m);
        parts = (int)Math.Max(1, Math.Min(parts, cents));
        if (parts == 1)
        {
            return [To(Contras[pick % Contras.Length], null, null, TaxCategories[pick % TaxCategories.Length])];
        }

        var sign = Math.Sign(amount);
        var lines = new List<BankEntryPostingLine>();
        var left = cents;
        for (var i = 0; i < parts; i++)
        {
            var part = i == parts - 1 ? left : Math.Max(1, left / (parts - i) - i);
            left -= part;
            lines.Add(To(Contras[(pick + i) % Contras.Length], sign * part / 100m, "Osa " + (i + 1), TaxCategories[(pick + i) % TaxCategories.Length]));
        }

        return [.. lines];
    }

    private static Command StepCommand(InMemoryKernel kernel, Step step)
    {
        var entries = Entries(kernel);
        var e = entries[step.Entry % entries.Length].Entry;
        Command payment(decimal amount, Guid? entry) => e.Amount > 0
            ? BankTestData.Receive(amount, e.BookingDate, bankEntryId: entry)
            : Pay(amount, e.BookingDate, bankEntryId: entry);
        var unlinked = kernel.Log.Select(r => r.Event).OfType<PaymentRecorded>()
            .Where(p => p.PostingDate == e.BookingDate && p.Amount == Math.Abs(e.Amount) && (p.Direction == PaymentDirection.Received) == (e.Amount > 0))
            .Select(p => p.No)
            .ToArray();
        return step.Kind switch
        {
            0 => payment(Math.Abs(e.Amount), e.EntryId),
            1 => payment(Math.Abs(e.Amount), null),
            2 when unlinked.Length > 0 => new MatchBankEntryToPayment(Id(), e.EntryId, unlinked[step.Pick % unlinked.Length]),
            3 => new UnmatchBankEntry(Id(), e.EntryId),
            4 or 5 => Post(e.EntryId, Split(e.Amount, step.Split, step.Pick)),
            6 => Reverse(e.EntryId, step.Pick % 2 == 0 ? e.BookingDate : Dec1),
            _ => new RejectBankEntryProposal(Id(), e.EntryId),
        };
    }

    [Fact]
    public void An_entry_is_cleared_at_most_once_at_any_time()
    {
        // [INVARIANT] bank-web "An entry is cleared at most once": payments with bankEntryId, links, unmatches, postings,
        // reversals and rejections in any order never leave an entry both matched and posted, and walking the log every
        // clearing of an entry is undone before the next one.
        var postings = 0;
        Steps.Array[1, 30].Sample(
            steps =>
            {
                var kernel = WithInvoices();
                Given(kernel, P, S1(), S9());
                foreach (var step in steps)
                {
                    var result = Exec(kernel, P, StepCommand(kernel, step));
                    postings += result.Committed ? result.Events.Count(x => x.Event is BankEntryPostedToAccount) : 0;
                }

                foreach (var state in Entries(kernel))
                {
                    switch (state.Status)
                    {
                        case BankEntryStatus.Matched:
                            Assert.NotNull(state.PaymentNo);
                            Assert.Null(state.PostingNo);
                            break;
                        case BankEntryStatus.Posted:
                            Assert.NotNull(state.PostingNo);
                            Assert.Null(state.PaymentNo);
                            break;
                        default:
                            Assert.Null(state.PaymentNo);
                            Assert.Null(state.PostingNo);
                            break;
                    }
                }

                var cleared = new Dictionary<Guid, string>();
                foreach (var @event in kernel.Log.Select(r => r.Event))
                {
                    switch (@event)
                    {
                        case BankEntryMatched m:
                            Assert.False(cleared.ContainsKey(m.EntryId), $"Entry {m.EntryId} matched while cleared by {cleared.GetValueOrDefault(m.EntryId)}.");
                            cleared[m.EntryId] = m.PaymentNo;
                            break;
                        case BankEntryPostedToAccount p:
                            Assert.False(cleared.ContainsKey(p.EntryId), $"Entry {p.EntryId} posted while cleared by {cleared.GetValueOrDefault(p.EntryId)}.");
                            cleared[p.EntryId] = p.PostingNo;
                            break;
                        case BankEntryUnmatched u:
                            Assert.Equal(u.PaymentNo, cleared[u.EntryId]);
                            cleared.Remove(u.EntryId);
                            break;
                        case BankEntryPostingReversed r:
                            Assert.Equal(r.PostingNo, cleared[r.EntryId]);
                            cleared.Remove(r.EntryId);
                            break;
                    }
                }

                // Every posting number is used by one posting (and its reversal), never by two.
                var numbers = kernel.Log.Select(r => r.Event).OfType<BankEntryPostedToAccount>().Select(p => p.PostingNo).ToArray();
                Assert.Equal(numbers.Length, numbers.Distinct(StringComparer.Ordinal).Count());

                var replayed = kernel.Replay();
                Assert.Equal(
                    Json(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)),
                    Json(replayed.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Value.State)));
            },
            iter: 50,
            threads: 1);

        Assert.True(postings > 0, "Some postings must commit, or the property proves nothing.");
    }

    [Fact]
    public void A_posting_followed_by_its_reversal_restores_the_entry_and_every_balance()
    {
        // [INVARIANT] bank-web "Post then reverse restores": random splits, VAT categories and amounts; the entry's state
        // (status, proposal) and the balance of every account, VAT accounts included, are what they were.
        var checkedPairs = 0;
        Gen.Select(Gen.Int[0, 8], Gen.Int[0, 11], Gen.Int[1, 3], (e, p, s) => new Step(4, e, p, s)).Array[1, 6].Sample(
            steps =>
            {
                var kernel = WithInvoices();
                Given(kernel, P, S1(), S9());
                foreach (var step in steps)
                {
                    var entries = Entries(kernel);
                    var e = entries[step.Entry % entries.Length];
                    if (e.Status != BankEntryStatus.Open)
                    {
                        continue;
                    }

                    var entryBefore = Json(e);
                    var balancesBefore = Balances(kernel);
                    var posted = Exec(kernel, P, Post(e.Entry.EntryId, Split(e.Entry.Amount, step.Split, step.Pick)));
                    Assert.True(posted.Committed, Json(posted.Errors));
                    Assert.Equal(BankEntryStatus.Posted, Entry(kernel, e.Entry.EntryId).Status);

                    Ok(kernel, P, Reverse(e.Entry.EntryId, e.Entry.BookingDate));

                    Assert.Equal(entryBefore, Json(Entry(kernel, e.Entry.EntryId)));
                    var after = Balances(kernel);
                    foreach (var account in balancesBefore.Keys.Union(after.Keys))
                    {
                        Assert.Equal(balancesBefore.GetValueOrDefault(account), after.GetValueOrDefault(account));
                    }

                    checkedPairs++;
                }
            },
            iter: 40,
            threads: 1);

        Assert.True(checkedPairs > 0, "Some postings must be reversed, or the property proves nothing.");
    }

    /// <summary>A random statement line: a non-zero amount in cents (money out when negative) and a day of November.</summary>
    private sealed record LineSpec(int Cents, int Day);

    private static readonly Gen<LineSpec> LineSpecs = Gen.Select(Gen.Int[-250_000, 250_000].Where(c => c != 0), Gen.Int[1, 30], (c, d) => new LineSpec(c, d));

    /// <summary>How each entry is cleared: by a payment, or by a posting (with a split pick), then maybe reversed and posted again.</summary>
    private sealed record Clearing(bool ByPayment, int Pick, int Split, bool ReverseAndRepost);

    private static readonly Gen<Clearing> Clearings = Gen.Select(Gen.Int[0, 3], Gen.Int[0, 11], Gen.Int[1, 3], Gen.Bool, (by, pick, split, again) => new Clearing(by == 0, pick, split, again));

    [Fact]
    public void Once_every_entry_is_cleared_the_bank_ledger_balance_is_the_last_statements_closing_balance()
    {
        // [INVARIANT] bank-web "Reconciled bank": statements imported in order from the G/L balance (0.00 for a new
        // company); every entry cleared by a payment or a posting (random splits and VAT, some reversed and posted again).
        // Then 1020 = the last closing balance, and 1310 / 2411 hold exactly the VAT of the postings that stand.
        var runs = 0;
        Gen.Select(LineSpecs.Array[1, 6].Array[1, 3], Clearings.Array[18], (statements, clearings) => (statements, clearings)).Sample(
            input =>
            {
                var kernel = WithParties();
                var opening = 0m;
                var bankRef = 0;
                for (var s = 0; s < input.statements.Length; s++)
                {
                    var lines = input.statements[s].Select(l => new BankStatementLine(new DateOnly(2026, 11, l.Day), l.Cents / 100m, null, "R" + bankRef++)).ToArray();
                    var closing = opening + lines.Sum(l => l.Amount);
                    Given(kernel, P, new ImportBankStatement(Id(), Lhv, LhvIban, "ST-" + s, Nov1, Nov30, Eur, opening, closing, lines));
                    opening = closing;
                }

                var entries = Entries(kernel);
                for (var i = 0; i < entries.Length; i++)
                {
                    var e = entries[i].Entry;
                    var how = input.clearings[i % input.clearings.Length];
                    if (how.ByPayment)
                    {
                        Ok(kernel, P, e.Amount > 0 ? BankTestData.Receive(e.Amount, e.BookingDate, bankEntryId: e.EntryId) : (Command)Pay(-e.Amount, e.BookingDate, bankEntryId: e.EntryId));
                        continue;
                    }

                    Ok(kernel, P, Post(e.EntryId, Split(e.Amount, how.Split, how.Pick)));
                    if (how.ReverseAndRepost)
                    {
                        Ok(kernel, P, Reverse(e.EntryId, e.BookingDate));
                        Ok(kernel, P, Post(e.EntryId, Split(e.Amount, 1, how.Pick + 1)));
                    }
                }

                Assert.All(Entries(kernel), e => Assert.Contains(e.Status, new[] { BankEntryStatus.Matched, BankEntryStatus.Posted }));
                Assert.Equal(opening, Balance(kernel, BankGl));

                // The VAT that stands: every posting's tax lines, minus every reversed one's.
                var standing = kernel.Log.Select(r => r.Event).OfType<BankEntryPostedToAccount>().SelectMany(p => p.TaxLines)
                    .Concat(kernel.Log.Select(r => r.Event).OfType<BankEntryPostingReversed>().SelectMany(r => r.TaxLines).Select(t => t with { TaxAccounting = -t.TaxAccounting }))
                    .ToArray();
                Assert.Equal(standing.Where(t => t.DeductibleAccount == VatDeductible).Sum(t => t.TaxAccounting), Balance(kernel, VatDeductible));
                Assert.Equal(-standing.Where(t => t.ReverseChargeAccount == VatSelfAssessed).Sum(t => t.TaxAccounting), Balance(kernel, VatSelfAssessed));
                runs++;
            },
            iter: 40,
            threads: 1);

        Assert.True(runs > 0);
    }

    [Fact]
    public void Retrying_a_posting_a_reversal_or_a_rejection_returns_its_stored_result_and_changes_nothing()
    {
        // [INVARIANT] Idempotent retries for the new commands.
        var kernel = WithS1();
        Command[] commands = [Post(E4, To(FinancialCosts)), Reverse(E4, Nov30), new RejectBankEntryProposal(Id(), E2, "no")];

        foreach (var command in commands)
        {
            var first = Ok(kernel, P, command);
            var before = (kernel.Log.Count, kernel.Journal.Count, Snapshot(kernel));

            var retry = kernel.Execute(P, CommandPlan.Of(command));

            Assert.True(retry.Duplicate && retry.Committed, $"{command.GetType().Name}: {Json(retry.Errors)}");
            Assert.Equal(Json(first.Events), Json(retry.Events));
            Assert.Equal(before, (kernel.Log.Count, kernel.Journal.Count, Snapshot(kernel)));
        }
    }
}
