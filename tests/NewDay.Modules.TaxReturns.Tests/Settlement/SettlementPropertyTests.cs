using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Settlement;

/// <summary>
/// The invariants of spec slice-4/vat-settlement over random sales and purchase invoices (EUR and USD), credit memos
/// (reverse-charged purchases included), KMD filings and amendments by hand and through the electronic channel, and
/// random accepted / rejected / failed results recorded by the system (CsCheck, in memory, the Estonian pack). Every
/// command is simulated before it is executed and both must agree; a refused command changes nothing; every refusal of
/// a <c>vat.*</c> command has an expected reason, never the settlement's. After each sequence: entries balance, replay
/// rebuilds the state, every entry is audited, and the settlement checks computed independently from the posted
/// documents' tax lines: what was not declared stays on the tax accounts, each period's unreversed settlements add up
/// to its counting filing (so amendments, also after a reversal, post only the difference), the authority holds the
/// counting filings' box 12 − 13. Every run also holds one period of only a credit memo of an earlier invoice (February
/// 2027, <see cref="LateCreditAnchorGen"/>), so that case is checked in every run, not only when the random mix reaches it.
/// </summary>
public sealed class SettlementPropertyTests(ITestOutputHelper output)
{
    private static readonly DateOnly First = new(2026, 10, 20);

    private static readonly DateOnly January = new(2027, 1, 1);

    private static readonly DateOnly February = new(2027, 2, 1);

    // Documents are dated 15 Oct – 10 Dec; January 2027 holds only credit memos of earlier invoices (LateCreditGen).
    // The random filings and results use these periods.
    private static readonly DateOnly[] Periods = [October, November, December, January];

    // February 2027 belongs to the run's late-credit anchor alone (LateCreditAnchorGen): nothing else posts or files
    // there, so its filing always commits and settles a period holding only a credit memo of an earlier invoice.
    private static readonly DateOnly[] SettledPeriods = [.. Periods, February];

    private static readonly DateOnly LastSettledDay = February.AddMonths(1).AddDays(-1);

    private static readonly Guid[] Customers = [CustomerC, CustomerD, CustomerN, CustomerX];

    private static readonly Guid[] Vendors = [VendorV, VendorW, VendorZ];

    // Small prices make per-line rounding differ from box 4's single rounding (1.02: V4b).
    private static readonly decimal[] Prices = [0.10m, 0.15m, 0.37m, 1.02m, 99.99m, 100.00m, 1234.56m];

    private static readonly string?[] SalesCategories = [null, null, EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Exempt, EstonianTaxCategories.Zero];

    private static readonly string?[] PurchaseCategories = [null, EstonianTaxCategories.Standard, EstonianTaxCategories.ReverseChargePurchase, EstonianTaxCategories.ReverseChargeEuGoods];

    private static readonly string[] VendorNumbers = ["A-1", "A-2", "A-3", "B-1", "B-2", "B-3", "C-1", "C-2"];

