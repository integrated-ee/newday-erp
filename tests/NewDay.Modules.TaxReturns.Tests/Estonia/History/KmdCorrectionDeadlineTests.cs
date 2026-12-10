using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// docs/specs/vat-returns-history.md, "EE pack v20 (#498, #499)", decisions E1–E4 and scenarios KD1–KD9 (#498): EMTA rule
/// KMD2, a return of the previous calendar year can be corrected electronically until 20 July. The period's preview (the
/// read, which knows today) warns <c>localization.ee.kmd-correction-deadline-passed</c> on a KMD amendment past that day
/// and points to the manual route; nothing is refused, and the commands (which have no clock) are unchanged. KD10, the
/// core slot, is in <see cref="NewDay.Modules.TaxReturns.Tests.History.PeriodWarningsSlotTests"/>.
/// </summary>
public sealed class KmdCorrectionDeadlineTests
{
    private const string Code = "localization.ee.kmd-correction-deadline-passed";

    private static readonly DateOnly June2025 = M(2025, 6);

    private static readonly DateOnly Dec2024 = M(2024, 12);

    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    /// <summary>"June filed": Demo OÜ's June 2025 (VH20's documents) filed by hand (VH21).</summary>
    private static InMemoryKernel JuneFiled()
    {
        var kernel = DemoKernel();
        KmdHistoryTests.PostJune2025(kernel);
        Run(kernel, File(Kmd, June2025));
        return kernel;
    }

    /// <summary>"June late": June filed, then VH40's SI-65 (dated 30 Jun 2025, posted 16 Jul 2025), so June needs an amendment.</summary>
    private static InMemoryKernel JuneLate()
    {
        var kernel = JuneFiled();
        PostSi(kernel, 65, SaleDated(CustomerC, D(2025, 7, 16), D(2025, 6, 30), Services(1m, 500.00m)));
        return kernel;
    }

    private static TypedError[] Deadline(IEnumerable<TypedError> warnings) => [.. warnings.Where(w => w.Code == Code)];

    private static string Args(string periodStart, string year, string deadline) => Json(new SortedDictionary<string, string>(StringComparer.Ordinal)
    {
        ["deadline"] = deadline,
        ["periodStart"] = periodStart,
        ["returnCode"] = Kmd,
        ["year"] = year,
    });

    // ---------------------------------------------------------------- KD1–KD3: the warning on the read

    [Fact]
    public void KD1_a_June_2025_amendment_read_on_21_July_2026_warns_that_the_electronic_deadline_has_passed()
    {
        // [SCENARIO] KD1.
        var detail = Detail(JuneLate(), Kmd, June2025, D(2026, 7, 21));

        Assert.Equal(TaxReturnNextStep.Amend, detail.Preview.Next);
        var warning = Assert.Single(Deadline(detail.Preview.Warnings));
        Assert.Same(warning, detail.Preview.Warnings[^1]);
        Assert.Equal(("channel", "kmd-correction-deadline"), (warning.Field, warning.Rule));
        Assert.Equal(Args("2025-06-01", "2025", "2026-07-20"), SortedArgs(warning));
        Assert.Equal("vat.amend-return", warning.Suggestion?.Command);
        Assert.False(warning.Args!.ContainsKey("confirmKey"), "The deadline warning must never hold filing back.");
        Assert.Equal(EstonianVatReturnErrors.KmdCorrectionDeadlinePassed, warning.Code);
    }

