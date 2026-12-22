using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

// docs/specs/year-end-close.md, increment B (#71): the Givens on the reporting framework chart (no country pack), with the
// ledger module installed. A test module posts exactly the lines it is given (slots verbatim, a dimension set, a party, a
// cost object, a tax date), so the givens control every line; year-end.close then closes them.

/// <summary>One line of <see cref="PostYeEntry"/>: debit positive.</summary>
public sealed record YeLine(
    string Account,
    decimal Amount,
    string? G1 = null,
    string? G2 = null,
    long SetId = 0,
    PartyRef? Party = null,
    CostObjectRef? CostObject = null,
    DateOnly? TaxDate = null);

/// <summary>Posts one balanced entry with the given lines, in EUR, as an ordinary (not closing) entry.</summary>
[ContractName("yetest.post")]
public sealed record PostYeEntry(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<YeLine> Lines) : Command(CommandId);

[ContractName("yetest.posted")]
public sealed record YeEntryPosted(string DocumentNo) : Event;

public sealed record YeEntryState(string DocumentNo);

public sealed class YeTestModule : IModule
{
    public const string Category = "yetest.entry";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "yetest";

    public static JournalLine Line(YeLine l) =>
        new(l.Account, new Money(l.Amount, Eur), new Dimensions(l.G1, l.G2, DimensionSetId: l.SetId), TaxDate: l.TaxDate, Party: l.Party, CostObject: l.CostObject);

    public void Register(IModuleBuilder builder) => builder
        .Event<YeEntryPosted>()
        .Projection<YeEntryState>(Category, (_, e) => e is YeEntryPosted p ? new YeEntryState(p.DocumentNo) : null)
        .Handle<PostYeEntry>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new YeEntryPosted(c.DocumentNo)).AndPost(new JournalEntry(c.PostingDate, c.Lines.Select(Line), c.DocumentNo, "Test entry")));
}

/// <summary>A clock the test moves.</summary>
public sealed class YeClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
}

/// <summary>The outcome of one simulated-then-executed plan.</summary>
public sealed record YeOutcome(ExecutionResult Simulated, ExecutionResult Executed)
{
    public bool Committed => Executed.Committed;

    public IReadOnlyList<TypedError> Errors => Executed.Errors;

    public Event[] Events => [.. Executed.Events.Select(e => e.Event)];

    public T[] EventsOf<T>()
        where T : Event => [.. Executed.Events.Select(e => e.Event).OfType<T>()];

    public string[] StepNames => [.. Executed.Steps.Select(s => ContractNameAttribute.Of(s.Command.GetType())!)];
}

