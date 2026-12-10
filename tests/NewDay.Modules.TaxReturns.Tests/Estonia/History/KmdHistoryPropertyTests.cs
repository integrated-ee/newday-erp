using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.History;

/// <summary>
/// The invariants of spec docs/specs/vat-returns-history.md that the Estonian versions touch:
/// <list type="bullet">
/// <item>VH27: across May–August 2025 box 4 equals the output VAT booked on 2410 + 2411 with no
/// <c>vat.reconciliation-box-differs</c>; no 24 % amount in May or June; a 22 % sales amount in July or August only
/// from credit memos (simulate equals commit and replay through <see cref="KernelProperties.Check"/>).</item>
/// <item>Box 4 reconciles for every month from January 2024 (2024–2025 dates, shipped rates).</item>
/// <item>No new obligation without opting in: for an existing company (no <c>vat.first-period-set</c>) the period list,
/// the home figure and the close warnings are the same with and without KMD4/KMD5 offered and VD from 2024.</item>
/// </list>
/// </summary>
public sealed class KmdHistoryPropertyTests
{
    private static readonly string[] Categories =
        [EstonianTaxCategories.Standard, EstonianTaxCategories.Accommodation, EstonianTaxCategories.Press, EstonianTaxCategories.Reduced9];

    private static Gen<Command> Documents(DateOnly from, int days, bool late) =>
        Gen.Frequency(
            (5, Gen.Select(Gen.Guid, Gen.Int[0, days - 1], Gen.Int[0, late ? 45 : 0], Gen.OneOf(Categories), Gen.OneOf(10.00m, 99.99m, 333.33m, 1000.00m), (id, day, back, category, price) =>
            {
                var posted = from.AddDays(day);
                return (Command)new PostSalesInvoice(id, CustomerC, posted, [Services(1m, price, category, "Line")], DocumentDate: posted.AddDays(-Math.Min(back, day)));
            })),
            (1, Gen.Select(Gen.Guid, Gen.Int[1, 10], Gen.Int[0, days - 1], (id, no, day) =>
                (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), from.AddDays(day)))),
            (2, Gen.Select(Gen.Guid, Gen.Int[0, days - 1], Gen.Int[0, late ? 45 : 0], Gen.OneOf(50.00m, 400.00m), (id, day, back, price) =>
            {
                var posted = from.AddDays(day);
                return (Command)Purchase(VendorV, "P-" + id.ToString("N")[..8], posted.AddDays(-Math.Min(back, day)), posted, Bought(1m, price));
            })));

    private static void BoxFourReconciles(InMemoryKernel kernel, IEnumerable<DateOnly> months)
    {
        var reader = ReaderAt(kernel, D(2026, 1, 10));
        foreach (var start in months)
        {
            var preview = Wait(reader.PeriodAsync(Kmd, start, Ct)).Preview;
            var output = preview.Reconciliation.Single(c => c.Code == "output-vat");

            // [INVARIANT] Box 4 equals the output VAT booked on 2410 + 2411 within the allowance (decision 3: every version's box 4 formula).
            Assert.True(output.Reconciles, FormattableString.Invariant($"{start:yyyy-MM}: box 4 {output.Declared} vs booked {output.Booked}."));

            // Within the reconciliation allowance (spec M2 fix): box 4 may differ from booked by rounding per line.
            var box4 = Box(preview.Return, "4");
            Assert.True(Math.Abs(box4 - output.Booked) <= output.Allowance, FormattableString.Invariant($"{start:yyyy-MM}: box 4 {box4} vs booked {output.Booked}, allowance {output.Allowance}."));
            Assert.DoesNotContain(preview.Warnings, w => w.Code == TaxReturnErrors.ReconciliationBoxDiffers);
        }
    }

    [Fact]
    public void VH27_box_4_reconciles_across_the_rate_change_and_each_month_has_only_its_rates() =>
        KernelProperties.Check(
            () => DemoKernel(),
            Documents(D(2025, 5, 1), 123, late: true),
            kernel =>
            {
                BoxFourReconciles(kernel, Months(M(2025, 5), M(2025, 8)));
                var lines = kernel.Log.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)).ToArray();

                // [INVARIANT] No 24 % amount in May or June 2025.
                Assert.DoesNotContain(lines, l => l.Rate == 24m && l.TaxDate >= M(2025, 5) && l.TaxDate < M(2025, 7));

                // [INVARIANT] A 22 % sales amount in July or August comes only from credit memos of earlier invoices.
                Assert.All(
                    lines.Where(l => l.Direction == TaxDirection.Sales && l.Rate == 22m && l.TaxDate >= M(2025, 7) && l.TaxDate < M(2025, 9)),
                    l => Assert.Equal(TaxDocumentKinds.SalesCreditMemo, l.DocumentKind));
            },
            iterations: 15,
            maxLength: 12);

    [Fact]
    public void Box_4_reconciles_for_every_month_from_January_2024() =>
        Documents(D(2024, 1, 1), 731, late: false).List[1, 14].Sample(
            commands =>
            {
                var kernel = DemoKernel();
                foreach (var command in commands)
                {
                    Try(kernel, command);
                }

                var touched = kernel.Log.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)).Select(l => new DateOnly(l.TaxDate.Year, l.TaxDate.Month, 1)).Distinct().Order();
                BoxFourReconciles(kernel, touched);
            },
            iter: 12);

    /// <summary>The catalog as before #495: KMD6 only and VD from July 2025.</summary>
    private sealed class BeforeHistoryModule : IModule
    {
        public string Name => "test-before-history";

        public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, new Filter());

        private sealed class Filter : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
        {
            public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            [
                .. previous
                    .Where(d => d.Code != KmdReturn.Code || d.ValidFrom >= new DateOnly(2025, 7, 1))
                    .Select(d => d.Code == VdReturn.Code ? d with { ValidFrom = new DateOnly(2025, 7, 1) } : d),
            ];
        }
    }

    private static readonly DateOnly[] CloseMonths = [M(2024, 3), M(2024, 12), M(2025, 6), M(2025, 7), M(2026, 11)];

    private static string Observed(InMemoryKernel kernel)
    {
        var reader = ReaderAt(kernel, Dec4);
        var home = Wait(reader.PeriodToFileAsync(Dec4, Ct));
        var closes = CloseMonths.Select(m =>
        {
            var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), m)));
            return NotFiled(result.Events.Select(e => e.Event).OfType<PeriodClosed>().SingleOrDefault()?.Warnings ?? []);
        });
        return Json(new { Rows = Periods(kernel, Dec4).Select(RowJson).ToArray(), Home = home is null ? null : RowJson(home), Closes = closes.ToArray() });
    }

    private static readonly Gen<Command> OldDocuments =
        Gen.Frequency(
            (4, Gen.Select(Gen.Guid, Gen.Int[0, 1064], Gen.Bool, (id, day, eu) =>
                (Command)new PostSalesInvoice(id, eu ? CustomerN : CustomerC, D(2024, 1, 1).AddDays(day), [Services(1m, 100.00m)]))),
            (1, Gen.Select(Gen.Guid, Gen.Int[0, 1064], (id, day) =>
                (Command)Purchase(VendorV, "P-" + id.ToString("N")[..8], D(2024, 1, 1).AddDays(day), D(2024, 1, 1).AddDays(day), Bought(1m, 100.00m)))),
            (1, Gen.Select(Gen.Guid, Gen.OneOf(Months(M(2025, 7), M(2026, 10))), Gen.Bool, (id, month, vd) =>
                (Command)new FileTaxReturn(id, vd ? Vd : Kmd, month))));

    [Fact]
    public void No_new_obligation_without_opting_in() =>
        OldDocuments.List[0, 15].Sample(
            commands =>
            {
                var withHistory = OldKernel();
                var without = OldKernel([.. TaxReturnTestData.Modules(), new BeforeHistoryModule()]);
                foreach (var command in commands)
                {
                    var a = Try(withHistory, command);
                    var b = Try(without, command);

                    // [INVARIANT] The same commands commit or are refused alike.
                    Assert.Equal(a.Committed, b.Committed);
                }

                Assert.Equal(Observed(without), Observed(withHistory));
            },
            iter: 10);
}
