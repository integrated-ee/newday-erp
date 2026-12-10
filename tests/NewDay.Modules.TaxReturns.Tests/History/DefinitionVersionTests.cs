using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>Asks the definitions slot for a country and records the conformance problems of the answer (VH8, VH10).</summary>
[ContractName("probe.return-versions")]
public sealed record ProbeVersions(Guid CommandId, string Country) : Command(CommandId);

[ContractName("probe.return-versions-answered")]
public sealed record VersionsAnswered(string Country, IReadOnlyList<string> Codes, IReadOnlyList<string> Problems) : Event;

public sealed record ProbeVersionsState(int Count);

public sealed class VersionsProbeModule : IModule
{
    public string Name => "probe-versions";

    public void Register(IModuleBuilder builder) => builder
        .Event<VersionsAnswered>()
        .Projection<ProbeVersionsState>("probe-versions.answers", (s, _) => new ProbeVersionsState((s?.Count ?? 0) + 1))
        .Handle<ProbeVersions>((c, reads) =>
        {
            var definitions = reads.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(reads.Context.Company, c.Country));
            return Decision.Emit(
                StreamId.For("probe-versions.answers", c.CommandId),
                new VersionsAnswered(c.Country, [.. definitions.Select(d => d.Code)], [.. TaxReturnVersions.Problems(definitions).Select(p => p.Code + ": " + p.Text)]));
        });
}

/// <summary>
/// Spec docs/specs/vat-returns-history.md §1 (VH1–VH8), core, with the test definition TESTV: one return code with
/// several definition versions, each from its own first period; the core resolves the version of a period for the
/// preview, filing, amendment-due, the period list and the close warnings, and checks the versions' conformance.
/// <para>
/// Scenarios covered here: VH1, VH2, VH3, VH4, VH5, VH6, VH7, VH8. VH9 is in <see cref="DefinitionVersionPropertyTests"/>.
/// </para>
/// </summary>
public sealed class DefinitionVersionTests
{
    private static readonly DateOnly June = M(2026, 6);
    private static readonly DateOnly July = M(2026, 7);

    /// <summary>A company created after this change, fiscal years from 2026 (TESTV recorded from 2026-01-01), the TV25 category and <paramref name="more"/>.</summary>
    private static InMemoryKernel Kernel(bool v2First = true, params Command[] more) =>
        NewCompanyKernel(VersionModules(v2First), D(2026, 1, 1), [TestVersionedReturnModule.Rate25(Id()), .. more]);

    /// <summary>VH2's documents: a sale of 100.00 at 24 % dated 10 Jun 2026; 100.00 at 25 % and 50.00 at 24 % dated 10 Jul 2026.</summary>
    private static Command[] Vh2Sales() =>
    [
        Sale(CustomerC, D(2026, 6, 10), Services(1m, 100.00m)),
        Sale(CustomerC, D(2026, 7, 10), Services(1m, 100.00m, TestVersionedReturnModule.Rate25Category), Services(1m, 50.00m)),
    ];

