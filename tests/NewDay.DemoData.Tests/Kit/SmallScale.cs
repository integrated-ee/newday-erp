using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The small scale's table of docs/specs/demo-data.md 3.4, counted from the kernel's committed events and the engine's
/// committed commands. For a small run with Today in December 2026 (Start 1 Sep 2026); DD40 and DD12 use them.
/// </summary>
internal static class SmallScale
{
    public static readonly DateOnly[] FullMonths = [new(2026, 9, 1), new(2026, 10, 1), new(2026, 11, 1)];

    public static void All(RecordedRun run)
    {
        Resources(run);
        Customers(run);
        Vendors(run);
        TimeEntries(run);
        Opportunities(run);
        Quotes(run);
        SalesInvoices(run);
        CreditMemos(run);
        PurchaseInvoices(run);
        BankStatements(run);
        Payroll(run);
        Depreciation(run);
        VatReturns(run);
        ClosedMonths(run);
    }

    public static void Resources(RecordedRun run) => Assert.Equal(6, run.CommandsNamed("resource.create").Count);

    /// <summary>15 customers: 12 at Start and one a month; the internal customer "{company} sisetööd" is not counted (see SCENARIOS.md).</summary>
    public static void Customers(RecordedRun run) => Assert.Equal(15, ExternalCustomers(run).Count);

    public static IReadOnlyList<JsonElement> ExternalCustomers(RecordedRun run) =>
        run.CommandsNamed("customer.create").Where(c => c.Str("name") != $"{run.Options.CompanyName} sisetööd").ToArray();

    public static void Vendors(RecordedRun run) => Assert.Equal(10, run.CommandsNamed("vendor.create").Count);

    public static void TimeEntries(RecordedRun run) => Assert.InRange(run.Events("project-entry.time-recorded").Count, 500, 900);

    public static void Opportunities(RecordedRun run)
    {
        var created = run.Events("crm.opportunity-created").Count;
        var won = run.Events("crm.opportunity-won").Count;
        var lost = run.Events("crm.opportunity-lost").Count;
        Assert.InRange(created, 6, 10);
        Assert.True(won >= 1, "No opportunity was won.");
        Assert.True(lost >= 1, "No opportunity was lost.");
        Assert.True(created - won - lost >= 1, "No opportunity is open at Today.");
    }

    public static void Quotes(RecordedRun run)
    {
        Assert.NotEmpty(run.Events("sales.quote-accepted"));
        Assert.NotEmpty(run.Events("sales.quote-declined").Concat(run.Events("sales.quote-expired")));
    }

    public static void SalesInvoices(RecordedRun run)
    {
        Assert.InRange(run.Events("sales.invoice-posted").Count, 18, 32);
        var invoiceDates = run.Events("sales.invoice-posted").ToDictionary(e => e.Str("no"), e => e.Date("postingDate"));
        var projectInvoices = run.Events("project.invoiced");
        var retainerMonths = run.Events("contract.period-invoiced").Select(e => Demo.MonthStart(invoiceDates[e.Str("invoiceNo")])).ToHashSet();
        foreach (var month in FullMonths)
        {
            var inMonth = projectInvoices.Where(e => Demo.MonthStart(e.Date("postingDate")) == month).ToArray();
            Assert.True(inMonth.Any(e => e.Arr("planLineCodes").Count == 0 && e.Arr("entryIds").Count > 0), $"No time-and-materials invoice dated in {month:yyyy-MM}.");
            Assert.True(inMonth.Any(e => e.Arr("planLineCodes").Count > 0), $"No milestone invoice dated in {month:yyyy-MM}.");
            Assert.True(retainerMonths.Contains(month), $"No retainer invoice dated in {month:yyyy-MM}.");
        }
    }

    public static void CreditMemos(RecordedRun run) => Assert.Single(run.Events("sales.credit-memo-posted"));

