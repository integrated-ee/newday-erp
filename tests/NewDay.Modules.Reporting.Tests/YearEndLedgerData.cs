using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md increment B (#71) end to end: the same givens as <see cref="YearEndTestData"/>, with the
/// ledger module installed, January–November 2026 closed and the ledger setup's year-end result account 2950; YE10 is then
/// the real <c>year-end.close</c> and YE50 the real <c>year-end.reopen</c> (instead of increment A's <c>test.close</c>).
/// </summary>
public static class YearEndLedgerData
{
    public static IModule[] LedgerModules() => [.. AllModules(), new LedgerModule()];

    public static readonly DateOnly Y2026 = new(2026, 1, 1);

    /// <summary>When the givens close January–November (after E7, before the year-end close).</summary>
    public static readonly DateTimeOffset PeriodsClosedAt = new(2026, 5, 1, 11, 0, 0, TimeSpan.Zero);

    public static Command[] CloseMonths(int last, int year = 2026) =>
        [.. Enumerable.Range(1, last).Select(m => (Command)new ClosePeriod(Id(), new DateOnly(year, m, 1)))];

    /// <summary>The givens before any close, on the ledger: chart, 2950, 2027, E1–E5, E7, January–November closed, 2950 the result account.</summary>
    public static InMemoryKernel LedgerGivens(TestClock? clock = null, IModule[]? modules = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules ?? LedgerModules()), clock);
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
        clock.Now = PeriodsClosedAt;
        Given(kernel, [.. CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
        return kernel;
    }

    /// <summary>YE10 by <c>year-end.close</c>, committed at <see cref="YearEndTestData.CloseAt"/>.</summary>
    public static InMemoryKernel LedgerClosed(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = LedgerGivens(clock);
        clock.Now = CloseAt;
        Given(kernel, new CloseFiscalYear(Id(), Y2026));
        return kernel;
    }

    /// <summary>YE50 by <c>year-end.reopen</c>, committed at <see cref="YearEndTestData.ReverseAt"/>.</summary>
    public static InMemoryKernel LedgerReopened(TestClock? clock = null)
    {
        clock ??= new TestClock(SetupAt);
        var kernel = LedgerClosed(clock);
        clock.Now = ReverseAt;
        Given(kernel, new ReopenFiscalYear(Id(), Y2026, "Late supplier invoice"));
        return kernel;
    }
}
