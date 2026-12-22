using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// The invariants of spec docs/specs/vat-returns-history.md that the core's definition versions touch:
/// <list type="bullet">
/// <item><b>Exactly one version per period</b>: for random version sets that pass <see cref="TaxReturnVersions.Problems"/>
/// and random period starts, resolution picks the version with the greatest first period on or before the start, or none
/// before the first; the preview, the period list and the close warnings use that version;</item>
/// <item><b>VH9, replay gives the same return and simulate equals commit</b>: random postings, filings and amendments of
/// TESTV across January–December 2026 (<see cref="KernelProperties.Check"/> proves simulate = execute, refusals change
/// nothing, balanced entries and replay), and every filed or previewed TESTV return equals the sum of its version's tax
/// lines per box.</item>
/// </list>
/// </summary>
public sealed class DefinitionVersionPropertyTests
{
    private static readonly DateOnly[] Starts = Months(M(2024, 1), M(2028, 12));

    /// <summary>A conforming version set of one monthly or quarterly code: distinct period starts, in random slot order.</summary>
    private static readonly Gen<TaxReturnDefinition[]> ConformingSets =
        Gen.Select(Gen.OneOf(1, 3), Gen.Int[0, 16].HashSet[1, 5], Gen.Bool, (months, offsets, reversed) =>
        {
            var first = M(2025, 1);
            var versions = offsets.Order().Select((o, i) => TestVersionedReturnModule.V1 with
            {
                PeriodMonths = months,
                ValidFrom = first.AddMonths(o * months),
                Format = "v" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray();
            return reversed ? [.. versions.Reverse()] : versions;
        });

    [Fact]
    public void Exactly_one_version_per_period_the_latest_that_has_begun_or_none_before_the_first() =>
        Gen.Select(ConformingSets, Gen.OneOf(Starts)).Sample((set, start) =>
        {
            Assert.Empty(TaxReturnVersions.Problems(set));

            var chosen = TaxReturnVersions.For(set, Testv, start);
            var expected = set.Where(v => v.ValidFrom <= start).MaxBy(v => v.ValidFrom);

            // [INVARIANT] Exactly one version per period.
            Assert.Equal(expected?.Format, chosen?.Format);
            var returns = Assert.Single(TaxReturnVersions.Returns(set));
            Assert.Equal(set.Min(v => v.ValidFrom), returns.FirstPeriod);
            Assert.Equal(set.OrderBy(v => v.ValidFrom).Select(v => v.Format), returns.Versions.Select(v => v.Format));
        }, iter: 500);

    [Fact]
    public void Resolution_for_another_code_or_before_the_first_period_is_none()
    {
        Assert.Null(TaxReturnVersions.For([TestVersionedReturnModule.V1, TestVersionedReturnModule.V2], Testv, M(2025, 12)));
        Assert.Null(TaxReturnVersions.For([TestVersionedReturnModule.V1, TestVersionedReturnModule.V2], "NOPE", M(2026, 7)));
        Assert.Empty(TaxReturnVersions.Returns([]));
        Assert.Empty(TaxReturnVersions.Problems([]));
    }

    private static readonly DateOnly[] Year2026 = Months(M(2026, 1), M(2026, 12));

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 364], Gen.Int[0, 40], Gen.Bool, Gen.OneOf(10.00m, 99.99m, 250.00m), (id, day, back, rate25, price) =>
        {
            var posted = D(2026, 1, 1).AddDays(day);
            var dated = posted.AddDays(-Math.Min(back, day));
            return (Command)new PostSalesInvoice(id, CustomerC, posted, [Services(1m, price, rate25 ? TestVersionedReturnModule.Rate25Category : null)], DocumentDate: dated);
        });

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 8], Gen.Int[0, 364], (id, no, day) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), D(2026, 1, 1).AddDays(day)));

    private static readonly Gen<Command> FilingGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.OneOf(Year2026), (id, amend, period) => amend
            ? (Command)new AmendTaxReturn(id, Testv, period)
            : new FileTaxReturn(id, Testv, period));

    private static readonly Gen<Command> Commands = Gen.Frequency((5, SaleGen), (1, CreditGen), (3, FilingGen));

    private static readonly Gen<Command[]> Amendment = Gen.OneOf(Year2026).Select(period =>
        (Command[])[File(Testv, period), Sale(CustomerC, period.AddDays(24), Services(1m, 100.00m)), Amend(Testv, period)]);

    [Fact]
    public void VH9_replay_rebuilds_every_stream_simulate_equals_commit_and_each_return_is_its_versions_sum_of_lines() =>
        CheckWithFilings(
            () => NewCompanyKernel(VersionModules(), D(2026, 1, 1), TestVersionedReturnModule.Rate25(Id())),
            Commands,
            Amendment,
            Invariants,
            iterations: 25,
            maxLength: 12);

    private static void Invariants(InMemoryKernel kernel)
    {
        var lines = kernel.Log.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)).ToArray();
        decimal Sum(DateOnly start, decimal rate) =>
            lines.Where(l => l.Direction == TaxDirection.Sales && l.Treatment == TaxTreatment.Normal && l.Rate == rate && l.TaxDate >= start && l.TaxDate < start.AddMonths(1)).Sum(l => l.Base);

        var reader = ReaderAt(kernel, D(2027, 1, 5));
        foreach (var start in Year2026)
        {
            var preview = Wait(reader.PeriodAsync(Testv, start, Ct)).Preview.Return;
            var v2 = start >= TestVersionedReturnModule.V2From;

            // [INVARIANT] The return equals the sum of the tax lines per box, per version (slice-3, decision 1).
            if (v2)
            {
                Assert.Equal(["S", "S0", "X"], preview.Boxes.Select(b => b.Code));
                Assert.Equal((Sum(start, 25m), Sum(start, 24m)), (Box(preview, "S"), Box(preview, "S0")));
            }
            else
            {
                Assert.Equal(["S", "X"], preview.Boxes.Select(b => b.Code));
                Assert.Equal(Sum(start, 24m), Box(preview, "S"));
            }

            // [INVARIANT] Every filing of the period was written by its version: its boxes and its file's format.
            foreach (var filing in Period(kernel, Testv, start)?.Filings ?? [])
            {
                Assert.Equal(v2 ? ["S", "S0", "X"] : ["S", "X"], filing.Return.Boxes.Select(b => b.Code));
                Assert.StartsWith(v2 ? "{\"format\":\"testv-2\"" : "{\"format\":\"testv-1\"", filing.File.Content, StringComparison.Ordinal);
            }
        }
    }
}
