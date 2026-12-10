using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 8 (R90–R96) over random balanced entries on the framework chart and
/// random sales, purchases and payments on the Estonian pack (CsCheck, in memory). <see cref="KernelProperties.Check"/>
/// also proves for every sequence that simulate equals execute, every entry balances and replay rebuilds identical
/// state (definitions included).
/// </summary>
public sealed class ReportingPropertyTests
{
    private static readonly string[] Chart = [Bank, Receivables, Payables, Vat, Capital, Revenue, OtherIncome, Purchases, Salaries];
    private static readonly string?[] Depts = [null, "SALES", "ADMIN"];

    private static readonly Gen<TestLine> LineGen =
        Gen.Select(Gen.OneOf(Chart), Gen.Int[-500_000, 500_000], Gen.OneOf(Depts), (account, cents, dept) => new TestLine(account, cents / 100m, dept));

    /// <summary>A balanced entry: 1–3 random lines and one line on a random account that balances them, dated in 2026.</summary>
    private static readonly Gen<PostTestEntry> EntryGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 364], LineGen.Array[1, 3], Gen.OneOf(Chart), Gen.OneOf(Depts), (id, day, lines, balancing, dept) =>
            new PostTestEntry(id, new DateOnly(2026, 1, 1).AddDays(day), "T-" + day.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. lines, new TestLine(balancing, -lines.Sum(l => l.Amount), dept)]));

    private static readonly Gen<Command> DefinitionGen =
        Gen.Select(Gen.Guid, Gen.OneOf("PL", "PL2"), Gen.OneOf("4*", "4000", "category:Expense"), (id, code, expenses) => (Command)(Pl(id, expenses: expenses) with { Code = code }));

    private static readonly Gen<Command> FrameworkCommands = Gen.OneOf(EntryGen.Select(e => (Command)e), EntryGen.Select(e => (Command)e), EntryGen.Select(e => (Command)e), DefinitionGen);

    private static readonly (DateOnly From, DateOnly To)[] Periods =
    [
        (D(3, 1), D(3, 31)), (D(1, 1), D(6, 30)), (D(7, 15), D(12, 31)), (D(2, 28), D(2, 28)),
    ];

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static ReportResult RunSync(InMemoryKernel kernel, string code, ReportParameters parameters) => Sync(Reports(kernel).RunAsync(code, parameters, CancellationToken.None));

    private static decimal LedgerBalance(InMemoryKernel kernel, string account, DateOnly to) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= to).SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);

    private static decimal Value(ReportResultRow row, string column) => Assert.Single(row.Cells, c => c.Column == column).Amount ?? throw new InvalidOperationException($"{row.Code}/{column} is empty.");

    [Fact]
    public void R90_the_trial_balance_balances_and_each_account_adds_up() =>
        KernelProperties.Check(WithChart, FrameworkCommands, kernel =>
        {
            foreach (var (from, to) in Periods)
            {
                var tb = RunSync(kernel, StandardReports.TrialBalance, Period(from, to));
                var total = Assert.Single(tb.Rows, r => r.Code == "ACCOUNTS");
                Assert.Equal(0m, Value(total, "OPENING"));
                Assert.Equal(0m, Value(total, "NET"));
                Assert.Equal(0m, Value(total, "CLOSING"));
                Assert.Equal(Value(total, "DEBIT"), Value(total, "CREDIT"));

                var accounts = tb.Rows.Where(r => r.Parent == "ACCOUNTS").ToArray();
                Assert.Equal(accounts.Select(r => r.Account), accounts.Select(r => r.Account).Order(StringComparer.Ordinal));
                foreach (var row in accounts)
                {
                    Assert.Equal(Value(row, "OPENING") + Value(row, "NET"), Value(row, "CLOSING"));
                    Assert.Equal(Value(row, "DEBIT") - Value(row, "CREDIT"), Value(row, "NET"));
                    Assert.Equal(LedgerBalance(kernel, row.Account!, to), Value(row, "CLOSING"));
                    Assert.Contains(row.Cells, c => c.Amount != 0m);
                }

                // Every account with a non-zero closing balance is listed.
                foreach (var account in Chart.Where(a => LedgerBalance(kernel, a, to) != 0m))
                {
                    Assert.Contains(accounts, r => r.Account == account);
                }

                Assert.Equal(accounts.Sum(r => Value(r, "DEBIT")), Value(total, "DEBIT"));
            }
        },
        iterations: 60,
        maxLength: 12);

    [Fact]
    public void R91_the_balance_sheet_balances_and_its_result_is_the_year_to_date_result() =>
        KernelProperties.Check(WithChart, FrameworkCommands, kernel =>
        {
            foreach (var to in new[] { D(1, 31), D(3, 31), D(6, 30), D(12, 31) })
            {
                var bs = RunSync(kernel, StandardReports.BalanceSheet, Period(null, to));
                Assert.Empty(bs.Checks.UnbalancedColumns);
                var assets = Value(Assert.Single(bs.Rows, r => r.Code == "ASSETS"), "BALANCE");
                var liabEquity = Value(Assert.Single(bs.Rows, r => r.Code == "LIAB_EQUITY"), "BALANCE");
                Assert.Equal(assets, liabEquity);

                var @is = RunSync(kernel, StandardReports.IncomeStatement, Period(new DateOnly(to.Year, to.Month, 1), to));
                Assert.Equal(Value(Assert.Single(@is.Rows, r => r.Code == "RESULT"), "YTD"), Value(Assert.Single(bs.Rows, r => r.Code == "RESULT"), "BALANCE"));
            }
        },
        iterations: 60,
        maxLength: 12);

    [Fact]
    public void R92_a_report_known_at_T_equals_the_report_of_what_was_committed_by_T() =>
        Gen.Select(EntryGen.Array[1, 10], Gen.Int[0, 10]).Sample(
            sample =>
            {
                var (entries, cut) = sample;
                cut = Math.Min(cut, entries.Length);

                var all = KernelWith(entries);
                var some = KernelWith(entries[..cut]);
                var knownAt = cut == 0 ? SetupAt : CommitOf(cut);

                foreach (var code in new[] { StandardReports.TrialBalance, StandardReports.IncomeStatement })
                {
                    var asKnown = RunSync(all, code, Period(D(1, 1), D(12, 31), knownAt));
                    var committed = RunSync(some, code, Period(D(1, 1), D(12, 31)));
                    Assert.Equal(Text(Rows(committed)), Text(Rows(asKnown)));
                    Assert.Equal(committed.JournalPosition, asKnown.JournalPosition);
                }
            },
            iter: 60,
            threads: 1);

    /// <summary>The framework chart, then each entry committed at 09:01, 09:02, … on 1 May (only the first 59 have distinct minutes).</summary>
    private static InMemoryKernel KernelWith(PostTestEntry[] entries)
    {
        var clock = new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, Setup());
        for (var i = 0; i < entries.Length; i++)
        {
            clock.Now = CommitOf(i + 1);
            Given(kernel, entries[i]);
        }

        return kernel;
    }

    [Fact]
    public void R93_every_cell_explains_to_exactly_its_amount() =>
        KernelProperties.Check(WithChart, FrameworkCommands, kernel =>
        {
            var reports = Reports(kernel);
            foreach (var (code, parameters) in new[]
            {
                (StandardReports.TrialBalance, Period(D(3, 1), D(6, 30))),
                (StandardReports.IncomeStatement, Period(D(4, 1), D(4, 30))),
                (StandardReports.TrialBalance, Period(D(1, 1), D(12, 31), null, new DimensionFilter("DEPT", "ADMIN"))),
            })
            {
                var result = Sync(reports.RunAsync(code, parameters, CancellationToken.None));
                foreach (var row in result.Rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        if (cell.Query.Measure == CellMeasure.Formula)
                        {
                            Assert.NotEmpty(cell.Query.Operands);
                            continue;
                        }

                        var explained = Sync(reports.ExplainCellAsync(cell.Query, ExplainRequest.MaxEntriesLimit, CancellationToken.None));
                        Assert.False(explained.Truncated);
                        var sign = cell.Query.FlipSign ? -1m : 1m;
                        var lines = explained.Lines.Sum(l => l.Amount);
                        var measured = cell.Query.Measure == CellMeasure.Credit ? -lines : lines;
                        Assert.Equal(cell.Amount, explained.Amount);
                        Assert.Equal(cell.Amount, sign * measured);
                        Assert.Equal(cell.Amount, sign * explained.Accounts.Sum(a => a.Amount));
                        Assert.All(explained.Lines, l => Assert.Contains(l.Account, cell.Query.Accounts));
                        if (cell.Query.Measure == CellMeasure.Debit)
                        {
                            Assert.All(explained.Lines, l => Assert.True(l.Amount > 0m));
                        }
                        else if (cell.Query.Measure == CellMeasure.Credit)
                        {
                            Assert.All(explained.Lines, l => Assert.True(l.Amount < 0m));
                        }
                    }
                }

                if (code == StandardReports.IncomeStatement)
                {
                    foreach (var column in new[] { "PERIOD", "YTD" })
                    {
                        Assert.Equal(
                            Value(Assert.Single(result.Rows, r => r.Code == "INCOME"), column) - Value(Assert.Single(result.Rows, r => r.Code == "EXPENSES"), column),
                            Value(Assert.Single(result.Rows, r => r.Code == "RESULT"), column));
                    }
                }
            }
        },
        iterations: 30,
        maxLength: 8);

    [Fact]
    public void R94_the_G_L_detail_ties_to_the_trial_balance() =>
        KernelProperties.Check(WithChart, FrameworkCommands, kernel =>
        {
            var reports = Reports(kernel);
            foreach (var (from, to) in Periods)
            {
                var tb = Sync(reports.RunAsync(StandardReports.TrialBalance, Period(from, to), CancellationToken.None));
                var detail = Sync(reports.GlDetailAsync(new GlDetailRequest(from, to, Limit: 5000), CancellationToken.None));
                Assert.Null(detail.Next);

                foreach (var row in tb.Rows.Where(r => r.Parent == "ACCOUNTS"))
                {
                    var account = Assert.Single(detail.Accounts, a => a.Account == row.Account);
                    Assert.Equal(
                        (Value(row, "OPENING"), Value(row, "DEBIT"), Value(row, "CREDIT"), Value(row, "CLOSING")),
                        (account.Opening, account.Debit, account.Credit, account.Closing));
                }

                foreach (var account in detail.Accounts)
                {
                    var running = account.Opening;
                    foreach (var line in account.Lines)
                    {
                        running += line.Amount;
                        Assert.Equal(running, line.Balance);
                        Assert.InRange(line.PostingDate, from, to);
                    }

                    Assert.Equal(account.Closing, running);
                    Assert.Equal(account.Debit, account.Lines.Where(l => l.Amount > 0m).Sum(l => l.Amount));
                    Assert.Equal(account.Credit, -account.Lines.Where(l => l.Amount < 0m).Sum(l => l.Amount));
                }
            }
        },
        iterations: 40,
        maxLength: 10);

    // ---- R95: aged reports reconcile to the control accounts --------------------------------------------------

    private static readonly Guid[] Customers = [AgedTestData.CustomerC, AgedTestData.CustomerD];
    private static readonly string?[] Currencies = [null, "USD"];
    private static readonly string[] Invoices = ["SI-4", "SI-5", "SI-6", "SI-7", "SI-8"];
    private static readonly string[] Bills = ["PI-2", "PI-3"];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 10).Select(i => new Guid($"a9ed0000-0000-4000-8000-{i:D12}"))];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    private static Gen<PaymentApplication[]> Applications(string[] items, int min) =>
        Gen.Select(Gen.OneOf(items), Gen.OneOf(Gen.Const((decimal?)null), Gen.Int[1, 30_000].Select(c => (decimal?)(c / 100m))), (no, amount) => new PaymentApplication(no, amount)).Array[min, 2];

    private static readonly Gen<Command> AgedCommands = Gen.OneOf(
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 20), Gen.Int[1, 50_000], Gen.OneOf(Currencies), (id, customer, day, cents, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [AgedTestData.Line(1m, cents / 100m)], Currency: currency)),
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Invoices, 0), (id, customer, day, amount, currency, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, AgedTestData.Bank, amount, currency, null, apps.Length == 0 ? null : apps)),
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            (Command)new PostPurchaseInvoice(id, AgedTestData.VendorV, "V-" + no, day, day, [new PurchaseLine("Goods", 1m, amount, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], Currency: currency)),
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Bills, 0), (id, day, amount, currency, apps) =>
            (Command)new RecordMadePayment(id, AgedTestData.VendorV, day, AgedTestData.Bank, amount, currency, null, apps.Length == 0 ? null : apps)),
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day)),
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Invoices), Day(10, 30), (id, invoice, day) => (Command)new PostSalesCreditMemo(id, invoice, day)));

    /// <summary>Section 6's data (SI-1…SI-3, PR-1, PI-1, PM-1) and USD at 0.92 from 1 Nov, 0.9137 from 15 Nov, 0.95 from 25 Nov.</summary>
    private static InMemoryKernel AgedKernel() => AgedTestData.NewKernel(
        new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2),
        new SetExchangeRate(Guid.NewGuid(), "USD", new DateOnly(2026, 11, 1), 0.92m),
        new SetExchangeRate(Guid.NewGuid(), "USD", new DateOnly(2026, 11, 15), 0.9137m),
        new SetExchangeRate(Guid.NewGuid(), "USD", new DateOnly(2026, 11, 25), 0.95m));

    [Fact]
    public void R95_aged_reports_reconcile_to_the_control_accounts_at_every_date() =>
        KernelProperties.Check(AgedKernel, AgedCommands, kernel =>
        {
            var reports = AgedTestData.Reports(kernel);
            foreach (var asOf in new[] { new DateOnly(2026, 9, 30), new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 31) })
            {
                foreach (var kind in new[] { AgedKind.Receivables, AgedKind.Payables })
                {
                    var report = Sync(reports.AgedAsync(new AgedRequest(kind, asOf), CancellationToken.None));
                    var account = kind == AgedKind.Receivables ? AgedTestData.Receivables : AgedTestData.Payables;
                    var ledger = AgedTestData.Ledger(kernel, account, asOf);
                    Assert.All(report.ControlAccounts, c => Assert.Equal((account, 0m), (c.Account, c.Difference)));
                    if (report.ControlAccounts.Count == 0)
                    {
                        // No item of the kind was posted yet: nothing is aged and nothing is on the control account.
                        Assert.Equal((0m, 0m), (ledger, report.Total));
                        continue;
                    }

                    var control = Assert.Single(report.ControlAccounts);
                    Assert.Equal(kind == AgedKind.Receivables ? ledger : -ledger, control.Ledger);
                    Assert.Equal(control.Aged, report.Total);

                    foreach (var party in report.Parties)
                    {
                        Assert.NotEmpty(party.Items);
                        Assert.Equal(party.Total, party.Items.Sum(i => i.RemainingAccounting));
                        Assert.Equal(party.Total, party.Amounts.Sum());
                        Assert.All(party.Items, i => Assert.NotEqual(0m, i.Remaining));
                        Assert.All(party.Items, i => Assert.True(i.PostingDate <= asOf));
                        Assert.All(party.Items, i => Assert.Equal(i.DaysOverdue == 0, i.Bucket == 0));
                        Assert.All(party.Items, i => Assert.Equal(Math.Max(0, asOf.DayNumber - i.DueDate.DayNumber), i.DaysOverdue));
                    }

                    Assert.Equal(report.Total, report.Totals.Sum());
                    for (var b = 0; b < report.Buckets.Count; b++)
                    {
                        Assert.Equal(report.Totals[b], report.Parties.Sum(p => p.Amounts[b]));
                    }
                }
            }
        },
        iterations: 25,
        maxLength: 12);

    // An explicit instant, so two runs carry the same read instant on every cell (R45).
    private static readonly DateTimeOffset PinnedKnownAt = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void R96_a_preview_gives_the_same_rows_as_the_saved_definition() =>
        KernelProperties.Check(WithChart, FrameworkCommands, kernel =>
        {
            var definition = Define("PRV", [AccountsRow("A", "1*", expand: true), AccountsRow("L", "2*", flip: true), FormulaRow("D", "A - L")], [Column("B", ReportColumnType.Balance), Column("N"), FormulaColumn("S", "B + N")]);
            var reports = Reports(kernel);
            var preview = Sync(reports.PreviewAsync(definition, Period(D(2, 1), D(8, 31), PinnedKnownAt), CancellationToken.None));
            var again = Sync(reports.PreviewAsync(definition, Period(D(2, 1), D(8, 31), PinnedKnownAt), CancellationToken.None));
            Assert.Equal(Json(preview), Json(again));
            Assert.Equal(0, preview.DefinitionVersion);
            Assert.Contains(preview.Rows, r => r.Code == "D");
        },
        iterations: 20,
        maxLength: 8);
}