    private static (string Code, decimal Amount)[] Boxes(TaxReturn taxReturn) => [.. taxReturn.Boxes.Select(b => (b.Code, b.Amount))];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VH1_each_period_resolves_to_the_version_from_its_own_first_period_whatever_the_slots_order(bool v2First)
    {
        // [SCENARIO] VH1: v2 first in the slot's order, then v1 first; the answer is the same.
        var kernel = Kernel(v2First);

        var before = Assert.Throws<TaxReturnReadException>(() => Detail(kernel, Testv, M(2025, 12)));
        Assert.Equal((TaxReturnErrors.PeriodBeforeDefinition, "periodStart"), (before.Error.Code, before.Error.Field));
        Assert.Equal("The TESTV return applies to periods from 2026-01-01.", before.Error.Message);

        foreach (var start in new[] { M(2026, 1), M(2026, 6) })
        {
            var v1 = Detail(kernel, Testv, start);
            Assert.Equal(["S", "X"], v1.Layout.Boxes.Select(b => b.Code));
            Assert.Equal(Json(new[] { new TaxReturnTerm("S", 0.24m) }), Json(v1.Layout.Boxes.Single(b => b.Code == "X").Formula));
            Assert.StartsWith("{\"format\":\"testv-1\"", v1.Preview.File!.Content, StringComparison.Ordinal);
            Assert.Equal(TestVersionedReturnModule.V1Labels["en"], v1.ReturnLabels["en"]);
        }

        foreach (var start in new[] { M(2026, 7), M(2026, 11) })
        {
            var v2 = Detail(kernel, Testv, start);
            Assert.Equal(["S", "S0", "X"], v2.Layout.Boxes.Select(b => b.Code));
            Assert.Equal(Json(new[] { new TaxReturnTerm("S", 0.25m), new TaxReturnTerm("S0", 0.24m) }), Json(v2.Layout.Boxes.Single(b => b.Code == "X").Formula));
            Assert.StartsWith("{\"format\":\"testv-2\"", v2.Preview.File!.Content, StringComparison.Ordinal);
            Assert.Equal(TestVersionedReturnModule.V2Labels["en"], v2.ReturnLabels["en"]);
        }
    }

