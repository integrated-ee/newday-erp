using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services open question 16 (#286, orchestrator decision 1 Dec): WIP as of a date is the state as of that date, so
/// an invoice posted on or before it counts as invoiced even when a credit memo after the date credits it. WIP reads the
/// unbilled row, the ledger and the invoice links of the invoices concerned, not a row of every entry.
/// </summary>
public sealed class WipAsOfCreditTests
{
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    [Fact]
    public void An_invoice_credited_after_the_as_of_date_still_counts_as_invoiced_as_of_it()
    {
        // SI-1 (20 Nov) bills the month; SC-1 (2 Dec) credits it, so E1, X1, E2, E3 are unbilled again from 2 Dec.
        var kernel = MonthKernel([.. WipSetup(), InvoiceTm(Nov30, Nov20), CreditMemo("SI-1", Dec2)]);

        // As of 30 Nov the month was invoiced: no WIP, nothing posted.
        var november = Run(kernel, Wip(Nov30));
        Assert.Empty(november.Events);
        Assert.Empty(november.JournalEntries);

        // As of 31 Dec the credit counts: the month is WIP again.
        Assert.Equal(1529.65m, Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Dec31)))).Wip);
    }

    [Fact]
    public void Work_credited_after_the_as_of_date_and_invoiced_again_later_counts_once_as_invoiced()
    {
        // SI-1 (20 Nov) bills the month, SC-1 (2 Dec) credits it, SI-2 (2 Dec) bills it again.
        var kernel = MonthKernel([.. WipSetup(), InvoiceTm(Nov30, Nov20), CreditMemo("SI-1", Dec2), InvoiceTm(Nov30, Dec2)]);

        Assert.Empty(Run(kernel, Wip(Nov30)).Events);
        Assert.Empty(Run(kernel, Wip(Dec31)).Events);
    }

    [Fact]
    public void An_invoice_credited_on_or_before_the_as_of_date_puts_its_work_back_even_when_invoiced_again_after_it()
    {
        // SI-1 (20 Nov, up to 5 Nov) credited by SC-1 (20 Nov); SI-2 (2 Dec) bills the month again, after the as-of date.
        var kernel = MonthKernel([.. WipSetup(), InvoiceTm(Nov5, Nov20), CreditMemo("SI-1", Nov20), InvoiceTm(Nov30, Dec2)]);

        Assert.Equal(1529.65m, Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Nov30)))).Wip);
    }
}
