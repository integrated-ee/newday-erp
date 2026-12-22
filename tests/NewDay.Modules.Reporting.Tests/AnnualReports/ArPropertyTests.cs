using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md invariants AR100–AR105 and the property scenario AR59 (#89, increment A), in memory over
/// random balanced books in cents on the T-AR chart (every account mapped by default unless a test adds others).
/// </summary>
public sealed class ArPropertyTests
{
    private static readonly string[] Chart = [Bank, Receivables, Payables, Vat, Capital, Retained, Revenue, OtherIncome, Purchases, Salaries];

    private static readonly string[] IncomeAndExpense = [Revenue, OtherIncome, Purchases, Salaries];

    /// <summary>AR104's extra accounts, which T-AR's default mapping does not cover.</summary>
    private static readonly (string No, string Name, AccountCategory Category)[] Unmapped =
        [("1700", "Equipment", AccountCategory.Asset), ("3900", "Sundry income", AccountCategory.Income), ("4900", "Sundry costs", AccountCategory.Expense)];

    private sealed record Posting(DateOnly Date, TestLine[] Lines);

    private static Gen<TestLine> LineGen(string[] accounts) =>
        Gen.Select(Gen.OneOf(accounts), Gen.Int[-500_000, 500_000], (account, cents) => new TestLine(account, cents == 0 ? 0.01m : cents / 100m));

    private static Gen<Posting> PostingGen(int year, string[] accounts) =>
        Gen.Select(Gen.Int[0, 364], LineGen(accounts).Array[1, 3], Gen.OneOf(accounts), (day, lines, balancing) =>
        {
            var sum = lines.Sum(l => l.Amount);
            TestLine[] all = sum == 0 ? lines : [.. lines, new TestLine(balancing, -sum)];
            return new Posting(new DateOnly(year, 1, 1).AddDays(day), all);
        });

    /// <summary>Random books of a year; the first posting always touches revenue, so a year-end close has a result to close.</summary>
    private static Gen<Posting[]> BooksGen(int year, string[] accounts, int max = 8) =>
        Gen.Select(Gen.Int[1, 1_000_000], PostingGen(year, accounts).Array[1, max], Gen.Int[0, 364], (cents, rest, day) =>
            (Posting[])[new Posting(new DateOnly(year, 1, 1).AddDays(day), [new TestLine(Bank, cents / 100m), new TestLine(Revenue, -cents / 100m)]), .. rest]);

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>The chart (and fiscal years) with the given postings, committed in order with fixed ids; the periods closed after.</summary>
    private static InMemoryKernel Kernel(Posting[] y2026, Posting[]? y2025 = null, bool close2025 = false, bool unmapped = false, TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var context = TestContexts.Default;
        var kernel = Givens(new ArSetup(FiscalYear2025: y2025 is not null, Entries: false, ClosePeriods: false), clock);
        if (unmapped)
        {
            Run(kernel, [.. Unmapped.Select((a, i) => (Command)Account(a.No, a.Name, a.Category, Fixed(900 + i)))]);
        }

        Posting[] all = [.. y2025 ?? [], .. y2026];
        for (var i = 0; i < all.Length; i++)
        {
            clock.Now = LaterAt.AddSeconds(i + 1);
            Run(kernel, Entry(Fixed(1000 + i), all[i].Date, $"R-{i}", all[i].Lines));
        }

        clock.Now = LaterAt.AddHours(1);
        Run(kernel, [.. y2025 is null ? [] : YearEndLedgerData.CloseMonths(11, 2025), .. YearEndLedgerData.CloseMonths(11), new SetLedgerSetup(Fixed(890), YearEndResultAccount: Retained)]);
        if (close2025)
        {
            clock.Now = LaterAt.AddHours(2);
            Run(kernel, new CloseFiscalYear(Fixed(891), Y2025));
        }

        clock.Now = LaterAt.AddHours(3);
        return kernel;
    }

    private static decimal Net(IEnumerable<Posting> postings, params string[] accounts) =>
        postings.SelectMany(p => p.Lines).Where(l => accounts.Contains(l.Account)).Sum(l => l.Amount);

    private static AnnualReportPreview Read(InMemoryKernel kernel, DateTimeOffset? knownAt = null) => Sync(Ar1(kernel, knownAt: knownAt));

    [Fact]
    public void AR59_every_line_amount_is_the_exact_sum_of_the_posted_cents_of_its_accounts()
    {
        // [SCENARIO] AR59 (property): no rounding step anywhere.
        BooksGen(2026, Chart).Sample(books =>
        {
            var preview = Read(Kernel(books));

            var expected = new (string Code, decimal Amount)[]
            {
                ("CASH", Net(books, Bank)), ("RECEIVABLES", Net(books, Receivables)), ("PAYABLES", -Net(books, Payables, Vat)),
                ("CAPITAL", -Net(books, Capital)), ("RETAINED", -Net(books, Retained)), ("RESULT", -Net(books, IncomeAndExpense)),
                ("REVENUE", -Net(books, Revenue)), ("OTHER_INCOME", -Net(books, OtherIncome)), ("MATERIALS", -Net(books, Purchases)), ("STAFF", -Net(books, Salaries)),
            };
            foreach (var (code, amount) in expected)
            {
                Assert.True(Current(preview, code) == amount, $"{code}: expected {amount}, got {Current(preview, code)}");
            }

            Assert.All(Lines(preview).Where(l => l.Current is not null), l => Assert.Equal(decimal.Round(l.Current!.Value, 2), l.Current!.Value));
        }, iter: 40);
    }

    [Fact]
    public void AR100_closing_reopening_and_closing_again_never_changes_the_statements_or_the_file()
    {
        // [INVARIANT] AR100.
        BooksGen(2026, Chart).Sample(books =>
        {
            var clock = new TestClock(SetupAt);
            var kernel = Kernel(books, clock: clock);
            var open = Read(kernel);

            clock.Now = LaterAt.AddDays(1);
            Run(kernel, new CloseFiscalYear(Id(), Y2026));
            var closed = Read(kernel);
            clock.Now = LaterAt.AddDays(2);
            Run(kernel, new ReopenFiscalYear(Id(), Y2026, "Late supplier invoice"));
            var reopened = Read(kernel);
            clock.Now = LaterAt.AddDays(3);
            Run(kernel, new CloseFiscalYear(Id(), Y2026));
            var closedAgain = Read(kernel);

            Assert.NotNull(open.File);
            foreach (var preview in new[] { closed, reopened, closedAgain })
            {
                Assert.Equal(Values(open), Values(preview));
                Assert.Equal(open.File!.Content, preview.File!.Content);
            }

            Assert.Contains(AnnualReportErrors.YearNotClosed, Codes(open.Warnings));
            Assert.DoesNotContain(AnnualReportErrors.YearNotClosed, Codes(closed.Warnings));
        }, iter: 12);
    }

    [Fact]
    public void AR101_the_same_books_give_byte_identical_files_on_two_instances_twice_and_at_a_later_known_at()
    {
        // [INVARIANT] AR101.
        BooksGen(2026, Chart).Sample(books =>
        {
            var one = Kernel(books);
            var two = Kernel(books);

            var first = Read(one);
            var again = Read(one);
            var later = Read(one, knownAt: LaterAt.AddHours(3).AddMinutes(1));
            var elsewhere = Read(two);

            foreach (var preview in new[] { again, later, elsewhere })
            {
                Assert.Equal(Bytes(first.File!), Bytes(preview.File!));
                Assert.Equal(first.File!.Sha256, preview.File!.Sha256);
                Assert.Equal(Values(first), Values(preview));
            }
        }, iter: 15);
    }

    [Fact]
    public void AR102_balanced_books_with_every_account_mapped_and_earlier_years_closed_pass_both_checks()
    {
        // [INVARIANT] AR102: both columns from the books (2025 closed).
        Gen.Select(BooksGen(2025, Chart, 5), BooksGen(2026, Chart)).Sample((y2025, y2026) =>
        {
            var preview = Read(Kernel(y2026, y2025, close2025: true));

            Assert.Empty(preview.Errors);
            Assert.NotNull(preview.File);
            Assert.Equal(AnnualReportComparativesSource.Books, preview.PriorYear.Source);
            Assert.Equal(Current(preview, "ASSETS"), Current(preview, "LIAB_EQ"));
            Assert.Equal(Current(preview, "RESULT"), Current(preview, "PROFIT"));
            Assert.Equal(Prior(preview, "ASSETS"), Prior(preview, "LIAB_EQ"));
            Assert.Equal(Prior(preview, "RESULT"), Prior(preview, "PROFIT"));
            // The 2025 result sits in RETAINED (2950) in 2026, not in RESULT.
            Assert.Equal(-Net(y2025, IncomeAndExpense), Prior(preview, "RESULT"));
            Assert.Equal(-Net(y2026, IncomeAndExpense), Current(preview, "RESULT"));
        }, iter: 12);
    }

    [Fact]
    public void AR103_every_amount_from_the_books_is_the_sum_of_its_explained_legs_and_every_total_its_formula()
    {
        // [INVARIANT] AR103.
        Gen.Select(BooksGen(2025, Chart, 4), BooksGen(2026, Chart, 6)).Sample((y2025, y2026) =>
        {
            var kernel = Kernel(y2026, y2025, close2025: true);
            var preview = Read(kernel);

            foreach (var line in Lines(preview).Where(l => l.Kind is AnnualReportLineKind.Mapped or AnnualReportLineKind.YearResult))
            {
                foreach (var amount in new[] { line.Current!, line.Prior! })
                {
                    Assert.NotEmpty(amount.Legs);
                    var explained = amount.Legs.Sum(leg => Sync(ExplainAsync(kernel, leg)).Amount);
                    Assert.True(explained == amount.Value, $"{line.Code}: the legs explain to {explained}, the line shows {amount.Value}");
                }
            }

            foreach (var column in new Func<AnnualReportPreview, string, decimal?>[] { Current, Prior })
            {
                Assert.Equal(column(preview, "CASH") + column(preview, "RECEIVABLES"), column(preview, "ASSETS"));
                Assert.Equal(column(preview, "CAPITAL") + column(preview, "RETAINED") + column(preview, "RESULT"), column(preview, "EQUITY"));
                Assert.Equal(column(preview, "PAYABLES") + column(preview, "EQUITY"), column(preview, "LIAB_EQ"));
                Assert.Equal(column(preview, "REVENUE") + column(preview, "OTHER_INCOME") + column(preview, "MATERIALS") + column(preview, "STAFF"), column(preview, "PROFIT"));
            }
        }, iter: 8);
    }

    [Fact]
    public void AR104_every_account_with_an_amount_is_on_exactly_one_line_or_reported_exactly_once()
    {
        // [INVARIANT] AR104: books over the chart and three accounts the default mapping does not cover; sometimes the
        // company maps 1700 to a line.
        string[] accounts = [.. Chart, .. Unmapped.Select(a => a.No)];
        string[] reports = [AnnualReportErrors.AccountUnmapped, AnnualReportErrors.MappingWrongStatement, AnnualReportErrors.MappingLineRetired];
        Gen.Select(BooksGen(2026, accounts), Gen.OneOf<string?>(null, "CASH", "RECEIVABLES")).Sample((books, equipmentLine) =>
        {
            var kernel = Kernel(books, unmapped: true);
            if (equipmentLine is not null)
            {
                Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput("1700", equipmentLine)]));
            }

            var preview = Read(kernel);
            var mapped = Lines(preview).Where(l => l.Kind == AnnualReportLineKind.Mapped).ToArray();

            foreach (var account in accounts.Where(a => Net(books, a) != 0))
            {
                var onLines = mapped.Count(l => l.Current!.Legs.Any(leg => leg.Accounts.Contains(account)));
                var reported = preview.Errors.Count(e => reports.Contains(e.Code) && Arg(e, "account") == account);
                Assert.True(
                    (onLines == 1 && reported == 0) || (onLines == 0 && reported == 1),
                    $"Account {account} ({Net(books, account)}) is on {onLines} line(s) and reported {reported} time(s): {Json(preview.Errors)}");
            }
        }, iter: 25);
    }

    [Fact]
    public void AR105_remapping_between_two_operands_of_one_total_leaves_the_totals_unchanged()
    {
        // [INVARIANT] AR105: CASH and RECEIVABLES (both Debit) under ASSETS.
        Gen.Select(BooksGen(2026, Chart), Gen.Bool).Sample((books, moveBank) =>
        {
            var kernel = Kernel(books);
            var before = Read(kernel);
            Run(kernel, new SetAnnualReportMapping(Id(), Definition, [moveBank ? new AnnualReportMappingRowInput(Bank, "RECEIVABLES") : new AnnualReportMappingRowInput(Receivables, "CASH")]));

            var after = Read(kernel);

            foreach (var total in new[] { "ASSETS", "EQUITY", "LIAB_EQ", "PROFIT", "RESULT" })
            {
                Assert.Equal(Current(before, total), Current(after, total));
            }

            Assert.Equal(moveBank ? 0m : Net(books, Bank) + Net(books, Receivables), Current(after, "CASH"));
            Assert.Equal(moveBank ? Net(books, Bank) + Net(books, Receivables) : 0m, Current(after, "RECEIVABLES"));
        }, iter: 20);
    }

    // ---- Increment C: the filing (decisions 8 and 17) ----------------------------------------------------------------

    [Fact]
    public void Decision8_the_handlers_file_is_the_previews_for_any_books_open_or_closed()
    {
        // [INVARIANT] AR65's "equal to the handler's": the preview's batch and the handler's LedgerBalances sum the same lines.
        Gen.Select(BooksGen(2026, Chart), BooksGen(2025, Chart, max: 4), Gen.Bool, Gen.Bool).Sample((books, prior, with2025, close2026) =>
        {
            var kernel = Kernel(books, with2025 ? prior : null, close2025: with2025);
            if (close2026)
            {
                Run(kernel, new CloseFiscalYear(Id(), Y2026));
            }

            var preview = Read(kernel);
            Assert.True(preview.File is not null, "Every account is mapped, so there is a file; got " + Json(preview.Errors));

            var filed = ArFilingData.Filed(ArFilingData.SimulateThenFile(kernel, ArFilingData.FilingOf(preview.File!.Sha256)));

            Assert.Equal((preview.File.Content, preview.File.Sha256, preview.File.FileName), (filed.Content, filed.Sha256, filed.FileName));
        }, iter: 25);
    }

    [Fact]
    public void Decision17_filings_are_numbered_from_1_without_gaps_and_never_change_whatever_happens_between()
    {
        // [INVARIANT] Refused filings, retries and postings between filings neither use a number nor touch a filed file.
        Gen.Int[0, 3].Array[1, 12].Sample(steps =>
        {
            var kernel = Givens();
            var expected = new List<AnnualReportFile>();
            RecordAnnualReportFiling? last = null;
            foreach (var step in steps)
            {
                switch (step)
                {
                    case 0:
                        Run(kernel, ArFilingData.LatePosting($"GJ-{Id():N}"));
                        break;
                    case 1:
                        Assert.False(kernel.Execute(TestContexts.Default, CommandPlan.Of(ArFilingData.FilingOf(ArFilingData.OtherHash))).Committed);
                        break;
                    case 2 when last is not null:
                        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(last)).Duplicate);
                        break;
                    default:
                        var file = Read(kernel).File!;
                        last = ArFilingData.FilingOf(file.Sha256);
                        expected.Add(file);
                        Assert.Equal(expected.Count, ArFilingData.Filed(ArFilingData.SimulateThenFile(kernel, last)).FilingNo);
                        break;
                }
            }

            var filings = kernel.State<AnnualReportYearState>(ArFilingData.YearStream())?.Filings ?? [];
            Assert.Equal(expected.Select((f, i) => (i + 1, f)), filings.Select(f => (f.FilingNo, f.File)));
        }, iter: 25);
    }
}