/// <summary>
/// A kernel with the year-end givens. Every <see cref="When"/> simulates first (and checks the simulation wrote nothing),
/// then executes, and checks both agree on steps, events, entries, numbers, errors and warnings (K3, YE105).
/// </summary>
public sealed class YearEndBooks
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public const string Bank = "1000";
    public const string Receivables = "1200";
    public const string Payables = "2100";
    public const string Vat = "2410";
    public const string Capital = "2900";
    public const string Retained = "2950";
    public const string Revenue = "3000";
    public const string OtherIncome = "3100";
    public const string NewIncome = "3200";
    public const string Purchases = "4000";
    public const string Salaries = "4100";

    public static readonly PartyRef C = new("customer", "C");

    public static readonly DateOnly Y2026 = new(2026, 1, 1);
    public static readonly DateOnly Y2025 = new(2025, 1, 1);
    public static readonly DateOnly Y2027 = new(2027, 1, 1);
    public static readonly DateOnly Dec31 = new(2026, 12, 31);
    public static readonly DateOnly Dec1 = new(2026, 12, 1);

    public static readonly DateTimeOffset SetupAt = new(2026, 4, 30, 8, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The context <see cref="Given"/> and <see cref="When"/> run in unless a test says otherwise: the person of
    /// <see cref="TestContexts.Default"/> signed in a day before <see cref="SetupAt"/>. A known sign-in, as reopening and
    /// hard-closing run only for a person signed in now (#813); never a recent one, so a hard close still needs its own.
    /// </summary>
    public static CommandContext DefaultContext { get; } = TestContexts.SignedIn(SetupAt.AddDays(-1));

    public const string Ye2026Description = "Year-end close 2026-01-01–2026-12-31";

    public YearEndBooks(IModule[]? extra = null)
    {
        Clock = new YeClock(SetupAt);
        Kernel = new InMemoryKernel(ModuleCatalog.Build([.. Modules(), .. extra ?? []]), Clock);
    }

    public YeClock Clock { get; }

    public InMemoryKernel Kernel { get; }

    public static IModule[] Modules() => [new FinanceModule(), new LedgerModule(), new YeTestModule()];

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    public static Guid Id() => Guid.NewGuid();

    public static CreateAccount Account(string no, string name, AccountCategory category) => new(Id(), no, name, category);

    public static DateOnly MonthStart(int month, int year = 2026) => new(year, month, 1);

    /// <summary>The framework chart plus 2950, DEPT (global 1) and PROJ (not global); fiscal year 2026 (and 2025 when asked) and 2027.</summary>
    public static Command[] Chart(bool with2025 = false) =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", Y2026),
        new DefineNumberSeries(Id(), LedgerNumberSeries.Journal, "GJ-", 0),
        .. with2025 ? new Command[] { new OpenFiscalYear(Id(), Y2025) } : [],
        new OpenFiscalYear(Id(), Y2027),
        Account(Bank, "Bank", AccountCategory.Asset),
        Account(Receivables, "Receivables", AccountCategory.Asset),
        Account(Payables, "Payables", AccountCategory.Liability),
        Account(Vat, "VAT payable", AccountCategory.Liability),
        Account(Capital, "Share capital", AccountCategory.Equity),
        Account(Retained, "Retained earnings", AccountCategory.Equity),
        Account(Revenue, "Revenue", AccountCategory.Income),
        Account(OtherIncome, "Other income", AccountCategory.Income),
        Account(Purchases, "Purchases", AccountCategory.Expense),
        Account(Salaries, "Salaries", AccountCategory.Expense),
        new CreateDimension(Id(), "DEPT", "Department"),
        new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
        new CreateDimensionValue(Id(), "DEPT", "ADMIN", "Administration"),
        new CreateDimension(Id(), "PROJ", "Project"),
        new CreateDimensionValue(Id(), "PROJ", "P1", "Project 1"),
        new SetGlobalDimensions(Id(), "DEPT", null, null, null),
    ];

    public static PostYeEntry Entry(DateOnly date, string documentNo, params YeLine[] lines) => new(Id(), date, documentNo, lines);

    public static PostYeEntry E1() => Entry(D(1, 5), "CAP-1", new(Bank, 2500.00m), new(Capital, -2500.00m));

    public static PostYeEntry E2() => Entry(D(3, 10), "INV-1", new(Receivables, 1240.00m, Party: C), new(Revenue, -1000.00m, "SALES"), new(Vat, -240.00m));

    public static PostYeEntry E3() => Entry(D(3, 20), "BILL-1", new(Purchases, 300.00m, "ADMIN"), new(Payables, -300.00m));

    public static PostYeEntry E4() => Entry(D(4, 2), "PAY-1", new(Bank, 1240.00m), new(Receivables, -1240.00m, Party: C));

    public static PostYeEntry E5() => Entry(D(4, 15), "SAL-1", new(Salaries, 800.00m, "ADMIN"), new(Bank, -800.00m));

    public static PostYeEntry E7() => Entry(D(12, 10), "INV-3", new(Receivables, 620.00m, Party: C), new(Revenue, -500.00m, "SALES"), new(Vat, -120.00m));

    public static ClosePeriod Close(int month, int year = 2026) => new(Id(), MonthStart(month, year));

    public static ReopenPeriod Reopen(int month, int year = 2026) => new(Id(), MonthStart(month, year));

    /// <summary>Closes January … <paramref name="last"/> of <paramref name="year"/>.</summary>
    public static Command[] CloseMonths(int last, int year = 2026, int first = 1) => [.. Enumerable.Range(first, last - first + 1).Select(m => Close(m, year))];

    public static SetLedgerSetup ResultAccount(string? account = Retained) => new(Id(), YearEndResultAccount: account);

    public static CloseFiscalYear CloseYear(DateOnly? start = null) => new(Id(), start ?? Y2026);

    public static ReopenFiscalYear ReopenYear(DateOnly? start = null, string? reason = "Late supplier invoice") => new(Id(), start ?? Y2026, reason);

    public static HardCloseFiscalYear HardCloseYear(DateOnly? start = null, string? reason = "Annual report approved") => new(Id(), start ?? Y2026, reason);

    /// <summary>The chart only (no entries, no result account, no period closed).</summary>
    public static YearEndBooks WithChart(bool with2025 = false, IModule[]? extra = null)
    {
        var books = new YearEndBooks(extra);
        books.Given(Chart(with2025));
        return books;
    }

    /// <summary>
    /// The Givens: E1–E5 and E7, January–November 2026 closed, December and 2027 open, yearEndResultAccount 2950.
    /// <paramref name="entries"/> replaces E1–E5/E7; <paramref name="closeThrough"/> is the last closed month.
    /// </summary>
    public static YearEndBooks Givens(PostYeEntry[]? entries = null, int closeThrough = 11, bool resultAccount = true, bool with2025 = false, IModule[]? extra = null)
    {
        var books = WithChart(with2025, extra);
        books.Given([.. entries ?? [E1(), E2(), E3(), E4(), E5(), E7()]]);
        if (closeThrough > 0)
        {
            books.Given(CloseMonths(closeThrough));
        }

        if (resultAccount)
        {
            books.Given(ResultAccount());
        }

        return books;
    }

    /// <summary>YE10 committed.</summary>
    public static YearEndBooks Closed()
    {
        var books = Givens();
        books.Given(CloseYear());
        return books;
    }

    // ---- running commands ---------------------------------------------------------------------------------------

    /// <summary>Executes each command as its own plan in <paramref name="context"/>; each must commit.</summary>
    public YearEndBooks GivenAs(CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = Kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        return this;
    }

    public YearEndBooks Given(params Command[] commands) => GivenAs(DefaultContext, commands);

    /// <summary>Simulates, checks nothing was written, executes, and checks both agree (YE105).</summary>
    public YeOutcome When(Command command, CommandContext? context = null) => WhenPlan(CommandPlan.Of(command), context);

    public YeOutcome WhenPlan(CommandPlan plan, CommandContext? context = null)
    {
        var ctx = context ?? DefaultContext;
        var before = Fingerprint();
        var simulated = Kernel.Simulate(ctx, plan);
        Assert.True(before == Fingerprint(), "The simulation wrote something (K3).");
        Assert.False(simulated.Committed);
        var executed = Kernel.Execute(ctx, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        if (!executed.Committed)
        {
            Assert.True(before == Fingerprint(), "A refused plan wrote something.");
        }

        return new YeOutcome(simulated, executed);
    }

    /// <summary>
    /// A command sent without a reason (none in its reason member, none in the provenance). Simulate and execute differ here
    /// by design (provenance-and-activity-log decision 1, "Simulate vs execute"): the simulation runs as with a reason and
    /// carries the warning <c>kernel.reason-required</c> on its first step (field the reason member's path <c>reason</c>,
    /// rule <c>requires-reason</c>); the execution is refused on its first step with the same code and nothing is written.
    /// Asserts both and returns the outcome.
    /// </summary>
    public YeOutcome WhenWithoutReason(Command command, CommandContext context)
    {
        var plan = CommandPlan.Of(command);
        var before = Fingerprint();
        var simulated = Kernel.Simulate(context, plan);
        Assert.True(before == Fingerprint(), "The simulation wrote something (K3).");
        Assert.False(simulated.Committed);
        var warning = Assert.Single(simulated.Steps[0].Warnings ?? [], w => w.Code == KernelErrorCodes.ReasonRequired);
        Assert.Equal(("reason", "requires-reason"), (warning.Field, warning.Rule));
        Assert.DoesNotContain(simulated.Errors, e => e.Code == KernelErrorCodes.ReasonRequired);

        var executed = Kernel.Execute(context, plan);
        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors, e => e.Code == KernelErrorCodes.ReasonRequired);
        Assert.Equal(("reason", "requires-reason"), (error.Field, error.Rule));
        Assert.True(before == Fingerprint(), "A refused plan wrote something.");
        return new YeOutcome(simulated, executed);
    }

    /// <summary>Everything the kernel holds that a commit changes: log, journal, audit, streams.</summary>
    public string Fingerprint() => Json(new
    {
        log = Kernel.Log.Count,
        journal = Kernel.Journal.Count,
        audit = Kernel.Audit.Count,
        streams = Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { s = s.Key.ToString(), v = s.Value.Version, x = s.Value.State }).ToArray(),
    });

    /// <summary>What simulate and execute must agree on (the stored commit adds only ids and times).</summary>
    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = ContractNameAttribute.Of(s.Command.GetType()),
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        journal = s.JournalEntries.Select(Shape),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
        warnings = s.Warnings,
    }).ToArray());

    // ---- reading ------------------------------------------------------------------------------------------------

    public YearEndState? YearState(DateOnly start) => Kernel.State<YearEndState>(LedgerStreams.YearEnd(Company, start));

    public YearEndStatus Status(DateOnly start) => YearState(start)?.Status ?? YearEndStatus.Open;

    public PeriodStatus PeriodStatusOf(DateOnly start) =>
        Assert.Single(Kernel.State<PeriodCalendar>(Periods.Calendar(Company))!.Periods, p => p.Start == start).Status;

    /// <summary>The statuses of the twelve periods of a calendar year, January first.</summary>
    public PeriodStatus[] Months(int year = 2026) => [.. Enumerable.Range(1, 12).Select(m => PeriodStatusOf(MonthStart(m, year)))];

    public JournalEntry[] Entries(string documentNo) =>
        [.. Kernel.Journal.Where(e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal)).Select(e => e.Entry)];

    public JournalEntry[] ClosingJournal() => [.. Kernel.Journal.Where(e => e.Entry.Closing).Select(e => e.Entry)];

    /// <summary>B(a, d): the account's primary-ledger balance over every committed line dated on or before <paramref name="date"/>.</summary>
    public decimal Balance(string account, DateOnly date) =>
        Kernel.Journal.Where(e => e.Entry.PostingDate <= date).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    /// <summary>Every account's balance on every day of 2025–2027, as text (for "every balance on every date" comparisons).</summary>
    public string AllBalances()
    {
        var accounts = new[] { Bank, Receivables, Payables, Vat, Capital, Retained, Revenue, OtherIncome, NewIncome, Purchases, Salaries };
        var lines = Kernel.Journal.SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null).Select(l => (e.Entry.PostingDate, l.Account, l.Amount.Amount))).ToArray();
        var rows = new List<string>();
        foreach (var account in accounts)
        {
            var dated = lines.Where(l => l.Account == account).GroupBy(l => l.PostingDate).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
            var running = lines.Where(l => l.Account == account && l.PostingDate < Y2025).Sum(l => l.Amount);
            for (var d = Y2025; d <= new DateOnly(2027, 12, 31); d = d.AddDays(1))
            {
                running += dated.GetValueOrDefault(d);
                rows.Add(FormattableString.Invariant($"{account} {d:yyyy-MM-dd} {Plain(running)}"));
            }
        }

        return string.Join('\n', rows);
    }

    public LedgerBalanceRows LedgerBalances(DateOnly from, DateOnly to, ClosingEntries mode = ClosingEntries.Include) =>
        Kernel.ReadCommittedAsync(TestContexts.Default, reads => reads.LedgerBalances(from, to, mode), TestContext.Current.CancellationToken).GetAwaiter().GetResult();

    // ---- expectations -------------------------------------------------------------------------------------------

    public static JournalLine L(string account, decimal amount, string? g1 = null, string? g2 = null) =>
        new(account, new Money(amount, YeTestModule.Eur), new Dimensions(g1, g2));

    /// <summary>YE10's closing entry (the spec's table).</summary>
    public static JournalEntry Ye2026(string documentNo = "YE2026-12") =>
        new(Dec31, [L(Revenue, 1500.00m, "SALES"), L(Purchases, -300.00m, "ADMIN"), L(Salaries, -800.00m, "ADMIN"), L(Retained, -400.00m)], documentNo, Ye2026Description, closing: true);

    /// <summary>
    /// The facts of an entry the scenarios are about, line by line: account, amount (without trailing zeros), the four slots,
    /// the set id, party, stock, cost object, tax date, source amount and ledger; and the entry's date, document, text and
    /// closing mark. Line texts are left out (the spec says nothing about them).
    /// </summary>
    public static object Shape(JournalEntry e) => new
    {
        date = e.PostingDate,
        doc = e.DocumentNo,
        text = e.Description,
        closing = e.Closing,
        lines = e.Lines.Select(l => new
        {
            l.Account,
            amount = Plain(l.Amount.Amount),
            currency = l.Amount.Currency.Code,
            l.Dimensions.Global1,
            l.Dimensions.Global2,
            l.Dimensions.Global3,
            l.Dimensions.Global4,
            set = l.Dimensions.DimensionSetId,
            l.Party,
            l.Stock,
            l.CostObject,
            l.TaxDate,
            source = l.SourceAmount is { } s ? Plain(s.Amount) : null,
            l.Ledger,
        }).ToArray(),
    };

    public static void AssertEntry(JournalEntry expected, JournalEntry actual) => Assert.Equal(Json(Shape(expected)), Json(Shape(actual)));

    /// <summary>Asserts an error's code, field, rule, suggested command and exact args.</summary>
    public static void AssertError(TypedError error, string code, string? field, string? rule, string? suggestion, params (string Key, string Value)[] args)
    {
        Assert.Equal((code, field, rule, suggestion), (error.Code, error.Field, error.Rule, error.Suggestion?.Command));
        var expected = new SortedDictionary<string, string>(args.ToDictionary(a => a.Key, a => a.Value), StringComparer.Ordinal);
        var actual = new SortedDictionary<string, string>((error.Args ?? new Dictionary<string, string>()).ToDictionary(), StringComparer.Ordinal);
        Assert.Equal(Json(expected), Json(actual));
    }

    /// <summary>The year args <c>from</c> and <c>to</c> of 2026, plus <paramref name="more"/>.</summary>
    public static (string, string)[] Year2026(params (string, string)[] more) => [("from", "2026-01-01"), ("to", "2026-12-31"), .. more];

    /// <summary>
    /// Asserts a refusal that starts with <c>year-end.close-blocked</c> (field start, the first failure's rule and suggestion,
    /// args from, to, count and blockers) followed by exactly the failures' own errors in <paramref name="codes"/> order.
    /// Returns those errors.
    /// </summary>
    public static TypedError[] AssertBlocked(YeOutcome outcome, string rule, string? suggestion, params string[] codes)
    {
        Assert.False(outcome.Committed, "The close must be refused.");
        var errors = outcome.Errors;
        Assert.True(errors.Count > 0, "A refusal has errors.");
        AssertError(
            errors[0],
            YearEndErrors.CloseBlocked,
            "start",
            rule,
            suggestion,
            Year2026(("count", codes.Length.ToString(CultureInfo.InvariantCulture)), ("blockers", string.Join(",", codes))));
        Assert.Equal(codes, errors.Skip(1).Select(e => e.Code).ToArray());
        return [.. errors.Skip(1)];
    }

    public static string Plain(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Json(object? value) => KernelJson.Canonical(value);
}