    [Theory]
    [InlineData("2025-07-20")] // the same year
    [InlineData("2026-01-10")] // the next year, before the deadline
    [InlineData("2026-07-20")] // the deadline day itself is still in time
    public void KD2_no_warning_on_or_before_20_July_of_the_next_year(string today)
    {
        // [SCENARIO] KD2.
        var detail = Detail(JuneLate(), Kmd, June2025, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(TaxReturnNextStep.Amend, detail.Preview.Next);
        Assert.Empty(Deadline(detail.Preview.Warnings));
    }

    [Fact]
    public void KD3_on_4_December_2026_the_KMD5_amendment_warns_and_its_preview_is_otherwise_unchanged()
    {
        // [SCENARIO] KD3: the warning is all that changes; the read writes nothing.
        var kernel = JuneLate();
        var snapshot = Snapshot(kernel);
        var inTime = Detail(kernel, Kmd, June2025, D(2026, 7, 20));

        var late = Detail(kernel, Kmd, June2025, Dec4);

        Assert.Single(Deadline(late.Preview.Warnings));
        Assert.Equal(TaxReturnNextStep.Amend, late.Preview.Next);
        Assert.Equal(
            Json(new[] { new TaxReturnBoxChange("1", 2600.00m, 3100.00m, 500.00m), new TaxReturnBoxChange("4", 656.00m, 766.00m, 110.00m), new TaxReturnBoxChange("12", 238.00m, 348.00m, 110.00m) }),
            Json(late.Preview.Difference!.Boxes));
        Assert.Equal(inTime.Preview.File!.Hash, late.Preview.File!.Hash);
        Assert.Equal(Json(inTime.Preview.Warnings), Json(late.Preview.Warnings.Where(w => w.Code != Code)));
        Assert.Equal(Json(inTime.Preview.Channels), Json(late.Preview.Channels));
        Assert.Equal(snapshot, Snapshot(kernel));
    }

    // ---------------------------------------------------------------- KD4, KD5: the commands are unchanged

    [Fact]
    public void KD4_the_amendment_past_the_deadline_commits_as_VH41_with_no_deadline_warning_or_error()
    {
        // [SCENARIO] KD4: commands have no today (decision E1).
        var kernel = JuneLate();
        var detail = Detail(kernel, Kmd, June2025, Dec4);
        Assert.Single(Deadline(detail.Preview.Warnings));
        var amend = Amend(Kmd, June2025, TaxFilingChannels.Manual, detail.Preview.File!.Hash);

        var simulated = Simulate(kernel, amend);
        var executed = Run(kernel, amend);

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        var amended = OneEvent<TaxReturnAmended>(executed);
        Assert.Equal((2, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Equal(KmdHistoryTests.Golden("kmd", "kmd-2025-06-amended.xml"), amended.File.Content);
        Assert.Empty(Deadline(executed.Steps.SelectMany(s => s.Warnings)));
        Assert.Empty(Deadline(simulated.Steps.SelectMany(s => s.Warnings)));
        Assert.Empty(executed.Errors);
    }

    [Fact]
    public async Task KD5_through_emta_the_late_amendment_is_not_refused_and_the_local_fake_accepts_it()
    {
        // [SCENARIO] KD5: the local fake has no clock (decision 8), so it cannot apply KMD2.
        var kernel = JuneLate();
        Assert.Single(Deadline(Detail(kernel, Kmd, June2025, Dec4).Preview.Warnings));

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, June2025, KmdReturn.ChannelCode)));

        Assert.Equal(KmdReturn.ChannelCode, amended.Channel);
        var outcome = await new TaxFilingWorker(kernel, kernel, [new LocalEmtaFilingChannel()], Tenant)
            .HandleAsync(kernel.Log.Last(e => e.Event is TaxReturnAmended), Ct);
        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
    }

    // ---------------------------------------------------------------- KD6–KD8: only a KMD amendment warns

    [Fact]
    public void KD6_no_warning_when_nothing_is_to_be_filed_or_when_the_period_was_never_filed()
    {
        // [SCENARIO] KD6: June filed with nothing late (None); December 2024 with lines and never filed (File).
        var kernel = JuneFiled();
        PostSi(kernel, 121, Sale(CustomerC, D(2024, 12, 10), Services(1m, 1200.00m)));

        var june = Detail(kernel, Kmd, June2025, Dec4);
        var december = Detail(kernel, Kmd, Dec2024, Dec4);

        Assert.Equal((TaxReturnNextStep.None, TaxReturnNextStep.File), (june.Preview.Next, december.Preview.Next));
        Assert.Empty(Deadline(june.Preview.Warnings));
        Assert.Empty(Deadline(december.Preview.Warnings));
    }

    [Fact]
    public void KD7_a_KMD4_amendment_of_December_2024_warns_from_21_July_2025()
    {
        // [SCENARIO] KD7.
        var kernel = DemoKernel();
        PostSi(kernel, 121, Sale(CustomerC, D(2024, 12, 10), Services(1m, 1200.00m)));
        Run(kernel, File(Kmd, Dec2024));
        PostSi(kernel, 122, SaleDated(CustomerC, D(2025, 1, 10), D(2024, 12, 15), Services(1m, 100.00m)));

        var onTime = Detail(kernel, Kmd, Dec2024, D(2025, 7, 20));
        var late = Detail(kernel, Kmd, Dec2024, D(2025, 7, 21));

        Assert.Equal((TaxReturnNextStep.Amend, TaxReturnNextStep.Amend), (onTime.Preview.Next, late.Preview.Next));
        Assert.Empty(Deadline(onTime.Preview.Warnings));
        Assert.Equal(Args("2024-12-01", "2024", "2025-07-20"), SortedArgs(Assert.Single(Deadline(late.Preview.Warnings))));
    }