    [Fact]
    public void VH1_filing_before_the_first_version_is_refused_with_the_first_period_in_the_message()
    {
        // [SCENARIO] VH1 / decision 2: vat.file-return uses the same resolution and message.
        var kernel = Kernel();

        var refused = Try(kernel, File(Testv, M(2025, 12)));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.PeriodBeforeDefinition, "periodStart", "period-in-definition"), (error.Code, error.Field, error.Rule));
        Assert.Equal("The TESTV return applies to periods from 2026-01-01.", error.Message);
        Assert.False(refused.Committed);
    }

    [Fact]
    public void VH2_June_files_v1_and_July_files_v2_each_in_its_own_period_stream_and_format()
    {
        // [SCENARIO] VH2.
        var kernel = Kernel(true, Vh2Sales());

        var june = Run(kernel, File(Testv, June));
        var july = Run(kernel, File(Testv, July));

        var juneFiled = Filed(june);
        var julyFiled = Filed(july);
        Assert.Equal([("S", 100.00m), ("X", 24.00m)], Boxes(juneFiled.Return));
        Assert.Equal([("S", 100.00m), ("S0", 50.00m), ("X", 37.00m)], Boxes(julyFiled.Return));
        Assert.Equal(TaxReturnStreams.Period(Company, Testv, June), Assert.Single(june.Events, e => e.Event is TaxReturnFiled).Stream);
        Assert.Equal(TaxReturnStreams.Period(Company, Testv, July), Assert.Single(july.Events, e => e.Event is TaxReturnFiled).Stream);
        Assert.Equal("{\"format\":\"testv-1\",\"return\":\"TESTV\",\"period\":\"2026-06\",\"boxes\":{\"S\":\"100.00\",\"X\":\"24.00\"}}\n", juneFiled.File.Content);
        Assert.Equal("{\"format\":\"testv-2\",\"return\":\"TESTV\",\"period\":\"2026-07\",\"boxes\":{\"S\":\"100.00\",\"S0\":\"50.00\",\"X\":\"37.00\"}}\n", julyFiled.File.Content);
        Assert.Equal((TaxPeriodStatus.Filed, TaxPeriodStatus.Filed), (Period(kernel, Testv, June)!.Status, Period(kernel, Testv, July)!.Status));
    }

    [Fact]
    public void VH2_the_filing_simulates_to_the_same_events_and_writes_nothing()
    {
        // [SCENARIO] VH2 (simulate): design rule 3, for the v1 period June (July is v2 as before).
        var kernel = Kernel(true, Vh2Sales());
        var command = File(Testv, June);

        var simulated = Simulate(kernel, command);
        var executed = Run(kernel, command);

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
    }

    [Fact]
    public void VH3_a_line_at_a_rate_no_v1_box_selects_is_in_no_box_and_June_still_files()
    {
        // [SCENARIO] VH3: a 25 % line dated in June (the TV25 rate is dated from January: a wrongly dated rate).
        var kernel = Kernel(true, [.. Vh2Sales(), Sale(CustomerD, D(2026, 6, 15), Services(1m, 80.00m, TestVersionedReturnModule.Rate25Category))]);

        var preview = Detail(kernel, Testv, June, D(2026, 7, 5)).Preview;
        var filed = Filed(Run(kernel, File(Testv, June)));

        Assert.Equal([("S", 100.00m), ("X", 24.00m)], Boxes(preview.Return));
        Assert.Equal([("S", 100.00m), ("X", 24.00m)], Boxes(filed.Return));
    }

    [Fact]
    public void VH4_a_late_June_sale_raises_the_amendment_of_June_only_and_the_amendment_uses_v1s_formula()
    {
        // [SCENARIO] VH4: June and July filed; a 24 % sale of 200.00 dated 28 Jun, posted 3 Aug.
        var kernel = Kernel(true, [.. Vh2Sales(), File(Testv, June), File(Testv, July)]);

        var late = Run(kernel, SaleDated(CustomerC, D(2026, 8, 3), D(2026, 6, 28), Services(1m, 200.00m)));

        var invoice = Posted(late);
        var due = late.Events.Select(e => e.Event).OfType<TaxReturnAmendmentDue>().Where(d => d.ReturnCode == Testv).ToArray();
        Assert.Equal(Json(new[] { new TaxReturnAmendmentDue(Testv, June, invoice) }), Json(due));
        Assert.Equal([invoice], Period(kernel, Testv, June)!.LateDocuments);
        Assert.Empty(Period(kernel, Testv, July)!.LateDocuments);

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Testv, June)));
        Assert.Equal(
            Json(new[] { new TaxReturnBoxChange("S", 100.00m, 300.00m, 200.00m), new TaxReturnBoxChange("X", 24.00m, 72.00m, 48.00m) }),
            Json(amended.Difference.Boxes));
        Assert.Empty(amended.Difference.Annexes);
    }

    [Fact]
    public void VH5_one_row_per_period_from_the_first_period_labelled_by_its_version()
    {
        // [SCENARIO] VH5: lines in December 2025 and May–July 2026; today 4 Aug 2026.
        var kernel = NewCompanyKernel(VersionModules(), D(2025, 1, 1),
            TestVersionedReturnModule.Rate25(Id()),
            Sale(CustomerC, D(2025, 12, 10), Services(1m, 100.00m)),
            Sale(CustomerC, D(2026, 5, 10), Services(1m, 100.00m)),
            Sale(CustomerC, D(2026, 6, 10), Services(1m, 100.00m)),
            Sale(CustomerC, D(2026, 7, 10), Services(1m, 100.00m)));

        var rows = Periods(kernel, D(2026, 8, 4)).Where(r => r.ReturnCode == Testv).ToArray();

        Assert.Equal(Months(M(2026, 1), M(2026, 8)).Reverse(), rows.Select(r => r.Start));
        Assert.All(rows, r => Assert.Equal(
            r.Start >= TestVersionedReturnModule.V2From ? TestVersionedReturnModule.V2Labels["en"] : TestVersionedReturnModule.V1Labels["en"],
            r.ReturnLabels["en"]));
        Assert.Equal(
            MonthRow(Testv, M(2026, 8), TaxPeriodStatus.Open, overdue: false, ended: false),
            RowJson(rows[0]));
        Assert.Equal(
            MonthRow(Testv, M(2026, 6), TaxPeriodStatus.Open, overdue: true, ended: true),
            RowJson(rows[2]));
    }

    [Fact]
    public void VH5_with_TEST_offered_too_both_returns_are_listed_per_period_ordered_by_code()
    {
        // [SCENARIO] VH5 (second part).
        var kernel = NewCompanyKernel(VersionModules(withTest: true), D(2025, 1, 1),
            Sale(CustomerC, D(2025, 12, 10), Services(1m, 100.00m)),
            Sale(CustomerC, D(2026, 6, 10), Services(1m, 100.00m)));

        var keys = Keys(Periods(kernel, D(2026, 8, 4)), Test, Testv);

        Assert.Equal(
            Months(M(2026, 1), M(2026, 8)).Reverse().SelectMany(m => new[] { (Test, m), (Testv, m) }),
            keys);
    }

    [Fact]
    public void VH6_closing_a_month_warns_once_per_return_never_once_per_version()
    {
        // [SCENARIO] VH6: nothing filed; lines in June and July.
        var kernel = Kernel(true, Vh2Sales());

        var july = Close(kernel, July);
        var june = Close(kernel, June);

        Assert.Equal([(Testv, "2026-07-01")], NotFiled(july).Where(w => w.Code == Testv));
        Assert.Equal([(Testv, "2026-06-01")], NotFiled(june).Where(w => w.Code == Testv));
    }

    [Fact]
    public void VH7_a_channel_must_carry_the_format_of_the_periods_version()
    {
        // [SCENARIO] VH7: fake2 carries only testv-2.
        var kernel = Kernel(true, Vh2Sales());

        var juneChannels = Detail(kernel, Testv, June, D(2026, 8, 4)).Preview.Channels.Select(c => c.Code).ToArray();
        var julyChannels = Detail(kernel, Testv, July, D(2026, 8, 4)).Preview.Channels.Select(c => c.Code).ToArray();
        var june = Try(kernel, File(Testv, June, TestVersionedReturnModule.Fake2Channel));
        var july = Run(kernel, File(Testv, July, TestVersionedReturnModule.Fake2Channel));

        Assert.Equal([TaxFilingChannels.Manual, TestReturnModule.FakeChannel], juneChannels);
        Assert.Equal([TaxFilingChannels.Manual, TestReturnModule.FakeChannel, TestVersionedReturnModule.Fake2Channel], julyChannels);
        var error = Assert.Single(june.Errors);
        Assert.Equal((TaxReturnErrors.ChannelUnknown, "channel"), (error.Code, error.Field));
        Assert.False(june.Committed);
        Assert.Equal((TestVersionedReturnModule.Fake2Channel, TaxFilingStatus.Pending), (Filed(july).Channel, Filed(july).Status));
    }

    private static TaxReturnDefinition V1 => TestVersionedReturnModule.V1;

    private static TaxReturnDefinition V2 => TestVersionedReturnModule.V2;

    public static TheoryData<string, TaxReturnDefinition[], int> ProblemSets() => new()
    {
        { "as given", [V1, V2], 0 },
        { "as given, v2 first", [V2, V1], 0 },
        { "v2 quarterly", [V1, V2 with { PeriodMonths = 3 }], 1 },
        { "v2 from 2026-07-15", [V1, V2 with { ValidFrom = D(2026, 7, 15) }], 1 },
        { "two versions from 2026-01-01", [V1, V2 with { ValidFrom = D(2026, 1, 1) }], 1 },
        { "a single version", [V1], 0 },
        { "TEST beside TESTV", [TestReturnModule.Definition, V2, V1], 0 },
    };

    [Theory]
    [MemberData(nameof(ProblemSets))]
    public void VH8_the_conformance_check_finds_exactly_the_malformed_version_sets(string set, TaxReturnDefinition[] definitions, int problems)
    {
        // [SCENARIO] VH8 (decision 3): same PeriodMonths; distinct ValidFrom, each the first day of a period.
        var found = TaxReturnVersions.Problems(definitions);

        Assert.True(found.Count == problems, $"{set}: expected {problems} problem(s), got {Json(found)}.");
        Assert.All(found, p => Assert.Equal(Testv, p.Code));
        Assert.All(found, p => Assert.False(string.IsNullOrWhiteSpace(p.Text)));
    }

    [Fact]
    public void VH8_the_three_kinds_of_problem_are_told_apart()
    {
        var quarterly = Assert.Single(TaxReturnVersions.Problems([V1, V2 with { PeriodMonths = 3 }])).Text;
        var midMonth = Assert.Single(TaxReturnVersions.Problems([V1, V2 with { ValidFrom = D(2026, 7, 15) }])).Text;
        var same = Assert.Single(TaxReturnVersions.Problems([V1, V2 with { ValidFrom = D(2026, 1, 1) }])).Text;

        Assert.Equal(3, new[] { quarterly, midMonth, same }.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void VH8_every_shipped_countrys_definitions_conform()
    {
        // [SCENARIO] VH8 (last case): the definitions every shipped country offers. The distribution's modules are
        // asked for every country a company can have.
        static bool Localization(IModule m) => m.GetType().Namespace!.StartsWith("NewDay.Localization", StringComparison.Ordinal);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(
            [.. TaxReturnTestData.Modules().Where(m => !Localization(m)), .. NewDay.Server.Distribution.Modules().Where(Localization), new VersionsProbeModule()]));
        string[] countries =
        [
            "AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU", "IE", "IT", "LT", "LU", "LV", "MT",
            "NL", "PL", "PT", "RO", "SE", "SI", "SK", "NO", "GB", "US",
        ];

        var answers = countries.Select(c => Assert.IsType<VersionsAnswered>(Assert.Single(Run(kernel, new ProbeVersions(Id(), c)).Events).Event)).ToArray();

        Assert.All(answers, a => Assert.True(a.Problems.Count == 0, $"{a.Country}: {string.Join("; ", a.Problems)}"));
        Assert.Contains(answers, a => a.Country == "EE" && a.Codes.Contains(KmdReturn.Code));
    }

    [Fact]
    public void VH8_a_malformed_set_is_resolved_deterministically_and_never_throws()
    {
        // Decision 1: the core never throws on a malformed set; the later version in the slot's order wins a tie.
        TaxReturnDefinition[] tie = [V1, V2 with { ValidFrom = D(2026, 1, 1) }];

        var chosen = TaxReturnVersions.For(tie, Testv, M(2026, 3));
        var reversed = TaxReturnVersions.For([.. tie.Reverse()], Testv, M(2026, 3));

        Assert.Equal(TestVersionedReturnModule.V2Format, chosen!.Format);
        Assert.Equal(TestVersionedReturnModule.V1Format, reversed!.Format);
    }

    [Fact]
    public void Returns_lists_each_code_once_with_its_first_period_and_versions_oldest_first()
    {
        var returns = TaxReturnVersions.Returns([V2, TestReturnModule.Definition, V1]);

        Assert.Equal([Testv, Test], returns.Select(r => r.Code));
        var testv = returns[0];
        Assert.Equal(TestVersionedReturnModule.V1From, testv.FirstPeriod);
        Assert.Equal([TestVersionedReturnModule.V1Format, TestVersionedReturnModule.V2Format], testv.Versions.Select(v => v.Format));
        Assert.Equal([TestReturnModule.FormatCode], returns[1].Versions.Select(v => v.Format));
    }

    [Fact]
    public void A_date_that_starts_no_period_of_the_version_is_refused()
    {
        // Decision 2: the guards of the resolution stay (vat.period-start-invalid, field periodStart).
        var kernel = Kernel();

        var refused = Assert.Throws<TaxReturnReadException>(() => Detail(kernel, Testv, D(2026, 7, 15)));

        Assert.Equal((TaxReturnErrors.PeriodStartInvalid, "periodStart"), (refused.Error.Code, refused.Error.Field));
    }
}
