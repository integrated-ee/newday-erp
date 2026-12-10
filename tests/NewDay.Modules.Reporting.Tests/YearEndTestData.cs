using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

// docs/specs/year-end-close.md section 8 (#71, increment A): the year-end command comes in increment B, so a test module
// registers test.close as a closing command (IModuleBuilder.ClosingEntries) and posts exactly the lines it is given,
// marked closing; with Reverse it posts JournalEntry.Reverse of them on the same date (YE50's reversal, in A).

/// <summary>Posts one entry marked closing (or its reversal) with the given lines.</summary>
[ContractName("test.close")]
public sealed record TestCloseEntry(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<TestLine> Lines, bool Reverse = false, string? Description = null) : Command(CommandId);

[ContractName("test.closed")]
public sealed record TestEntryClosed(string DocumentNo, bool Reverse) : Event;

public sealed record TestClosingState(string DocumentNo, bool Reverse);

public sealed class TestClosingModule : IModule
{
    public const string Category = "test.closing";

    public const string CloseName = "test.close";

    public string Name => "test";

    public static JournalEntry EntryOf(TestCloseEntry c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var entry = new JournalEntry(
            c.PostingDate,
            c.Lines.Select(l => new JournalLine(
                l.Account,
                new Money(l.Amount, TestJournalModule.Eur),
                l.Dept is null ? Dimensions.None : new Dimensions(Global1: l.Dept),
                Description: l.Description,
                Party: l.Party)),
            c.DocumentNo,
            c.Description ?? "Year-end close",
            closing: true);
        return c.Reverse ? entry.Reverse(c.PostingDate) : entry;
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<TestEntryClosed>()
        .Projection<TestClosingState>(Category, (_, e) => e is TestEntryClosed p ? new TestClosingState(p.DocumentNo, p.Reverse) : null)
        .Handle<TestCloseEntry>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new TestEntryClosed(c.DocumentNo, c.Reverse)).AndPost(EntryOf(c)))
        .ClosingEntries<TestCloseEntry>();
}

/// <summary>
/// The givens of docs/specs/year-end-close.md: the reporting framework chart plus 2950 Retained earnings (Equity), fiscal
/// years 2026 and 2027, entries E1–E5 (reporting's) and E7 (10 Dec 2026, INV-3: 1200 +620.00 (party C), 3000 −500.00
/// (DEPT SALES), 2410 −120.00), and the closing entry YE2026-12 of the spec's table (posted by test.close for YE10).
/// </summary>
public static class YearEndTestData
{
    public const string Retained = "2950";

    // Commit instants lie in the past of the real clock (reports read "as known now" by default); the posting dates are
    // what the scenarios are about.
    public static readonly DateTimeOffset E7At = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>When YE2026-12 commits ("T" of YE79).</summary>
    public static readonly DateTimeOffset CloseAt = new(2026, 5, 2, 10, 0, 0, TimeSpan.Zero);

    public static readonly DateTimeOffset ReverseAt = new(2026, 5, 3, 10, 0, 0, TimeSpan.Zero);

    public static IModule[] YearEndModules() => [.. AllModules(), new TestClosingModule()];

    public static PostTestEntry E7() => Entry(Fixed(207), D(12, 10), "INV-3", new(Receivables, 620.00m, Party: C), new(Revenue, -500.00m, Dept: "SALES"), new(Vat, -120.00m));

    public static TestLine[] Ye2026Lines() =>
    [
        new(Revenue, 1500.00m, Dept: "SALES"),
        new(Purchases, -300.00m, Dept: "ADMIN"),
        new(Salaries, -800.00m, Dept: "ADMIN"),
        new(Retained, -400.00m),
    ];

    /// <summary>YE10's closing entry, posted by the test closing command.</summary>
    public static TestCloseEntry Ye2026(Guid? id = null) => new(id ?? Fixed(300), D(12, 31), "YE2026-12", Ye2026Lines(), Description: "Year-end close 2026-01-01–2026-12-31");

