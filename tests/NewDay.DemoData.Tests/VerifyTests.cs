using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// <c>verify</c> on runs other than the shared one (docs/specs/demo-data.md 7): Today on a month's last day (V3 with the
/// month-end revaluation of USD payables), V4 caught when the VAT accounts move outside the returns, and VD filed for
/// exactly the months with EU sales.
/// </summary>
public sealed class VerifyTests
{
    [Theory]
    [InlineData("2026-10-31")]
    [InlineData("2026-09-30")]
    public async Task With_Today_on_a_month_s_last_day_verify_passes_V3_included(string today)
    {
        // The review's finding: on a month-end Today the revaluation of open USD payables is posted that day, and V3 takes
        // the control accounts without the revaluation entries.
        var day = DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture);
        var run = (await Demo.RunAsync(Demo.SmallRun(today: day))).AssertComplete();
        Assert.Contains(run.CommandsNamed("revaluation.post"), c => c.Date("postingDate") == day);

        var verify = await DemoGenerator.VerifyAsync(run.Options, run.Target, new DemoRunSettings { SystemClock = Demo.SystemClock(Demo.SystemDate) }, Demo.Ct);

        var v3 = Assert.Single(verify.Checks, c => c.Id == "V3");
        Assert.True(v3.Passed, string.Join("; ", v3.Findings));
        Assert.True(verify.Passed, string.Join("; ", verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));
        Assert.True(run.Report.Verification?.Passed, "The verify after generate did not pass.");
        VdMonths.AssertFiledForExactlyTheMonthsWithEuSales(run);
    }

    [Fact]
    public async Task V4_fails_when_an_input_VAT_invoice_is_posted_into_a_filed_month_and_never_amended()
    {
        // Right after October's KMD is filed (October closes later, in an owner plan after the agent's VAT payment), a copy
        // of an earlier EUR purchase invoice with input VAT is posted by hand, dated 15 Oct. Its input VAT moves the
        // deductible account in October, but no return covers it: no amendment is filed. (A journal onto the VAT account
        // is refused by the kernel: only documents post to it.)
        var target = new MemoryTarget();
        NewDay.Modules.Purchasing.PostPurchaseInvoice? withVat = null;
        var tampered = false;
        DemoPlanInterceptor afterOctoberFiling = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode != ExecutionMode.Execute || !result.Committed)
            {
                return result;
            }

            foreach (var step in result.Steps)
            {
                if (step.Command is NewDay.Modules.Purchasing.PostPurchaseInvoice invoice
                    && step.Events.Select(e => Demo.Json(e.Event)).Any(e => e.Has("tax") && e.Dec("tax") > 0 && e.Str("currency") == "EUR"))
                {
                    withVat ??= invoice;
                }
            }

            var filesOctober = plan.Plan.Commands.Any(c => Demo.ContractName(c) == "vat.file-return"
                && Demo.Json(c).Str("returnCode") == "KMD" && Demo.Json(c).Date("periodStart") == new DateOnly(2026, 10, 1));
            if (filesOctober && !tampered)
            {
                tampered = true;
                Assert.NotNull(withVat);
                var late = withVat with
                {
                    CommandId = Guid.NewGuid(),
                    VendorInvoiceNo = "LATE-TAMPER-1",
                    DocumentDate = new DateOnly(2026, 10, 15),
                    PostingDate = new DateOnly(2026, 10, 15),
                    SupplyDate = null,
                    DueDate = null,
                };
                var context = plan.Context! with { Actor = DemoActors.Agent, OnBehalfOf = DemoActors.Accountant };
                using var at = target.Clock.Set(Demo.Tallinn(plan.BusinessDate, 17).AddSeconds(30));
                var posted = await target.Kernel.ExecuteAsync(context, late, ct);
                Assert.True(posted.Committed, $"The late invoice was refused: {Demo.Canonical(posted.Errors)}");
            }

            return result;
        };

        var run = await Demo.RunAsync(Demo.SmallRun(), target, afterOctoberFiling);

        Assert.True(tampered, "October's KMD was never filed.");
        var verify = await DemoGenerator.VerifyAsync(run.Options, target, new DemoRunSettings { SystemClock = Demo.SystemClock(Demo.SystemDate) }, Demo.Ct);
        var v4 = Assert.Single(verify.Checks, c => c.Id == "V4");
        Assert.False(v4.Passed, "V4 passed although October's input VAT moved outside every return.");
        Assert.Contains(v4.Findings, f => f.Contains("2026-10", StringComparison.Ordinal) || f.Contains("October", StringComparison.Ordinal));
        Assert.False(verify.Passed);
    }
}

/// <summary>V4's VD half, from the kernel's log: VD is filed for exactly the months with EU sales whose returns are due.</summary>
internal static class VdMonths
{
    private static readonly string[] EuPrefixes = ["FI", "LV", "SE"];

    public static void AssertFiledForExactlyTheMonthsWithEuSales(RecordedRun run)
    {
        // Only the VAT number's prefix decides the treatment (5.2): FI, LV and SE customers are EU customers.
        var eu = run.CommandsNamed("customer.create")
            .Where(c => c.StrOrNull("vatNumber") is { } vat && EuPrefixes.Any(p => vat.StartsWith(p, StringComparison.Ordinal)))
            .Select(c => c.Id("customerId"))
            .ToHashSet();
        var due = Enumerable.Range(0, run.Report.Months + 1)
            .Select(i => run.Report.Start.AddMonths(i))
            .Where(m => m.AddMonths(1).AddDays(19) <= run.Report.Today)
            .ToHashSet();
        var withEuSales = run.Events("sales.invoice-posted")
            .Where(e => eu.Contains(e.Id("customerId")))
            .Select(e => Demo.MonthStart(e.Date("vatDate")))
            .Where(due.Contains)
            .ToHashSet();
        var vd = run.Events("vat.return-filed").Where(e => e.Str("returnCode") == "VD").Select(e => e.Date("periodStart")).ToArray();

        Assert.NotEmpty(withEuSales);
        Assert.Equal(vd.Length, vd.Distinct().Count());
        Assert.Equal(withEuSales.Order(), vd.Order());
    }
}