    public static void PurchaseInvoices(RecordedRun run)
    {
        var invoices = run.Events("purchase.invoice-posted");
        Assert.InRange(invoices.Count, 30, 50);
        foreach (var month in FullMonths)
        {
            var inMonth = invoices.Where(e => Demo.MonthStart(e.Date("postingDate")) == month).ToArray();
            Assert.True(inMonth.Any(e => e.Str("currency") == "USD"), $"No USD purchase invoice in {month:yyyy-MM}.");
            Assert.True(inMonth.Count(e => e.Str("currency") == "EUR") >= 2, $"Fewer than two EUR purchase invoices in {month:yyyy-MM}.");
        }
    }

    /// <summary>One statement per working day from Start to the working day before Today.</summary>
    public static void BankStatements(RecordedRun run)
    {
        var dates = run.Events("bank.statement-imported").Select(e => e.Date("toDate")).ToArray();
        var expected = Demo.WorkingDays(run.Report.Start, run.Report.Today.AddDays(-1)).ToArray();
        Assert.Equal(dates.Length, dates.Distinct().Count());
        Assert.Equal(expected, dates.Order().ToArray());
    }

    public static IReadOnlyList<JsonElement> PayrollJournals(RecordedRun run) =>
        run.Events("ledger.journal-posted").Where(e => e.StrOrNull("description")?.StartsWith("Payroll", StringComparison.Ordinal) == true).ToArray();

    /// <summary>3 monthly payroll journals, one reversal and one corrected journal (dated in the reopened month R = September).</summary>
    public static void Payroll(RecordedRun run)
    {
        var payroll = PayrollJournals(run);
        Assert.Equal(4, payroll.Count);
        Assert.Equal(2, payroll.Count(e => Demo.MonthStart(e.Date("postingDate")) == FullMonths[0]));
        Assert.Single(payroll, e => Demo.MonthStart(e.Date("postingDate")) == FullMonths[1]);
        Assert.Single(payroll, e => Demo.MonthStart(e.Date("postingDate")) == FullMonths[2]);
        var reversal = Assert.Single(run.Events("ledger.journal-reversed"));
        Assert.Equal(payroll[0].Str("no"), reversal.Str("no"));
        Assert.Equal(FullMonths[0], Demo.MonthStart(reversal.Date("postingDate")));
    }

    public static void Depreciation(RecordedRun run)
    {
        var depr = run.Events("ledger.journal-posted").Where(e => e.StrOrNull("recurringCode") == "DEPR").Select(e => e.Date("postingDate")).Order().ToArray();
        Assert.Equal([new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 31), new DateOnly(2026, 11, 30)], depr);
    }

    public static void VatReturns(RecordedRun run)
    {
        var filed = run.Events("vat.return-filed").Select(e => (Code: e.Str("returnCode"), Period: e.Date("periodStart"))).Order().ToArray();
        Assert.Equal(
            [("KMD", FullMonths[0]), ("KMD", FullMonths[1]), ("VD", FullMonths[0]), ("VD", FullMonths[1])],
            filed);
        Assert.All(run.Events("vat.return-filed"), e => Assert.Equal("manual", e.Str("channel")));
        var amended = Assert.Single(run.Events("vat.return-amended"));
        Assert.Equal(("KMD", FullMonths[0]), (amended.Str("returnCode"), amended.Date("periodStart")));
    }

    /// <summary>The months closed at Today, from the kernel's period events in commit order.</summary>
    public static IReadOnlySet<DateOnly> ClosedAtEnd(RecordedRun run)
    {
        var closed = new HashSet<DateOnly>();
        foreach (var e in run.Kernel.Log)
        {
            if (e.ContractName == "period.closed")
            {
                closed.Add(Demo.Json(e.Event).Date("start"));
            }
            else if (e.ContractName == "period.reopened")
            {
                closed.Remove(Demo.Json(e.Event).Date("start"));
            }
        }

        return closed;
    }

    /// <summary>Closed: Jan–Aug 2026 (before Start), Sep and Oct 2026; open: Nov and Dec 2026.</summary>
    public static void ClosedMonths(RecordedRun run)
    {
        var expected = Enumerable.Range(1, 10).Select(m => new DateOnly(2026, m, 1)).ToHashSet();
        Assert.Equal(expected.Order(), ClosedAtEnd(run).Order());
    }
}
