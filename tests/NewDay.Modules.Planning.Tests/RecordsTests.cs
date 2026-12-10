using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md section 1, "Planning records (P1)": <c>planning.set-item-parameters</c> and <c>planning.set-sourcing</c>
/// are master data with a version history (design rule 4), write no event and no entry, are simulated exactly as executed,
/// and refuse out-of-range values with typed errors; their lists read O(page) (MRP1–MRP4).
/// </summary>
public sealed class RecordsTests
{
    private static StreamId BlankAtPlant => PlanningStreams.Item(Company, Blank, Plant);

    private static StreamId Coil1000FromV1 => PlanningStreams.Sourcing(Company, Coil1000, V1);

    private static SetItemPlanningParameters BlankParameters(decimal safetyStock = 0m) =>
        Params(Blank, PlanningReplenishment.Production, lead: 1, window: 3, safetyStock: safetyStock);

    [Fact]
    public void MRP1_the_record_is_versioned_and_the_first_version_is_kept()
    {
        // [SCENARIO] MRP1
        var k = BaseKernel();
        var journal = k.Journal.Count;
        var log = k.Log.Count;

        var first = RunSimulated(k, BlankParameters());
        var second = RunSimulated(k, BlankParameters(safetyStock: 2m));

        Assert.Equal($"{Company.Value:D}:BLANK:PLANT", BlankAtPlant.Key);
        Assert.Empty(first.Events);
        Assert.Empty(second.Events);
        Assert.Empty(first.JournalEntries);
        Assert.Equal(journal, k.Journal.Count);
        Assert.Equal(log, k.Log.Count);

        Assert.Equal(2L, k.Load(BlankAtPlant).Version);
        var current = WireJson(k.Load(BlankAtPlant).State!);
        Assert.Equal((2m, 1m, 3m, "production"), (Num(current, "safetyStock"), Num(current, "leadTimeDays"), Num(current, "batchWindowDays"), Txt(current, "replenishment")));
        var kept = WireJson(k.LoadVersion(BlankAtPlant, 1).State!);
        Assert.Equal((0m, 1m, 3m), (Num(kept, "safetyStock"), Num(kept, "leadTimeDays"), Num(kept, "batchWindowDays")));
    }

    [Fact]
    public void MRP1_a_retry_of_the_same_command_is_the_kernels_duplicate_and_writes_no_version()
    {
        var k = BaseKernel();
        var command = BlankParameters();
        Run(k, command);
        var retry = k.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(retry.Succeeded, Json(retry.Errors));
        Assert.Equal(1L, k.Load(BlankAtPlant).Version);
    }

    public static TheoryData<string, string, string?, string?> OutOfRange() => new()
    {
        // field, the case, args min, args max
        { "leadTimeDays", "lead 366", "0", "365" },
        { "leadTimeDays", "lead -1", "0", "365" },
        { "safetyStock", "safety -1", "0", null },
        { "batchWindowDays", "window 91", "0", "90" },
        { "minimumQuantity", "minimum -1", "0", null },
        { "orderMultiple", "multiple -0.5", "0", null },
        { "safetyStock", "safety with 7 decimals", null, null },
    };