    /// <summary>YE50's reversal of YE2026-12: same date and document, closing.</summary>
    public static TestCloseEntry Ye2026Reversal() => new(Fixed(301), D(12, 31), "YE2026-12", Ye2026Lines(), Reverse: true, Description: "Year-end close 2026-01-01–2026-12-31");

    /// <summary>The givens before any close: chart, 2950, fiscal year 2027, E1–E5 (1 May 2026) and E7 (10 Dec 2026).</summary>
    public static InMemoryKernel Givens(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(YearEndModules()), clock);
        clock.Now = SetupAt;
        Given(kernel, [.. Setup(), Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)), new OpenFiscalYear(Fixed(26), new DateOnly(2027, 1, 1))]);
        var entries = Entries();
        for (var i = 0; i < entries.Length; i++)
        {
            clock.Now = CommitOf(i + 1);
            Given(kernel, entries[i]);
        }

        clock.Now = E7At;
        Given(kernel, E7());
        return kernel;
    }

    /// <summary>YE10 in increment A: the givens, then YE2026-12 by test.close at <see cref="CloseAt"/>.</summary>
    public static InMemoryKernel Closed(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = Givens(clock);
        clock.Now = CloseAt;
        Given(kernel, Ye2026());
        return kernel;
    }

    /// <summary>YE50 in increment A: closed, then the reversal of YE2026-12 at <see cref="ReverseAt"/>.</summary>
    public static InMemoryKernel Reopened(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = Closed(clock);
        clock.Now = ReverseAt;
        Given(kernel, Ye2026Reversal());
        return kernel;
    }

    public static ReportParameters December() => Period(D(12, 1), D(12, 31));

    public static ReportParameters BsTo(DateOnly to, DateTimeOffset? knownAt = null) => Period(null, to, knownAt);

    /// <summary>YE75's TBPRE: TB with every column closingEntries Exclude (the trial balance before closing).</summary>
    public static DefineReport TbPre(Guid? id = null) =>
        Define(
            "TBPRE",
            [AccountsRow("ACCOUNTS", "*", expand: true)],
            [
                Exclude(Column("OPENING", ReportColumnType.OpeningBalance)),
                Exclude(Column("DEBIT", ReportColumnType.Debit)),
                Exclude(Column("CREDIT", ReportColumnType.Credit)),
                Exclude(Column("NET", ReportColumnType.NetChange)),
                Exclude(Column("CLOSING", ReportColumnType.Balance)),
            ],
            name: "Trial balance before closing",
            id: id);

    /// <summary>The same trial balance with every column left at the default (Include).</summary>
    public static DefineReport TbCopy(Guid? id = null) =>
        Define(
            "TBCOPY",
            [AccountsRow("ACCOUNTS", "*", expand: true)],
            [Column("OPENING", ReportColumnType.OpeningBalance), Column("DEBIT", ReportColumnType.Debit), Column("CREDIT", ReportColumnType.Credit), Column("NET", ReportColumnType.NetChange), Column("CLOSING", ReportColumnType.Balance)],
            name: "Trial balance copy",
            id: id);

    public static ReportColumnDefinition Exclude(ReportColumnDefinition column) => column with { ClosingEntries = ClosingEntriesColumn.Exclude };

    /// <summary>The TB cells of an account row: opening, debit, credit, net, closing.</summary>
    public static (decimal?, decimal?, decimal?, decimal?, decimal?) Tb(ReportResult result, string account) =>
        (Amount(result, "ACCOUNTS:" + account, "OPENING"), Amount(result, "ACCOUNTS:" + account, "DEBIT"), Amount(result, "ACCOUNTS:" + account, "CREDIT"),
            Amount(result, "ACCOUNTS:" + account, "NET"), Amount(result, "ACCOUNTS:" + account, "CLOSING"));

    public static bool HasRow(ReportResult result, string code) => result.Rows.Any(r => r.Code == code);
}
