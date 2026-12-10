using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 4 (R50–R56): every cell carries its query; an amount cell explains to
/// per-account totals and journal lines, which the kernel's explain follows on to the command and actor; a formula
/// cell explains to its operand cells.
/// </summary>
public sealed class CellExplainTests
{
    [Fact]
    public async Task R50_a_trial_balance_cell_explains_to_its_account_and_journal_line()
    {
        var kernel = WithEntries();
        var reports = Reports(kernel);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        var query = Cell(tb, "ACCOUNTS:1200", "CLOSING").Query;
        Assert.Equal(new CellRef("ACCOUNTS:1200", "CLOSING"), query.Cell);
        Assert.Equal(CellMeasure.Net, query.Measure);
        Assert.Equal(["1200"], query.Accounts);
        Assert.Equal(((DateOnly?)null, D(3, 31)), (query.From, query.To));
        Assert.False(query.FlipSign);
        Assert.Empty(query.Operands);
        Assert.Empty(query.Dimensions);
        // R45: a run without knownAt fixes its read instant and puts it on every cell.
        Assert.NotNull(query.KnownAt);
        Assert.Equal(tb.KnownAt, query.KnownAt);

        var explained = await reports.ExplainCellAsync(query, cancellationToken: Ct);

        Assert.Equal(1240.00m, explained.Amount);
        Assert.Equal([new CellAccountTotal("1200", "Receivables", 1240.00m)], explained.Accounts);
        var e2 = SequenceOf(kernel, E2().CommandId);
        Assert.Equal([new CellLine(e2, 0, D(3, 10), "INV-1", null, "1200", 1240.00m, C)], explained.Lines);
        Assert.False(explained.Truncated);

        // The line is a kernel journal line target: explain follows it to the command and the actor.
        var line = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(e2, 0)), Ct);
        var entry = Assert.Single(line!.Entries);
        Assert.Equal("testjournal.post", entry.Command.CommandName);
        Assert.Equal("test-user", entry.Command.Actor.Id);
        Assert.Equal(1240.00m, line.Amount);
    }

    [Fact]
    public async Task R50_an_opening_balance_cell_ends_the_day_before_the_period()
    {
        var reports = Reports(WithEntries());
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        var opening = Cell(tb, "ACCOUNTS:1000", "OPENING").Query;
        Assert.Equal(((DateOnly?)null, D(2, 28)), (opening.From, opening.To));
        var explained = await reports.ExplainCellAsync(opening, cancellationToken: Ct);
        Assert.Equal(2500.00m, explained.Amount);
        Assert.Equal(["CAP-1"], explained.Lines.Select(l => l.DocumentNo));

        var net = Cell(tb, "ACCOUNTS:1000", "NET").Query;
        Assert.Equal(((DateOnly?)D(3, 1), D(3, 31)), (net.From, net.To));
        var none = await reports.ExplainCellAsync(net, cancellationToken: Ct);
        Assert.Equal(0m, none.Amount);
        Assert.Empty(none.Lines);
        Assert.Empty(none.Accounts);
    }

    [Fact]
    public async Task R51_an_expanded_row_cell_covers_every_picked_account_with_its_sign_flipped()
    {
        var kernel = WithEntries();
        var reports = Reports(kernel);
        var @is = await reports.RunAsync(StandardReports.IncomeStatement, April(), Ct);

        var query = Cell(@is, "INCOME", "YTD").Query;
        Assert.Equal(["3000", "3100"], query.Accounts);
        Assert.Equal(((DateOnly?)D(1, 1), D(4, 30)), (query.From, query.To));
        Assert.True(query.FlipSign);

        var explained = await reports.ExplainCellAsync(query, cancellationToken: Ct);
        Assert.Equal(1000.00m, explained.Amount);
        Assert.Equal([new CellAccountTotal("3000", "Revenue", -1000.00m)], explained.Accounts);
        var line = Assert.Single(explained.Lines);
        Assert.Equal((SequenceOf(kernel, E2().CommandId), 1, -1000.00m), (line.Sequence, line.Index, line.Amount));
    }

    [Fact]
    public async Task R52_a_formula_cell_explains_to_its_operands()
    {
        var reports = Reports(WithEntries());
        var @is = await reports.RunAsync(StandardReports.IncomeStatement, April(), Ct);

        var result = Cell(@is, "RESULT", "YTD");
        Assert.Equal(-100.00m, result.Amount);
        Assert.Equal(CellMeasure.Formula, result.Query.Measure);
        Assert.Empty(result.Query.Accounts);
        Assert.Equal([new CellRef("INCOME", "YTD"), new CellRef("EXPENSES", "YTD")], result.Query.Operands);
        Assert.Equal(
            [1000.00m, 1100.00m],
            result.Query.Operands.Select(o => Amount(@is, o.Row, o.Column)));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => reports.ExplainCellAsync(result.Query, cancellationToken: Ct));
    }

    [Fact]
    public async Task R53_debit_and_credit_cells_explain_to_their_own_lines_only()
    {
        var kernel = WithCorrection();
        var reports = Reports(kernel);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        var debit = Cell(tb, "ACCOUNTS:1200", "DEBIT").Query;
        Assert.Equal(CellMeasure.Debit, debit.Measure);
        var debits = await reports.ExplainCellAsync(debit, cancellationToken: Ct);
        Assert.Equal(2356.00m, debits.Amount);
        Assert.Equal(
            [(SequenceOf(kernel, E2().CommandId), 1240.00m), (SequenceOf(kernel, E2b().CommandId), 1116.00m)],
            debits.Lines.Select(l => (l.Sequence, l.Amount)));
        Assert.Equal([new CellAccountTotal("1200", "Receivables", 2356.00m)], debits.Accounts);

        var credit = Cell(tb, "ACCOUNTS:1200", "CREDIT").Query;
        Assert.Equal(CellMeasure.Credit, credit.Measure);
        var credits = await reports.ExplainCellAsync(credit, cancellationToken: Ct);
        Assert.Equal(1240.00m, credits.Amount);
        Assert.Equal([(SequenceOf(kernel, E2Reversal().CommandId), -1240.00m)], credits.Lines.Select(l => (l.Sequence, l.Amount)));
        Assert.Equal([new CellAccountTotal("1200", "Receivables", 1240.00m)], credits.Accounts);
    }

    [Fact]
    public async Task R54_a_cell_of_a_filtered_report_carries_the_filter_and_explains_to_matching_lines_only()
    {
        var kernel = WithEntries();
        var reports = Reports(kernel);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(dimensions: new DimensionFilter("DEPT", "ADMIN")), Ct);

        var query = Cell(tb, "ACCOUNTS:4000", "CLOSING").Query;
        Assert.Equal([new DimensionFilter("DEPT", "ADMIN")], query.Dimensions);
        var explained = await reports.ExplainCellAsync(query, cancellationToken: Ct);
        Assert.Equal([(SequenceOf(kernel, E3().CommandId), 0)], explained.Lines.Select(l => (l.Sequence, l.Index)));

        // The total's cell totals only ADMIN lines too: not E5's 4100 line (April) and not E3's 2100 line (no value).
        var total = await reports.ExplainCellAsync(Cell(tb, "ACCOUNTS", "CLOSING").Query, cancellationToken: Ct);
        Assert.Equal(300.00m, total.Amount);
        Assert.Single(total.Lines);
    }

    [Fact]
    public async Task R55_the_amount_covers_every_line_even_when_the_list_is_truncated()
    {
        var reports = Reports(WithEntries());
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        var explained = await reports.ExplainCellAsync(Cell(tb, "ACCOUNTS", "DEBIT").Query, maxLines: 1, Ct);

        Assert.Equal(1540.00m, explained.Amount);
        Assert.Equal([new CellAccountTotal("1200", "Receivables", 1240.00m), new CellAccountTotal("4000", "Purchases", 300.00m)], explained.Accounts);
        Assert.Single(explained.Lines);
        Assert.True(explained.Truncated);
    }

    [Fact]
    public async Task R56_a_known_at_cell_lists_only_lines_known_then()
    {
        var kernel = WithCorrection();
        var reports = Reports(kernel);
        var knownAt = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(knownAt), Ct);

        var query = Cell(tb, "ACCOUNTS:1200", "CLOSING").Query;
        Assert.Equal(knownAt, query.KnownAt);
        var explained = await reports.ExplainCellAsync(query, cancellationToken: Ct);

        Assert.Equal(1240.00m, explained.Amount);
        Assert.Equal([SequenceOf(kernel, E2().CommandId)], explained.Lines.Select(l => l.Sequence));
    }
}