    private static SetItemPlanningParameters Case(string name) => name switch
    {
        "lead 366" => BlankParameters() with { LeadTimeDays = 366 },
        "lead -1" => BlankParameters() with { LeadTimeDays = -1 },
        "safety -1" => BlankParameters() with { SafetyStock = -1m },
        "window 91" => BlankParameters() with { BatchWindowDays = 91 },
        "minimum -1" => BlankParameters() with { MinimumQuantity = -1m },
        "multiple -0.5" => BlankParameters() with { OrderMultiple = -0.5m },
        "safety with 7 decimals" => BlankParameters() with { SafetyStock = 1.0000001m },
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void MRP2_an_out_of_range_value_is_refused_parameter_invalid_on_the_field_with_min_and_max(string field, string name, string? min, string? max)
    {
        // [SCENARIO] MRP2: leadTimeDays 366 (min 0, max 365); safetyStock −1 (min 0); batchWindowDays 91 (max 90). The
        // other rows of the parameters table ("≥ 0, 6 decimals") hold the same way.
        var k = BaseKernel();

        var refused = Refuse(k, Case(name));

        var error = Error(refused, PlanningErrors.ParameterInvalid, field);
        if (min is not null)
        {
            Assert.Equal(min, Arg(error, "min"));
        }

        if (max is not null)
        {
            Assert.Equal(max, Arg(error, "max"));
        }

        Assert.Equal("planning.set-item-parameters", error.Suggestion?.Command);
        Assert.Null(k.State<ItemPlanningParametersState>(BlankAtPlant));
    }

    [Theory]
    [InlineData("nominalLength")]
    [InlineData("nominalWidth")]
    [InlineData("remnantLength")]
    public void MRP2_nominal_dimensions_on_an_item_that_is_not_a_length_item_are_refused_on_the_field(string field)
    {
        // [SCENARIO] MRP2: nominalLength 30 on DOOR → planning.nominal-needs-length-item (nominalLength); its next step is item.update.
        var k = BaseKernel();
        var command = Params(Door, PlanningReplenishment.Production, lead: 2) with
        {
            NominalLength = field == "nominalLength" ? 30m : null,
            NominalWidth = field == "nominalWidth" ? 1000m : null,
            RemnantLength = field == "remnantLength" ? 10m : null,
        };

        var error = Error(Refuse(k, command), PlanningErrors.NominalNeedsLengthItem, field);

        Assert.Equal("item.update", error.Suggestion?.Command);
    }

    [Fact]
    public void MRP2_nominal_dimensions_on_a_coil_are_accepted()
    {
        var k = BaseKernel();
        RunSimulated(k, Params(Coil1000, PlanningReplenishment.Purchase, lead: 7, nominalLength: 30m, nominalWidth: 1000m, remnantLength: 10m));

        var state = WireJson(k.Load(PlanningStreams.Item(Company, Coil1000, Plant)).State!);
        Assert.Equal((30m, 1000m, 10m), (Num(state, "nominalLength"), Num(state, "nominalWidth"), Num(state, "remnantLength")));
    }

    [Fact]
    public void MRP2_an_unknown_location_and_a_blocked_or_unknown_item_are_refused()
    {
        // [SCENARIO] MRP2: unknown location X → location.not-found (locationCode); a blocked item → item.blocked (itemNo).
        var k = BaseKernel(new CreateItem(Id(), "OLD", "Old item", "PCS", Goods, Blocked: true));

        Error(Refuse(k, BlankParameters() with { LocationCode = "X" }), "location.not-found", "locationCode");
        Error(Refuse(k, Params("OLD", PlanningReplenishment.Purchase)), "item.blocked", "itemNo");
        Error(Refuse(k, Params("NOPE", PlanningReplenishment.Purchase)), "item.not-found", "itemNo");
    }

    [Fact]
    public void MRP3_sourcing_versions_append_and_an_earlier_or_equal_start_is_refused_with_the_last_valid_from()
    {
        // [SCENARIO] MRP3
        var k = BaseKernel(
            new CreateVendor(Id(), Brit, "Blocked Supplier", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new UpdateVendor(Id(), Brit, Blocked: true));

        RunSimulated(k, Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m));
        RunSimulated(k, Sourcing(Coil1000, V1, 14.90m, "EUR", 7, 30m, 30m, from: Jan(1)));

        var past = Error(Refuse(k, Sourcing(Coil1000, V1, 15.00m, "EUR", 7, 30m, 30m, from: Dec(15))), PlanningErrors.SourcingVersionPast, "validFrom");
        Assert.Equal("2027-01-01", Arg(past, "lastValidFrom"));
        Assert.Equal("planning.set-sourcing", past.Suggestion?.Command);
        Error(Refuse(k, Sourcing(Coil1000, V1, 15.00m, "EUR", 7, 30m, 30m, from: Jan(1))), PlanningErrors.SourcingVersionPast, "validFrom");

        Error(Refuse(k, Sourcing(Coil1000, Brit, 10.00m, "EUR", 7, 0m, 0m)), "vendor.blocked", "vendorId");
        Error(Refuse(k, Sourcing(Coil1000, Guid.NewGuid(), 10.00m, "EUR", 7, 0m, 0m)), "vendor.not-found", "vendorId");
        Error(Refuse(k, Sourcing(Coil1000, V2, 10.00m, "XYZ", 7, 0m, 0m)), "currency.not-found", "currency");
        var zero = Error(Refuse(k, Sourcing(Coil1000, V2, 0m, Usd, 7, 0m, 0m)), PlanningErrors.ParameterInvalid, "unitPrice");
        Assert.Equal("0.000001", Arg(zero, "min"));
        Error(Refuse(k, Sourcing(Coil1000, V2, 16.20m, Usd, 366, 0m, 0m)), PlanningErrors.ParameterInvalid, "leadTimeDays");
        Error(Refuse(k, Sourcing(Coil1000, V2, 16.20m, Usd, 21, -1m, 0m)), PlanningErrors.ParameterInvalid, "minimumQuantity");

        Assert.Equal(2L, k.Load(Coil1000FromV1).Version);
        var state = WireJson(k.Load(Coil1000FromV1).State!);
        Assert.Equal(
            ["2026-12-01 16.5 EUR 7", "2027-01-01 14.9 EUR 7"],
            Arr(state, "versions").Select(v => $"{Txt(v, "validFrom")} {N(Num(v, "unitPrice"))} {Txt(v, "currency")} {N(Num(v, "leadTimeDays"))}").ToArray());
        Assert.Equal($"{Company.Value:D}:COIL-1000:{V1:D}", Coil1000FromV1.Key);
        Assert.Null(k.State<SourcingState>(PlanningStreams.Sourcing(Company, Coil1000, Brit)));
    }

    [Fact]
    public async Task MRP4_the_lists_show_the_current_parameters_and_every_sourcing_version_with_the_vendor_name_O_page()
    {
        // [SCENARIO] MRP4
        var k = BaseKernel(
            BlankParameters(),
            BlankParameters(safetyStock: 2m),
            Params(Door, PlanningReplenishment.Production, lead: 2),
            Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m),
            Sourcing(Coil1000, V1, 14.90m, "EUR", 7, 30m, 30m, from: Jan(1)),
            Sourcing(Coil2000, V1, 33.00m, "EUR", 14, 60m, 60m));

        var parameters = await All<object>(k, PlanningReadNames.ItemParameterList, Filter(("itemNo", Blank)));
        var blank = WireJson(Assert.Single(parameters));
        Assert.Equal((Blank, Plant, 2m, 1m, 3m), (Txt(blank, "itemNo"), Txt(blank, "locationCode"), Num(blank, "safetyStock"), Num(blank, "leadTimeDays"), Num(blank, "batchWindowDays")));

        var sourcing = (await All<object>(k, PlanningReadNames.SourcingList, Filter(("itemNo", Coil1000)))).Select(WireJson).ToArray();
        Assert.Equal(
            ["COIL-1000 Tarnija OÜ 2026-12-01 16.5 EUR 7", "COIL-1000 Tarnija OÜ 2027-01-01 14.9 EUR 7"],
            sourcing.Select(r => $"{Txt(r, "itemNo")} {Txt(r, "vendorName")} {Txt(r, "validFrom")} {N(Num(r, "unitPrice"))} {Txt(r, "currency")} {N(Num(r, "leadTimeDays"))}").Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task MRP4_the_lists_read_O_page_whatever_else_the_company_holds()
    {
        // The lists are list indexes: a page of 1 reads at most PagedReadProbe.Bound(1) states with 60 other records.
        var more = Enumerable.Range(1, 30).SelectMany(i => new Command[]
        {
            Item($"PL-{i:00}", "Planned " + i, "PCS", Goods, CostingMethod.Fifo),
            Params($"PL-{i:00}", PlanningReplenishment.Purchase, lead: i),
            Sourcing($"PL-{i:00}", V1, 1m + i, "EUR", 3, 0m, 0m),
        }).ToArray();
        var k = BaseKernel(more);

        Assert.Equal(30, (await All<object>(k, PlanningReadNames.ItemParameterList, limit: 1)).Count);
        Assert.Equal(30, (await All<object>(k, PlanningReadNames.SourcingList, limit: 1)).Count);
        Assert.Single(await All<object>(k, PlanningReadNames.SourcingList, Filter(("itemNo", "PL-07")), limit: 1));
    }
}
