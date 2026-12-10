using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/home-key-figures.md HK50 (#403): over random postings on the company's own accounts, random cash marks (with
/// three bank accounts on 10121, 10124 and 10500), random sales and purchase invoices in EUR and USD with random due dates, and
/// random payments applied or not, applied later, unapplied and reversed (the open amounts' OpenItemUnsettled and
/// OpenItemReversed paths), every key figure equals the report it links to for the same date: cash = the trial
/// balance's closing balances of exactly the bank accounts' and marked accounts' G/L accounts (each once); the balance
/// sheet = <c>BS</c>; each P&amp;L period = <c>IS</c>; receivables and payables = the aged reports. CsCheck, in memory;
/// <see cref="KernelProperties.CheckSequences"/> also proves simulate = execute, balanced entries and replay = state.
/// </summary>
public sealed class KeyFiguresParityPropertyTests
{
    private static readonly string[] OwnAccounts = [Kassa, LhvEurGl, LhvUsdGl, Broker, Loans, ShareCapital, OtherIncome, OtherExpenses];

    /// <summary>Accounts a cash mark is tried on; <see cref="OtherIncome"/> is refused (not an asset), which the property also exercises.</summary>
    private static readonly string[] MarkCandidates = [Kassa, LhvEurGl, LhvUsdGl, Broker, Loans, OtherIncome];

    /// <summary>
    /// The bank accounts of the setup (bank account commands need a recent sign-in, which the property's plans do not
    /// carry): B1 on 10121, B2 on 10124 (also marked cash: counted once), B3 on 10500 (an asset otherwise not cash).
    /// </summary>
    private static readonly (string Code, string Iban, string Gl)[] BankCodes = [("B1", LhvEurIban, LhvEurGl), ("B2", LhvUsdIban, Broker), ("B3", SecondIban, Loans)];

    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4", "SI-5"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"];
    private static readonly string[] PaymentNos = ["PR-1", "PR-2", "PR-3", "PR-4", "PM-1", "PM-2", "PM-3"];

    /// <summary>The command ids of the settlement-making commands (payments and applications); an unapply names one of them.</summary>
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 12).Select(i => new Guid($"5e771e00-0000-4000-8000-{i:D12}"))];

    /// <summary>
    /// The dates the figures are read at: mid-November (ledger figures only: a payment after it may settle an item), and
    /// 30 November and 31 December, on or after every posting and settlement (open items too).
    /// </summary>
    private static readonly DateOnly MidNovember = Nov(15);
    private static readonly DateOnly YearEnd = new(2026, 12, 31);

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => Nov(d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    private static readonly Gen<TestLine> LineGen = Gen.Select(Gen.OneOf(OwnAccounts), Gen.Int[-500_000, 500_000], (account, cents) => new TestLine(account, cents / 100m));

    private static readonly Gen<Command> Commands = Gen.OneOf(
        // A balanced entry on the own accounts.
        Gen.Select(Gen.Guid, Day(1, 30), LineGen.Array[1, 3], Gen.OneOf(OwnAccounts), (id, day, lines, balancing) =>
            (Command)new PostTestEntry(id, day, "T-" + day.Day.ToString(System.Globalization.CultureInfo.InvariantCulture), [.. lines, new TestLine(balancing, -lines.Sum(l => l.Amount))])),
        // A cash mark set or taken off.
        Gen.Select(Gen.Guid, Gen.OneOf(MarkCandidates), Gen.Bool, (id, account, cash) => (Command)new UpdateAccount(id, account, Cash: Optional.Of(cash))),
        // Sales and purchase invoices with due dates before, on and after the read dates.
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 20), Gen.Int[0, 40], Gen.Int[1, 50_000], Gen.OneOf(Currencies), (id, customer, day, days, cents, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [Services(1m, cents / 100m)], DueDate: day.AddDays(days), Currency: currency)),
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 20), Gen.Int[0, 40], Cents, (id, no, day, days, amount) =>
            (Command)new PostPurchaseInvoice(id, VendorV, "V-" + no, day, day, [new PurchaseLine("Goods", 1m, amount, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], DueDate: day.AddDays(days))),
        // Payments into and out of the own bank and cash accounts, applied or not.
        // Their command ids come from a small pool, so an unapply can name a settlement that exists (a reused id with
        // another payload is refused, which the harness checks changes nothing).
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(LhvEurGl, Kassa), Gen.OneOf(Invoices).Array[0, 1], (id, customer, day, amount, account, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, account, amount, null, null, apps.Length == 0 ? null : [.. apps.Select(a => new PaymentApplication(a, null))])),
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Bills).Array[0, 1], (id, day, amount, apps) =>
            (Command)new RecordMadePayment(id, VendorV, day, LhvEurGl, amount, null, null, apps.Length == 0 ? null : [.. apps.Select(a => new PaymentApplication(a, null))])),
        // A payment applied later, a settlement unapplied (OpenItemUnsettled) and a payment reversed (OpenItemReversed),
        // all on or before 30 November. Only a payment with nothing applied reverses; an applied one is refused
        // payment.applied (payments Y48), which the harness checks changes nothing.
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(PaymentNos), Day(1, 30), Gen.OneOf([.. Invoices, .. Bills]), (id, payment, day, item) =>
            (Command)new ApplyPayment(id, payment, day, [new PaymentApplication(item, null)])),
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day)),
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day)),
        Gen.Select(Gen.Guid, Gen.OneOf(PaymentNos), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day)),
        Gen.Select(Gen.Guid, Gen.OneOf(PaymentNos), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day)));

    /// <summary>
    /// Sequences of single-command plans (a plan of several commands is refused as a whole when one is, which left
    /// apply, unapply and reverse almost never reached), with pairs mixed in: a payment applied to an item and then its
    /// settlement unapplied on the same day or later. A pair that records a payment and reverses it is not possible here:
    /// the reversal names the payment's number, which depends on the steps before it; the fixed sequence covers it.
    /// </summary>
    private static readonly Gen<Command[][]> Sequences = Gen.Frequency(
            (8, Commands.Select(c => new[] { new[] { c } })),
            (2, Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Invoices), Gen.Int[0, 5], (id, customer, day, amount, invoice, later) => new[]
            {
                new Command[] { new RecordReceivedPayment(id, customer, day, LhvEurGl, amount, null, null, [new PaymentApplication(invoice, null)]) },
                [new UnapplySettlement(Guid.NewGuid(), id, day.AddDays(Math.Min(later, 30 - day.Day)))],
            })),
            (1, Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Bills), Gen.Int[0, 5], (id, day, amount, bill, later) => new[]
            {
                new Command[] { new RecordMadePayment(id, VendorV, day, LhvEurGl, amount, null, null, [new PaymentApplication(bill, null)]) },
                [new UnapplySettlement(Guid.NewGuid(), id, day.AddDays(Math.Min(later, 30 - day.Day)))],
            })))
        .Array[1, 25]
        .Select(steps => steps.SelectMany(s => s).ToArray());

    /// <summary>The company of HK-data's setup (own accounts, 10111 and 10124 marked, USD at 0.92), no fiscal year 2025, nothing posted.</summary>
    private static InMemoryKernel NewKernel()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [.. Setup().Where(c => c is not OpenFiscalYear), .. BankCodes.Select(b => (Command)BankAccount(b.Code, b.Iban, b.Gl))]);
        return kernel;
    }

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static ReportService Reports(InMemoryKernel kernel) => new(Scope(kernel, YearEnd));

    private static decimal Cell(ReportResult result, string row, string column) =>
        result.Rows.FirstOrDefault(r => r.Code == row)?.Cells.Single(c => c.Column == column).Amount ?? 0m;

    /// <summary>The G/L accounts that are cash now: the bank accounts' and the marked ones, from the committed states.</summary>
    private static SortedSet<string> CashAccounts(InMemoryKernel kernel)
    {
        var accounts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (code, _, _) in BankCodes)
        {
            if (Sync(kernel.GetStateAsync(Tenant, BankStreams.Account(Company, code)))?.State is BankAccountState bank)
            {
                accounts.Add(bank.GlAccount);
            }
        }

        foreach (var no in OwnAccounts)
        {
            if (Sync(kernel.GetStateAsync(Tenant, FinanceStreams.Account(Company, no)))?.State is AccountState { Cash: true })
            {
                accounts.Add(no);
            }
        }

        return accounts;
    }

    private static void AssertLedgerParity(InMemoryKernel kernel, DateOnly asOf)
    {
        var figures = Sync(new KeyFiguresService(kernel.Catalog, Scope(kernel, YearEnd)).ReadAsync(new KeyFiguresRequest(asOf), CancellationToken.None));
        var reports = Reports(kernel);

        // (a) Cash: TB closing balances of exactly the cash accounts, each once.
        var tb = Sync(reports.RunAsync(StandardReports.TrialBalance, new ReportParameters(new DateOnly(2026, 1, 1), asOf), CancellationToken.None));
        var cashAccounts = CashAccounts(kernel);
        var cash = figures.Cash ?? throw new Xunit.Sdk.XunitException("Cash must be present.");
        Assert.Equal(cashAccounts.Sum(a => Cell(tb, "ACCOUNTS:" + a, "CLOSING")), cash.Total);
        Assert.Equal(cashAccounts.Sum(a => LedgerBalance(kernel, a, asOf)), cash.Total);
        foreach (var bank in cash.BankAccounts)
        {
            Assert.Equal(LedgerBalance(kernel, bank.GlAccount, asOf), bank.Balance);
        }

        // (b) Balance sheet = BS, column BALANCE.
        var bs = Sync(reports.RunAsync(StandardReports.BalanceSheet, new ReportParameters(null, asOf), CancellationToken.None));
        var sheet = figures.BalanceSheet ?? throw new Xunit.Sdk.XunitException("The balance sheet must be present.");
        Assert.Equal(
            (Cell(bs, "ASSETS", "BALANCE"), Cell(bs, "LIABILITIES", "BALANCE"), Cell(bs, "EQUITY", "BALANCE"), Cell(bs, "RESULT", "BALANCE"), Cell(bs, "LIAB_EQUITY", "BALANCE")),
            (sheet.Assets, sheet.Liabilities, sheet.Equity, sheet.Result, sheet.LiabilitiesAndEquity));

        // (c) Each P&L period = IS for its from and to, column PERIOD.
        var pl = figures.ProfitAndLoss ?? throw new Xunit.Sdk.XunitException("Profit and loss must be present.");
        foreach (var period in new[] { pl.Month, pl.YearToDate ?? throw new Xunit.Sdk.XunitException("Fiscal year 2026 contains the date.") })
        {
            var income = Sync(reports.RunAsync(StandardReports.IncomeStatement, new ReportParameters(period.From, period.To), CancellationToken.None));
            Assert.Equal(
                (Cell(income, "INCOME", "PERIOD"), Cell(income, "EXPENSES", "PERIOD"), Cell(income, "RESULT", "PERIOD")),
                (period.Revenue, period.Expenses, period.Profit));
        }

        Assert.Null(pl.MonthLastYear);
        Assert.Null(pl.YearToDateLastYear);
    }

    private static void AssertOpenItemParity(InMemoryKernel kernel, DateOnly asOf)
    {
        var figures = Sync(new KeyFiguresService(kernel.Catalog, Scope(kernel, YearEnd)).ReadAsync(new KeyFiguresRequest(asOf), CancellationToken.None));
        var reports = Reports(kernel);
        foreach (var kind in new[] { AgedKind.Receivables, AgedKind.Payables })
        {
            var aged = Sync(reports.AgedAsync(new AgedRequest(kind, asOf), CancellationToken.None));
            var items = (kind == AgedKind.Receivables ? figures.Receivables : figures.Payables) ?? throw new Xunit.Sdk.XunitException($"{kind} must be present.");
            var all = aged.Parties.SelectMany(p => p.Items).ToArray();

            Assert.Equal(aged.Total, items.Open);
            Assert.Equal(aged.Totals.Skip(1).Sum(), items.Overdue);
            Assert.Equal(all.Count(i => i.DaysOverdue > 0 && i.RemainingAccounting > 0m), items.OverdueCount);
            Assert.Equal(all.Where(i => i.DaysOverdue > 0 && i.RemainingAccounting > 0m).Select(i => (DateOnly?)i.DueDate).Min(), items.OldestOverdueDueDate);
            var soon = all.Where(i => i.DueDate >= asOf && i.DueDate <= asOf.AddDays(6) && i.RemainingAccounting > 0m).ToArray();
            Assert.Equal((soon.Sum(i => i.RemainingAccounting), soon.Length, asOf.AddDays(6)), (items.DueSoon, items.DueSoonCount, items.DueSoonTo));
            if (aged.ControlAccounts.Count > 0)
            {
                Assert.Equal(aged.ControlAccounts.Sum(c => c.Ledger), items.Ledger);
            }

            Assert.Equal(items.Ledger - items.Open, items.Difference);
        }
    }

    /// <summary>The property: every key figure equals its report at the read dates.</summary>
    private static void Parity(InMemoryKernel kernel)
    {
        AssertLedgerParity(kernel, MidNovember);
        AssertLedgerParity(kernel, YearEnd);
        AssertOpenItemParity(kernel, Nov(30));
        AssertOpenItemParity(kernel, YearEnd);
    }

    /// <summary>
    /// A sequence whose numbers are known on a fresh kernel (the first sales invoice is SI-1, the first received payment
    /// PR-1, as in HK-data): SI-1 posted, PR-1 applied to it, the settlement unapplied (OpenItemUnsettled), PR-1 applied
    /// again later and that settlement unapplied, then PR-1 reversed (OpenItemReversed). An applied payment's reversal is
    /// refused <c>payment.applied</c> (payments Y48), so PR-1 is reversed only once nothing of it is applied.
    /// </summary>
    private static Command[][] DirectedSettlementPaths()
    {
        var pr1 = SettlementIds[0];
        return
        [
            [Sale(CustomerC, Nov(2), Nov(16), 300.00m)],
            [new RecordReceivedPayment(pr1, CustomerC, Nov(5), LhvEurGl, 120.00m, null, null, [new PaymentApplication("SI-1", null)])],
            [new UnapplySettlement(new Guid("5e771e00-0000-4000-8000-0000000000a1"), pr1, Nov(6))],
            [new ApplyPayment(SettlementIds[1], "PR-1", Nov(7), [new PaymentApplication("SI-1", null)])],
            [new UnapplySettlement(new Guid("5e771e00-0000-4000-8000-0000000000a2"), SettlementIds[1], Nov(8))],
            [new ReversePayment(new Guid("5e771e00-0000-4000-8000-0000000000a3"), "PR-1", Nov(9))],
        ];
    }

    [Fact]
    public void HK50_every_key_figure_equals_the_report_it_links_to()
    {
        KernelProperties.CheckSequences(NewKernel, Sequences, Parity, iterations: 60);

        // The same property on a fixed sequence that reaches the unsettle and reverse paths on every run (a random
        // ReversePayment names a random payment number and reaches OpenItemReversed only when that payment exists with
        // nothing applied, #568). Its own asserts are the coverage guard; no count over the random runs is needed.
        KernelProperties.CheckSequences(
            NewKernel,
            Gen.Const(DirectedSettlementPaths()),
            kernel =>
            {
                var reached = kernel.Log.Select(r => r.Event).ToArray();
                Assert.Contains(reached, e => e is OpenItemReversed);
                Assert.Contains(reached, e => e is OpenItemUnsettled);
                Parity(kernel);
            },
            iterations: 1);
    }
}
