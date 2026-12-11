using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md §4 "Purchase sourcing (P1)", MRP30–MRP36: which sourcing version applies, the choice by cost,
/// lead time and vendor name, late purchases, missing rates, no sourcing and joining a purchase.
/// </summary>
public sealed class SourcingTests
{
    private const string BritName = "Brit Ltd";

    /// <summary>MRP30's given: G-PLAN (with <paramref name="options"/>) and SO-3 COIL-1000 80 requested on <paramref name="need"/>.</summary>
    private static (InMemoryKernel Kernel, GPlanDocs Docs, string So3) Mrp30(DateOnly? need = null, GPlanOptions? options = null, params Command[] more)
    {
        var (k, d) = GPlan(options, more);
        var so3 = ReleasedSale(k, Coil1000, 80m, need ?? Jan(10));
        return (k, d, so3);
    }

    [Fact]
    public async Task MRP30_both_sourcings_are_on_time_and_the_cheaper_in_base_currency_wins()
    {
        // [SCENARIO] MRP30: V1 orders 3 Jan at 16.500000; V2 orders 20 Dec at round6(16.20 × 0.9259259259) = 15.000000.
        var (k, d, so3) = Mrp30();

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
            $"{Coil1000} sales-line {so3}/1 2027-01-10 80: stock K-22 24, stock K-23 7, incoming {d.Po2}/1 2026-12-16 30, proposed P-1 19 => proposed",
            RowText(plan.Row(Coil1000, $"{so3}/1")));
        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=11 order 2026-12-20 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal(V2.ToString("D"), Opt(p1, "vendorId"));
        Assert.Equal("USD", Opt(p1, "currency"));
        Assert.Equal(16.200000m, Num(p1, "unitPrice"));
        Assert.False(Bool(p1, "late"));
    }

    [Fact]
    public async Task MRP31_a_version_is_usable_only_when_its_order_date_is_before_the_next_versions_start()
    {
        // [SCENARIO] MRP31, need 10 Jan: V1 version 1 orders 3 Jan, not before version 2's 1 Jan, so only version 2 (14.90)
        // applies; 14.90 < 15.00, so V1 wins.
        var (k, _, so3) = Mrp30(more: Sourcing(Coil1000, V1, 14.90m, "EUR", 7, 30m, 30m, from: Jan(1)));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 14.9 EUR q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP31_a_cheaper_version_that_would_arrive_late_loses_to_an_on_time_candidate()
    {
        // [SCENARIO] MRP31, need 5 Jan: V1 v1 orders 29 Dec (usable, 16.50, on time); V1 v2 orders 1 Jan, arrives 8 Jan (late);
        // V2 orders 15 Dec, arrives 5 Jan (on time, 15.000000) and wins.
        var (k, _, so3) = Mrp30(Jan(5), more: Sourcing(Coil1000, V1, 14.90m, "EUR", 7, 30m, 30m, from: Jan(1)));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=11 order 2026-12-15 due 2027-01-05 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP32_equal_cost_goes_to_the_shorter_lead_time()
    {
        // [SCENARIO] MRP32: both 15.00 EUR; V1 (7 days) beats V2 (21 days).
        var (k, _, so3) = Mrp30(
            options: new GPlanOptions { Sourcing = false },
            more: [Sourcing(Coil1000, V1, 15.00m, "EUR", 7, 30m, 30m), Sourcing(Coil1000, V2, 15.00m, "EUR", 21, 30m, 30m)]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 15 EUR q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP32_equal_cost_and_lead_time_goes_to_the_vendor_name_upper_case_ordinal()
    {
        // [SCENARIO] MRP32: equal lead times too: "SUPPLIER INC" < "TARNIJA OÜ", so V2.
        var (k, _, so3) = Mrp30(
            options: new GPlanOptions { Sourcing = false },
            more: [Sourcing(Coil1000, V1, 15.00m, "EUR", 7, 30m, 30m), Sourcing(Coil1000, V2, 15.00m, "EUR", 7, 30m, 30m)]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 15 EUR q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP32_edge_equal_names_go_to_the_lower_vendor_id()
    {
        // MRP32's last tie-break (vendor id): a vendor named "supplier inc" (the same in upper case as V2) with a lower id wins.
        var low = new Guid("00000000-0000-4000-8000-000000000001");
        var (k, _, so3) = Mrp30(
            options: new GPlanOptions { Sourcing = false },
            more:
            [
                new CreateVendor(Id(), low, "supplier inc", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
                Sourcing(Coil1000, V2, 15.00m, "EUR", 7, 30m, 30m),
                Sourcing(Coil1000, low, 15.00m, "EUR", 7, 30m, 30m),
            ]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(low.ToString("D"), Opt(plan.Proposal("P-1"), "vendorId"));
        Assert.Equal([$"P-1 purchase {Coil1000} supplier inc 15 EUR q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP33_when_no_sourcing_is_on_time_the_earliest_arrival_wins_and_is_late()
    {
        // [SCENARIO] MRP33: PO-2 cancelled; need 12 Dec. V1 arrives 14 Dec, V2 28 Dec: V1, ordered on asOf, late, 49 → 60.
        var (k, d) = GPlan();
        Run(k, new NewDay.Modules.Orders.CancelPurchaseOrder(Id(), d.Po2));
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(12));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
            $"{Coil1000} sales-line {so3}/1 2026-12-12 80: stock K-22 24, stock K-23 7, proposed P-1 49 late => late",
            RowText(plan.Row(Coil1000, $"{so3}/1")));
        Assert.Equal([$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=11 order 2026-12-07 due 2026-12-14 late for [{so3}/1 49]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP34_a_sourcing_whose_rate_lookup_fails_is_skipped_with_one_rate_missing_warning()
    {
        // [SCENARIO] MRP34: V4 "Brit Ltd" at 10.00 GBP (no GBP rate) would be cheapest but is skipped.
        var (k, d, so3) = Mrp30(more:
        [
            new CreateVendor(Id(), Brit, BritName, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            Sourcing(Coil1000, Brit, 10.00m, Gbp, 7, 0m, 0m),
        ]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=11 order 2026-12-20 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        var rateMissing = Assert.Single(plan.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal));
        Assert.Equal($"planning.rate-missing itemNo {{currency=GBP, date=2027-01-03, error=currency.no-rate, item={Coil1000}}}", rateMissing);

        // Adding a GBP rate changes the basis (the rate rows read are part of it), and V4 now wins: 10.00 × 1.15 = 11.50.
        var before = plan.Basis;
        Run(k, new SetExchangeRate(Id(), Gbp, Dec(1), 1.15m));
        plan = await PlanAsync(k, Coil1000);
        Assert.NotEqual(before, plan.Basis);
        Assert.Equal([$"P-1 purchase {Coil1000} {BritName} 10 GBP q=19 excess=0 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        Assert.DoesNotContain(plan.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal));
    }

    [Fact]
    public async Task MRP34_edge_one_warning_per_currency_and_date_however_many_candidates_hit_it()
    {
        // MRP34: "one such warning per (currency, date)". SO-4 also needs COIL-1000 on 10 Jan: V4's lookup on 3 Jan fails
        // again for it, and still one warning is given.
        var (k, _, _) = Mrp30(more:
        [
            new CreateVendor(Id(), Brit, BritName, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            Sourcing(Coil1000, Brit, 10.00m, Gbp, 7, 0m, 0m),
        ]);
        ReleasedSale(k, Coil1000, 30m, Jan(10));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Single(plan.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal));
    }

    /// <summary>
    /// A fictional rate source "XRATE" that publishes Monday to Friday (its calendar as data, as a localization ships it;
    /// the core tests name no real source). Stands in for the calendar of currencies X43.
    /// </summary>
    private sealed class XrateCalendarModule : IModule
    {
        public string Name => "planningtest.xrate-calendar";

        public void Register(IModuleBuilder builder) => builder.Provide(ExchangeRateCalendars.Slot, new Calendar());

        private sealed class Calendar : IChainedProvider<RateCalendarRequest, RateCalendar?>
        {
            public RateCalendar? Provide(RateCalendarRequest request, RateCalendar? previous, IReadContext reads) =>
                request.Source == "XRATE"
                    ? new RateCalendar([DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], [])
                    : previous;
        }
    }

    [Fact]
    public async Task MRP34_a_missed_publication_skips_the_sourcing_with_rate_missing_error_rate_outdated()
    {
        // [SCENARIO] MRP34, the coordinator's ruling on #492 question 3: GBP is imported from XRATE (publishing Monday to
        // Friday) for Tuesday 1 Dec only. On V4's order date, Sunday 3 Jan, the last row is 1 Dec and every publishing day
        // after it has no rate, so the lookup fails currency.rate-outdated: V4 is skipped and P-1 is V2 as in MRP30.
        var (k, _, so3) = Mrp30(
            options: new GPlanOptions { ExtraModules = [new XrateCalendarModule()] },
            more:
            [
                new ImportExchangeRates(Id(), "XRATE", Dec(1), "EUR", [new ImportedRate(Gbp, 0.870000m)], RateQuotation.UnitsPerBase),
                new CreateVendor(Id(), Brit, BritName, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
                Sourcing(Coil1000, Brit, 10.00m, Gbp, 7, 0m, 0m),
            ]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=11 order 2026-12-20 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        var rateMissing = Assert.Single(plan.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal));
        Assert.Equal($"planning.rate-missing itemNo {{currency=GBP, date=2027-01-03, error={FinanceErrors.CurrencyRateOutdated}, item={Coil1000}}}", rateMissing);

        // The missed publications imported (every publishing day up to Friday 1 Jan): the rate is current and V4 wins at
        // 10.00 ÷ 0.87 = 11.494253 < 15.000000, with no warning.
        var day = Dec(2);
        while (day <= Jan(1))
        {
            if (day.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                Run(k, new ImportExchangeRates(Id(), "XRATE", day, "EUR", [new ImportedRate(Gbp, 0.870000m)], RateQuotation.UnitsPerBase));
            }

            day = day.AddDays(1);
        }

        var current = await PlanAsync(k, Coil1000);
        Assert.Equal([$"P-1 purchase {Coil1000} {BritName} 10 GBP q=19 excess=0 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], current.AllProposals);
        Assert.DoesNotContain(current.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal));
        Assert.NotEqual(plan.Basis, current.Basis);
    }

    [Fact]
    public async Task MRP35_with_every_sourcing_blocked_the_proposal_has_no_vendor_and_uses_the_item_parameters()
    {
        // [SCENARIO] MRP35: quantity 19 (no minimum or multiple on the item), order 3 Jan (the item's lead time 7).
        var (k, _, so3) = Mrp30(
            options: new GPlanOptions { Sourcing = false },
            more:
            [
                Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, blocked: true),
                Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, blocked: true),
            ]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=19 excess=0 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        Assert.Null(Opt(plan.Proposal("P-1"), "vendorId"));
        Assert.Contains($"planning.no-sourcing {{item={Coil1000}}}", plan.WarningsByCode());
    }

    [Fact]
    public async Task MRP35_edge_a_blocked_later_version_blocks_the_sourcing_from_its_start()
    {
        // MRP35 through versions: G-SOURCING's versions from 1 Dec are followed by blocked versions from 2 Dec. Every order
        // date is on or after 7 Dec, so the 1 Dec versions are not usable and the blocked ones apply.
        var (k, _, so3) = Mrp30(more:
        [
            Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, from: Dec(2), blocked: true),
            Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, from: Dec(2), blocked: true),
        ]);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=19 excess=0 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP36_a_later_need_takes_the_excess_then_joins_the_purchase_within_the_window()
    {
        // [SCENARIO] MRP36: SO-4 20 on 12 Jan takes P-1's 11, and its other 9 join P-1 (10 Jan ≥ 12 − 3): 39 → 60, excess 21.
        var (k, _, so3) = Mrp30(more: GPlanParameter(Coil1000, p => p with { BatchWindowDays = 3 }));
        var so4 = ReleasedSale(k, Coil1000, 20m, Jan(12));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal($"{Coil1000} sales-line {so4}/1 2027-01-12 20: proposed P-1 20 => proposed", RowText(plan.Row(Coil1000, $"{so4}/1")));
        Assert.Equal([$"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=60 excess=21 order 2026-12-20 due 2027-01-10 for [{so3}/1 19, {so4}/1 20]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP36_edge_without_the_window_the_rest_gets_a_second_purchase()
    {
        // MRP36 with batchWindowDays 0: 10 Jan < 12 Jan, so SO-4's other 9 make P-2 (V2: order 22 Dec, 30, excess 21).
        var (k, _, so3) = Mrp30();
        var so4 = ReleasedSale(k, Coil1000, 20m, Jan(12));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(
        [
            $"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=0 order 2026-12-20 due 2027-01-10 for [{so3}/1 19, {so4}/1 11]",
            $"P-2 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=21 order 2026-12-22 due 2027-01-12 for [{so4}/1 9]",
        ],
            plan.AllProposals);
    }

    [Fact]
    public async Task Missing_company_record_with_sourcings_warns_rate_missing_instead_of_using_rate_one()
    {
        // #546 item 1: when sourcings exist in scope but no company record is present, ExchangeRates.Lookup refuses
        // company.not-found and the planner emits planning.rate-missing rather than taking the 'no sourcing' shortcut.
        var (k, _, so3) = Mrp30();
        var plan = await PlanAsync(k, Coil1000, store: new HideCompanyStore(k));

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=19 excess=0 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        Assert.Contains(plan.Warnings, w => w.StartsWith(PlanningErrors.RateMissing, StringComparison.Ordinal) && w.Contains(FinanceErrors.CompanyNotFound, StringComparison.Ordinal));
    }

    private sealed class HideCompanyStore(IStateStore inner) : IStateStore
    {
        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            stream.Category == FinanceStreams.CompanyCategory
                ? Task.FromResult<StateRow?>(null)
                : inner.GetStateAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            inner.ListIndexAsync(tenant, read, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            inner.LastNumberAsync(tenant, company, series, cancellationToken);
    }
}