    /// <summary>The refusals a <c>vat.*</c> command may legitimately get in a random sequence (no period is ever closed here).</summary>
    private static readonly HashSet<string> ExpectedVatRefusals = new(StringComparer.Ordinal)
    {
        TaxReturnErrors.AlreadyFiled, TaxReturnErrors.NotFiled, TaxReturnErrors.FilingPending, TaxReturnErrors.FilingNotFound, TaxReturnErrors.FilingNotPending,
    };

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.Bool, Gen.OneOf(SalesCategories), (q, p, goods, category) =>
            goods ? Goods(q, p, category) : Services(q, p, category));

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[0, 51], Gen.Int[0, 5], SalesLineGen.Array[1, 4], Gen.Int[0, 3], (id, customer, day, back, lines, usd) =>
            (Command)new PostSalesInvoice(id, customer, First.AddDays(day), lines, DocumentDate: First.AddDays(Math.Max(0, day - back)), Currency: usd == 0 ? "USD" : null));

    // An invoice of several equal STANDARD lines: each document line rounds its tax, the posted tax line sums them, so
    // box 4 can differ from the booked tax by more than a cent per posted tax line (V4b).
    private static readonly Gen<Command> ManyLinesSaleGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers[0], Customers[1]), Gen.Int[0, 51], Gen.Int[2, 6], Gen.OneOf(1.02m, 0.37m, 0.15m), (id, customer, day, count, price) =>
            (Command)new PostSalesInvoice(id, customer, First.AddDays(day), [.. Enumerable.Range(0, count).Select(_ => Services(1m, price, EstonianTaxCategories.Standard))]));

    private static readonly Gen<PurchaseLine> PurchaseLineGen =
        Gen.Select(Gen.Int[1, 3], Gen.OneOf(Prices), Gen.Bool, Gen.OneOf(PurchaseCategories), (q, p, other, category) =>
            Bought(q, p, other ? "4100" : EstonianAccounts.Purchases, category, category is null ? EstonianPostingGroups.Services : null));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Vendors), Gen.OneOf(VendorNumbers), Gen.Int[0, 51], Gen.Int[0, 5], PurchaseLineGen.Array[1, 3], Gen.Int[0, 3], (id, vendor, number, day, back, lines, usd) =>
            (Command)new PostPurchaseInvoice(id, vendor, number, First.AddDays(Math.Max(0, day - back)), First.AddDays(day), lines, Currency: usd == 0 ? "USD" : null));

    // Purchase credit memos are drawn twice as often as sales ones, so reverse-charged purchases get credited.
    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 2], Gen.Int[1, 6], Gen.Int[0, 51], (id, kind, no, day) => kind == 0
            ? (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), First.AddDays(day))
            : new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{no}"), First.AddDays(day)));

    private static readonly Gen<Command> FilingGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.OneOf(Periods), Gen.Bool, (id, amend, period, electronic) =>
        {
            var channel = electronic ? KmdReturn.ChannelCode : null;
            return amend ? (Command)new AmendTaxReturn(id, Kmd, period, channel) : new FileTaxReturn(id, Kmd, period, channel);
        });

    private static readonly Gen<Command> ResultGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Periods), Gen.Int[1, 2], Gen.OneOf(TaxFilingOutcome.Accepted, TaxFilingOutcome.Rejected, TaxFilingOutcome.Failed), (id, period, no, outcome) =>
            (Command)new RecordTaxFilingResult(id, Kmd, period, no, outcome, outcome == TaxFilingOutcome.Accepted ? "LOCAL-1" : null, outcome == TaxFilingOutcome.Accepted ? null : ["x"]));

    private static RecordTaxFilingResult Void(DateOnly period, int filingNo) => new(Id(), Kmd, period, filingNo, TaxFilingOutcome.Rejected, null, ["x"]);

    // A void electronic filing followed by a filing by hand: file (or amend) through the channel, reject filings 1–3
    // (only the pending one is not refused), then file (or amend) again by hand: a period settles again after a reversal.
    private static readonly Gen<Command[]> VoidThenAgainGen =
        Gen.Select(Gen.OneOf(Periods), Gen.Bool, (period, amend) => new Command[]
        {
            amend ? new AmendTaxReturn(Id(), Kmd, period, KmdReturn.ChannelCode) : new FileTaxReturn(Id(), Kmd, period, KmdReturn.ChannelCode),
            Void(period, 1), Void(period, 2), Void(period, 3),
            amend ? new AmendTaxReturn(Id(), Kmd, period) : new FileTaxReturn(Id(), Kmd, period),
        });

    // A credit memo in a later period than its invoice, alone in that period (January 2027), then January filed: its
    // document lines carry the invoice's tax date, its tax lines January's (V4c, V4d).
    private static readonly Gen<Command[]> LateCreditGen =
        Gen.Select(Gen.Bool, Gen.Int[1, 6], Gen.Int[2, 28], (sales, no, day) =>
        {
            var date = new DateOnly(2027, 1, day);
            Command credit = sales
                ? new PostSalesCreditMemo(Id(), FormattableString.Invariant($"SI-{no}"), date)
                : new PostPurchaseCreditMemo(Id(), FormattableString.Invariant($"PI-{no}"), date, date, FormattableString.Invariant($"CM-{no}-{day}"));
            return new[] { credit, new FileTaxReturn(Id(), Kmd, January) };
        });

    private static Gen<Command[]> One(Gen<Command> gen) => gen.Select(c => new[] { c });

    private static readonly Gen<Command[]> Commands = Gen.Frequency(
        (4, One(SaleGen)), (2, One(ManyLinesSaleGen)), (3, One(PurchaseGen)), (2, One(CreditGen)), (4, One(FilingGen)), (2, One(ResultGen)), (1, VoidThenAgainGen), (1, LateCreditGen));

    /// <summary>
    /// The run's late-credit anchor: an invoice dated October–December, EUR or USD, whose main line always books tax,
    /// plus random lines: a sale to a domestic customer (STANDARD), a purchase from a domestic vendor (STANDARD, V4c) or
    /// a reverse-charged purchase from an EU vendor (RC-PURCHASE, V4d); its credit memo dated in February 2027; then
    /// February filed by hand or through the channel. The credit memo's invoice number is only known once the invoice
    /// is posted, so the run builds the credit memo from the posted invoice.
    /// </summary>
    private sealed record LateCreditAnchor(AnchorKind Kind, int InvoiceDay, int CreditDay, bool Usd, bool Electronic, string? SalesCategory, decimal Price, int Quantity, SalesLine[] MoreSalesLines, PurchaseLine[] MorePurchaseLines);

    private enum AnchorKind
    {
        Sale,
        Purchase,
        ReverseChargedPurchase,
    }

    private static readonly Gen<LateCreditAnchor> LateCreditAnchorGen =
        Gen.Select(Gen.OneOf(AnchorKind.Sale, AnchorKind.Purchase, AnchorKind.ReverseChargedPurchase), Gen.Int[0, 51], Gen.Int[1, 28], Gen.Int[0, 3], Gen.Bool, Gen.Select(Gen.OneOf(Prices), Gen.Int[1, 3], Gen.OneOf<string?>(null, EstonianTaxCategories.Standard)), SalesLineGen.Array[0, 2], PurchaseLineGen.Array[0, 2])
            .Select(t => new LateCreditAnchor(t.Item1, t.Item2, t.Item3, t.Item4 == 0, t.Item5, t.Item6.Item3, t.Item6.Item1, t.Item6.Item2, t.Item7, t.Item8));

    /// <summary>A run: the random chunks, and where among them the late-credit anchor goes (0 = first, length = last, uniform).</summary>
    private static readonly Gen<(Command[][] Chunks, LateCreditAnchor Anchor, int At)> RunGen =
        Commands.Array[4, 20].SelectMany(chunks => Gen.Select(LateCreditAnchorGen, Gen.Int[0, chunks.Length], (anchor, at) => (chunks, anchor, at)));

    /// <summary>One booked tax amount: the account, the ledger amount (debit positive), the document and the tax date.</summary>
    private sealed record Booked(string Account, decimal Amount, TaxDocumentRef Document, DateOnly TaxDate);

    /// <summary>What the random runs covered, over all iterations.</summary>
    private sealed class Coverage
    {
        public int FilingsCommitted { get; set; }

        public int FilingsRefused { get; set; }

        public int Settlements { get; set; }

        public int Reversals { get; set; }

        public int SettledAfterReversal { get; set; }

        public int ForeignDocuments { get; set; }

        public int ReverseChargePurchaseCredits { get; set; }

        /// <summary>Settlements of a period holding only credit memos of earlier invoices: the anchor's (one per run) and the random January ones.</summary>
        public int LateCreditSettlements { get; set; }

        /// <summary>
        /// The random January ones alone. Shown in the output but not asserted: the random mix reaches such a period in
        /// only about 6% of runs (the credited invoice must exist and January must not be filed yet), so a gate on it
        /// would be flaky again (#387); the anchor guarantees the case and is asserted in every run.
        /// </summary>
        public int RandomLateCreditSettlements { get; set; }
    }

    private static InMemoryKernel NewKernel() => EstonianKernel(
        new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)),
        new CreateCurrency(Id(), "USD", "US dollar", 2),
        new SetExchangeRate(Id(), "USD", new DateOnly(2026, 10, 1), 0.92m),
        new SetExchangeRate(Id(), "USD", new DateOnly(2026, 11, 10), 0.9137m));

    [Fact]
    public void What_was_not_declared_stays_on_the_tax_accounts_and_each_period_settles_exactly_its_counting_filing()
    {
        var coverage = new Coverage();
        RunGen.Sample(
            run =>
            {
                var kernel = NewKernel();
                var seen = new HashSet<Guid>();
                for (var i = 0; i <= run.Chunks.Length; i++)
                {
                    if (i == run.At)
                    {
                        RunAnchor(kernel, run.Anchor, coverage);
                    }

                    foreach (var command in i < run.Chunks.Length ? run.Chunks[i] : [])
                    {
                        if (seen.Add(command.CommandId))
                        {
                            RunChecked(kernel, command, coverage);
                        }
                    }
                }

                AuditAssert.EveryEntryAudited(kernel);
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
                Invariants(kernel);
            },
            iter: 60,
            threads: 1,
            print: run => Json(new { Commands = run.Chunks.SelectMany(c => c), run.Anchor, run.At }));

        output.WriteLine(Json(coverage));

        // [INVARIANT] Filings settle: no refusal for the settlement's sake (checked per command), and the runs reached
        // void filings, settlements after a reversal, foreign-currency documents and credit memos of reverse-charged
        // purchases, counted on the random commands only (the anchor runs with its own counts). A period holding only
        // credit memos of earlier invoices settles in every run (the February anchor, asserted in RunAnchor); random runs
        // add January ones when the mix reaches them.
        // Refusals of a random file/amend are often right (amending an unfiled period, filing twice); each one was
        // classified above, so here only enough filings must have committed for the checks to mean something.
        Assert.True(coverage.FilingsCommitted >= 30, $"Only {coverage.FilingsCommitted} filings committed ({coverage.FilingsRefused} refused, each for an expected reason).");
        Assert.True(coverage.Settlements > 0, "No filing settled.");
        Assert.True(coverage.Reversals > 0, $"No void filing reversed its settlement ({coverage.Settlements} settlements).");
        Assert.True(coverage.SettledAfterReversal > 0, "No period settled again after a reversal.");
        Assert.True(coverage.ForeignDocuments > 0, "No USD document was posted.");
        Assert.True(coverage.ReverseChargePurchaseCredits > 0, "No credit memo of a reverse-charged purchase was posted.");
        Assert.True(coverage.LateCreditSettlements > 0, "No period holding only credit memos of earlier invoices settled.");
    }

    /// <summary>
    /// Posts the anchor's invoice, credits it in February 2027 and files February, each through <see cref="RunChecked"/>.
    /// The invoice and the credit memo must post and February must settle: nothing else in the run touches February.
    /// The anchor's commands are checked with a throwaway <see cref="Coverage"/>, so they never satisfy the random runs'
    /// coverage gates; only its own settlement is counted, in <see cref="Coverage.LateCreditSettlements"/>.
    /// </summary>
    private static void RunAnchor(InMemoryKernel kernel, LateCreditAnchor anchor, Coverage coverage)
    {
        var own = new Coverage();
        var invoiceDate = First.AddDays(anchor.InvoiceDay);
        var creditDate = new DateOnly(2027, 2, anchor.CreditDay);
        var currency = anchor.Usd ? "USD" : null;
        var sales = anchor.Kind == AnchorKind.Sale;
        Command invoice = anchor.Kind switch
        {
            AnchorKind.Sale => new PostSalesInvoice(Id(), CustomerC, invoiceDate, [Services(anchor.Quantity, anchor.Price, anchor.SalesCategory), .. anchor.MoreSalesLines], Currency: currency),
            AnchorKind.Purchase => new PostPurchaseInvoice(Id(), VendorV, "LATE-CREDIT", invoiceDate, invoiceDate, [Bought(anchor.Quantity, anchor.Price, EstonianAccounts.Purchases, EstonianTaxCategories.Standard), .. anchor.MorePurchaseLines], Currency: currency),
            _ => new PostPurchaseInvoice(Id(), VendorW, "LATE-CREDIT", invoiceDate, invoiceDate, [Bought(anchor.Quantity, anchor.Price, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Hosting"), .. anchor.MorePurchaseLines], Currency: currency),
        };
        var posted = RunChecked(kernel, invoice, own);
        Assert.True(posted.Succeeded, $"The late-credit anchor's invoice was refused: {Json(posted.Errors)}");
        Command credit = sales
            ? new PostSalesCreditMemo(Id(), Assert.Single(EventsOf(posted).OfType<SalesInvoicePosted>()).No, creditDate)
            : new PostPurchaseCreditMemo(Id(), Assert.Single(EventsOf(posted).OfType<PurchaseInvoicePosted>()).No, creditDate, creditDate, "LATE-CREDIT-CM");
        var credited = RunChecked(kernel, credit, own);
        Assert.True(credited.Succeeded, $"The late-credit anchor's credit memo was refused: {Json(credited.Errors)}");
        if (anchor.Kind == AnchorKind.ReverseChargedPurchase)
        {
            // V4d: the reverse-charged main line books self-assessed and deductible tax, so the credit memo carries both.
            Assert.Equal(1, own.ReverseChargePurchaseCredits);
        }

        var filed = RunChecked(kernel, new FileTaxReturn(Id(), Kmd, February, anchor.Electronic ? KmdReturn.ChannelCode : null), own);
        Assert.True(filed.Succeeded, $"February (only a credit memo of an earlier invoice) was refused: {Json(filed.Errors)}");

        // [INVARIANT] A period holding only a credit memo of an earlier invoice settles: its tax lines carry February's
        // tax date (V4c, V4d), so the filing settles them; the settlement checks in Invariants cover its amounts.
        var settlement = Assert.Single(EventsOf(filed).OfType<TaxReturnSettled>());
        Assert.Equal(February, settlement.PeriodStart);
        coverage.LateCreditSettlements++;
    }

    /// <summary>
    /// Amended by docs/specs/issued-numbers-and-annex-warnings.md (#410, open question 9): a filing that leaves a party
    /// out of INF A or INF B for want of a matching registry code (e.g. X, registration C-4471901) is refused
    /// <c>vat.annex-identifier-unconfirmed</c> until it confirms the party (IN31, IN36). A filing or amendment here
    /// confirms exactly the keys its simulation is refused for, so it files as before; the keys it confirmed must be the
    /// ones the filed event records (IN32).
    /// </summary>
    private static (Command Command, string[]? Keys) Confirmed(InMemoryKernel kernel, CommandContext context, Command command)
    {
        if (command is not (FileTaxReturn or AmendTaxReturn))
        {
            return (command, null);
        }

        var probe = kernel.Simulate(context, CommandPlan.Of(command));
        var keys = probe.Errors.Where(e => e.Code == TaxReturnErrors.AnnexIdentifierUnconfirmed).Select(e => e.Args!["confirmKey"]).ToArray();
        if (keys.Length == 0)
        {
            return (command, null);
        }

        // Only the confirmation was missing: the refusal names nothing else.
        Assert.All(probe.Errors, e => Assert.Equal(TaxReturnErrors.AnnexIdentifierUnconfirmed, e.Code));
        return command switch
        {
            FileTaxReturn f => (f with { ConfirmedWarnings = keys }, keys),
            AmendTaxReturn a => (a with { ConfirmedWarnings = keys }, keys),
            _ => (command, null),
        };
    }

    /// <summary>Simulates, then executes one command; both must agree, a refusal must change nothing and have an expected reason.</summary>
    private static ExecutionResult RunChecked(InMemoryKernel kernel, Command given, Coverage coverage)
    {
        var context = given is RecordTaxFilingResult ? As(ActorKind.System) : TestContexts.Default;
        var (command, confirmed) = Confirmed(kernel, context, given);
        var plan = CommandPlan.Of(command);
        var before = StatesJson(kernel);
        var journal = kernel.Journal.Count;

        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, StatesJson(kernel));
        var executed = kernel.Execute(context, plan);

        // [INVARIANT] Simulate equals commit: the same errors, events and journal entries (dates, tax dates, lines).
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(Json(EventsOf(simulated)), Json(EventsOf(executed)));
        Assert.Equal(Json(simulated.JournalEntries.Select(Describe)), Json(executed.JournalEntries.Select(Describe)));

        var name = ContractNameAttribute.Of(command.GetType())!;
        if (!executed.Succeeded)
        {
            Assert.Equal(before, StatesJson(kernel));
            Assert.Equal(journal, kernel.Journal.Count);
            if (name.StartsWith("vat.", StringComparison.Ordinal))
            {
                // [INVARIANT] A vat.* refusal has an expected reason, never the settlement's (difference, accounts, periods).
                Assert.All(executed.Errors, e => Assert.True(ExpectedVatRefusals.Contains(e.Code), $"{name} refused with {e.Code}: {Json(executed.Errors)}"));
            }

            if (command is FileTaxReturn or AmendTaxReturn)
            {
                coverage.FilingsRefused++;
            }

            return executed;
        }

        if (EventsOf(executed).Any(e => e is TaxReturnFiled or TaxReturnAmended))
        {
            coverage.FilingsCommitted++;
            var recorded = EventsOf(executed).Where(e => e is TaxReturnFiled or TaxReturnAmended).Select(e => e switch
            {
                TaxReturnFiled f => f.ConfirmedWarnings,
                TaxReturnAmended a => a.ConfirmedWarnings,
                _ => null,
            }).Single();
            Assert.Equal(Json(confirmed), Json(recorded));
        }

        foreach (var e in EventsOf(executed))
        {
            switch (e)
            {
                case TaxReturnSettled s:
                    coverage.Settlements++;
                    if (s.PeriodStart == January)
                    {
                        coverage.LateCreditSettlements++;
                        coverage.RandomLateCreditSettlements++;
                    }

                    if (kernel.Log.Any(r => r.Event is TaxSettlementReversed v && v.PeriodStart == s.PeriodStart && v.FilingNo < s.FilingNo))
                    {
                        coverage.SettledAfterReversal++;
                    }

                    break;
                case TaxSettlementReversed:
                    coverage.Reversals++;
                    break;
                case SalesInvoicePosted { Currency: "USD" }:
                case PurchaseInvoicePosted { Currency: "USD" }:
                    coverage.ForeignDocuments++;
                    break;
                case PurchaseCreditMemoPosted m when m.TaxLines.Any(t => t.Treatment == TaxTreatment.ReverseCharge && t.AmountAccounting != 0m):
                    coverage.ReverseChargePurchaseCredits++;
                    break;
            }
        }

        return executed;
    }

    private static object Describe(JournalEntry e) => new
    {
        e.PostingDate,
        e.DocumentNo,
        Lines = e.Lines.Select(l => new { l.Account, l.Amount.Amount, l.TaxDate }),
    };

    private static void Invariants(InMemoryKernel kernel)
    {
        var booked = BookedTax(kernel);
        var settled = kernel.Log.Select(e => e.Event).OfType<TaxReturnSettled>().ToArray();
        var reversed = kernel.Log.Select(e => e.Event).OfType<TaxSettlementReversed>().ToArray();

        // [INVARIANT] Every settlement entry balances, has no zero line, keeps the specified line order, is posted as
        // stated, and its tax-account lines carry the period's last day as tax date (reversals too).
        foreach (var s in settled)
        {
            Assert.Equal(0m, s.Lines.Sum(l => l.Amount));
            Assert.DoesNotContain(s.Lines, l => l.Amount == 0m);
            var accounts = s.Lines.Select(l => l.Account).ToArray();
            var tax = accounts.Where(a => a != Rounding && a != Authority).ToArray();
            Assert.Equal(tax.Order(StringComparer.Ordinal), tax);
            string[] order = [.. tax, .. accounts.Where(a => a == Rounding), .. accounts.Where(a => a == Authority)];
            Assert.Equal(order, accounts);
            Assert.Equal(-s.Payable, s.Lines.Where(l => l.Account == Authority).Sum(l => l.Amount));
        }

        foreach (var (period, documentNo, postingDate, lines) in settled.Select(s => (s.PeriodStart, s.DocumentNo, s.PostingDate, s.Lines))
            .Concat(reversed.Select(r => (r.PeriodStart, r.DocumentNo, r.PostingDate, r.Lines))))
        {
            var entry = Assert.Single(kernel.Journal, p => p.Entry.DocumentNo == documentNo && p.Entry.PostingDate == postingDate && Json(LinesOf(p.Entry)) == Json(lines));
            var periodEnd = period.AddMonths(1).AddDays(-1);
            Assert.All(entry.Entry.Lines.Where(l => TaxAccounts.Contains(l.Account)), l => Assert.Equal(periodEnd, l.TaxDate ?? entry.Entry.PostingDate));
        }

        // [INVARIANT] At most one settlement per filing; a reversal only of a settled filing that is void, at most once,
        // negating it.
        Assert.Equal(settled.Length, settled.Select(s => (s.PeriodStart, s.FilingNo)).Distinct().Count());
        Assert.Equal(reversed.Length, reversed.Select(r => (r.PeriodStart, r.FilingNo)).Distinct().Count());
        foreach (var r in reversed)
        {
            var original = Assert.Single(settled, s => s.PeriodStart == r.PeriodStart && s.FilingNo == r.FilingNo);
            Assert.Equal(Json(Negated(original.Lines)), Json(r.Lines));
            var filing = Period(kernel, Kmd, r.PeriodStart)!.Filings.Single(f => f.FilingNo == r.FilingNo);
            Assert.True(filing.Status is TaxFilingStatus.Rejected or TaxFilingStatus.Failed, $"Filing {r.FilingNo} of {r.PeriodStart:yyyy-MM} was reversed but is {filing.Status}.");
        }

        var uncovered = new List<Booked>();
        foreach (var period in SettledPeriods)
        {
            var periodEnd = period.AddMonths(1).AddDays(-1);
            var inPeriod = booked.Where(b => b.TaxDate >= period && b.TaxDate <= periodEnd).ToArray();
            var counting = Period(kernel, Kmd, period)?.Filings.LastOrDefault(f => f.Status is TaxFilingStatus.FiledByHand or TaxFilingStatus.Pending or TaxFilingStatus.Accepted);
            var sources = counting?.Return.Boxes.SelectMany(b => b.Sources).Select(s => new TaxDocumentRef(s.DocumentKind, s.DocumentNo)).ToHashSet() ?? [];
            var covered = inPeriod.Where(b => sources.Contains(b.Document)).ToArray();
            uncovered.AddRange(inPeriod.Where(b => !sources.Contains(b.Document)));
            TaxSettlementLine[] ofPeriod =
            [
                .. settled.Where(s => s.PeriodStart == period).SelectMany(s => s.Lines),
                .. reversed.Where(r => r.PeriodStart == period).SelectMany(r => r.Lines),
            ];

            // [INVARIANT] Amendments post only the difference (also after a reversal): the period's unreversed
            // settlements add up to its counting filing, per tax account and on the authority account.
            foreach (var account in TaxAccounts)
            {
                var settledOnAccount = ofPeriod.Where(l => l.Account == account).Sum(l => l.Amount);
                var coveredOnAccount = covered.Where(b => b.Account == account).Sum(b => b.Amount);
                Assert.True(settledOnAccount == -coveredOnAccount, $"{period:yyyy-MM} account {account}: settled {Text2(settledOnAccount)}, covered tax {Text2(coveredOnAccount)}.");
            }

            var declared = counting is null ? 0m : Box(counting.Return, "12") - Box(counting.Return, "13");
            var toAuthority = ofPeriod.Where(l => l.Account == Authority).Sum(l => l.Amount);
            Assert.True(toAuthority == -declared, $"{period:yyyy-MM}: the authority got {Text2(toAuthority)}, the counting filing declares {Text2(declared)}.");
        }

        // [INVARIANT] What was not declared stays on the tax accounts (periods not filed or void, late documents, lines
        // dated outside October–February).
        uncovered.AddRange(booked.Where(b => b.TaxDate < October || b.TaxDate > LastSettledDay));
        foreach (var account in TaxAccounts)
        {
            var notDeclared = uncovered.Where(b => b.Account == account).Sum(b => b.Amount);
            Assert.True(Balance(kernel, account) == notDeclared, $"Account {account}: balance {Text2(Balance(kernel, account))}, not declared {Text2(notDeclared)}.");
        }
    }

    /// <summary>The tax every posted document booked, per account, from the posted events (independent of the module).</summary>
    private static Booked[] BookedTax(InMemoryKernel kernel)
    {
        var all = new List<Booked>();
        foreach (var @event in kernel.Log.Select(e => e.Event))
        {
            switch (@event)
            {
                case SalesInvoicePosted i:
                    all.AddRange(i.TaxLines.Where(t => t.Account is not null && t.AmountAccounting != 0m)
                        .Select(t => new Booked(t.Account!, -t.AmountAccounting, new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, i.No), t.TaxDate)));
                    break;
                case SalesCreditMemoPosted m:
                    all.AddRange(m.TaxLines.Where(t => t.Account is not null && t.AmountAccounting != 0m)
                        .Select(t => new Booked(t.Account!, t.AmountAccounting, new TaxDocumentRef(TaxDocumentKinds.SalesCreditMemo, m.No), t.TaxDate)));
                    break;
                case PurchaseInvoicePosted i:
                    AddPurchase(all, i.TaxLines, new TaxDocumentRef(TaxDocumentKinds.PurchaseInvoice, i.No), 1m);
                    break;
                case PurchaseCreditMemoPosted m:
                    AddPurchase(all, m.TaxLines, new TaxDocumentRef(TaxDocumentKinds.PurchaseCreditMemo, m.No), -1m);
                    break;
            }
        }

        return [.. all];

        static void AddPurchase(List<Booked> all, IReadOnlyList<PostedPurchaseTaxLine> lines, TaxDocumentRef doc, decimal sign)
        {
            foreach (var t in lines.Where(t => t.AmountAccounting != 0m))
            {
                if (t.DeductibleAccount is { } deductible)
                {
                    all.Add(new Booked(deductible, sign * t.AmountAccounting, doc, t.TaxDate));
                }

                if (t.ReverseChargeAccount is { } selfAssessed)
                {
                    all.Add(new Booked(selfAssessed, -sign * t.AmountAccounting, doc, t.TaxDate));
                }
            }
        }
    }
}