    [Fact]
    public void KD8_a_VD_amendment_past_the_deadline_gets_no_KMD_deadline_warning()
    {
        // [SCENARIO] KD8: KMD2 is a rule of the KMD, not of the EU sales list (decision E3, open question E-Q4).
        var kernel = JuneFiled();
        Run(kernel, File(Vd, June2025));
        Run(kernel, SaleDated(CustomerN, D(2025, 7, 16), D(2025, 6, 25), Services(1m, 300.00m)));

        var vd = Detail(kernel, Vd, June2025, Dec4);
        var kmd = Detail(kernel, Kmd, June2025, Dec4);

        Assert.Equal(TaxReturnNextStep.Amend, vd.Preview.Next);
        Assert.Empty(Deadline(vd.Preview.Warnings));
        Assert.Single(Deadline(kmd.Preview.Warnings)); // the same late sale makes KMD June an amendment, which warns
    }

    [Fact]
    public void KD7_a_KMD6_amendment_of_July_2025_warns_on_21_July_2026_and_not_on_20_July()
    {
        // KMD6-era case (review of #555): July 2025 filed, then a sale dated 30 Jul 2025 posted 12 Aug 2025.
        var july = M(2025, 7);
        var kernel = DemoKernel();
        PostSi(kernel, 71, Sale(CustomerC, D(2025, 7, 10), Services(1m, 2000.00m)));
        Run(kernel, File(Kmd, july));
        PostSi(kernel, 72, SaleDated(CustomerC, D(2025, 8, 12), D(2025, 7, 30), Services(1m, 500.00m)));

        var onTime = Detail(kernel, Kmd, july, D(2026, 7, 20));
        var late = Detail(kernel, Kmd, july, D(2026, 7, 21));

        Assert.Contains(late.Layout.Boxes, b => b.Code == "1^2"); // the KMD6 layout
        Assert.Equal((TaxReturnNextStep.Amend, TaxReturnNextStep.Amend), (onTime.Preview.Next, late.Preview.Next));
        Assert.Empty(Deadline(onTime.Preview.Warnings));
        var warning = Assert.Single(Deadline(late.Preview.Warnings));
        Assert.Same(warning, late.Preview.Warnings[^1]);
        Assert.Equal(Args("2025-07-01", "2025", "2026-07-20"), SortedArgs(warning));
    }

    // ---------------------------------------------------------------- KD9: the deadline (property)

    [Fact]
    public void KD9_the_deadline_is_20_July_of_the_next_year_and_passed_only_after_it()
    {
        // [SCENARIO] KD9: every month 2020-01 … 2030-12 against every day 2020-01-01 … 2032-12-31.
        var failures = new List<string>();
        for (var period = new DateOnly(2020, 1, 1); period <= new DateOnly(2030, 12, 1); period = period.AddMonths(1))
        {
            var deadline = KmdReturn.CorrectionDeadline(period);
            if (deadline != new DateOnly(period.Year + 1, 7, 20))
            {
                failures.Add($"deadline of {period:yyyy-MM}: {deadline:yyyy-MM-dd}");
            }

            var wasPassed = false;
            for (var day = new DateOnly(2020, 1, 1); day <= new DateOnly(2032, 12, 31); day = day.AddDays(1))
            {
                var passed = KmdReturn.CorrectionDeadlinePassed(period, day);
                var years = day.Year - period.Year;
                var expected = years >= 2 || (years == 1 && (day.Month > 7 || (day.Month == 7 && day.Day > 20)));
                if (passed != expected || (wasPassed && !passed) || (years <= 0 && passed))
                {
                    failures.Add($"{period:yyyy-MM} on {day:yyyy-MM-dd}: {passed}");
                }

                wasPassed |= passed;
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures.Take(10)));
    }

    [Theory]
    [InlineData("2025-12-01", "2026-07-20", false)] // E-Q2: a December return is of its period's year
    [InlineData("2025-12-01", "2026-07-21", true)]
    [InlineData("2024-01-01", "2026-12-04", true)]
    [InlineData("2026-06-01", "2026-12-04", false)]
    public void KD9_examples(string periodStart, string today, bool passed)
    {
        var period = DateOnly.Parse(periodStart, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(passed, KmdReturn.CorrectionDeadlinePassed(period, DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)));
    }
}
