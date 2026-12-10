using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md "Planning records" (P2) and MRP50: <c>planning.set-cut-pattern</c> is master data with a version
/// history (design rule 4), simulated exactly as executed; it checks the BOM alternative's latest certified, not closed
/// version (one length input with width, the pieces are its outputs, the planned item is a piece) and reads no date. The
/// used width u = Σ width × count and the piece length ℓ = the input's quantity per batch.
/// </summary>
public sealed class CutPatternRecordTests
{
    private static string State(InMemoryKernel k, string item, string alternative)
    {
        var state = WireJson(k.Load(PatternStream(item, alternative)).State!);
        var pieces = string.Join(", ", Arr(state, "pieces").Select(p => $"{Txt(p, "itemNo")} {N(Num(p, "width"))}×{N(Num(p, "count"))}"));
        return $"{Txt(state, "itemNo")} {Txt(state, "alternative")} [{pieces}] u={N(Num(state, "usedWidth"))} ℓ={N(Num(state, "pieceLength"))}{(Bool(state, "blocked") ? " blocked" : "")}";
    }

    [Fact]
    public void MRP50_the_three_patterns_of_G_PATTERNS_are_records_with_their_used_widths_and_piece_length()
    {
        // [SCENARIO] MRP50: three records; used widths 2000, 1000 and 1250; ℓ is 3. Each is simulated first and the
        // simulation equals the execution (RunSimulated); a record writes no journal entry.
        var k = BaseKernel();
        var journal = k.Journal.Count;

        foreach (var command in GPatterns())
        {
            var result = RunSimulated(k, command);
            Assert.Empty(result.JournalEntries);
        }

        Assert.Equal(journal, k.Journal.Count);
        Assert.Equal($"{Company.Value:D}:BLANK:A", PatternStream(Blank, "A").Key);
        Assert.Equal("planning-cut-pattern", PatternStream(Blank, "A").Category);
        Assert.Equal("BLANK A [BLANK 1000×2] u=2000 ℓ=3", State(k, Blank, "A"));
        Assert.Equal("BLANK B [BLANK 1000×1] u=1000 ℓ=3", State(k, Blank, "B"));
        Assert.Equal("BLANK C [BLANK 1000×1, STRIP 250×1] u=1250 ℓ=3", State(k, Blank, "C"));
        Assert.Equal(1L, k.Load(PatternStream(Blank, "C")).Version);
    }

    [Fact]
    public void MRP50_a_pattern_on_a_standard_BOM_is_refused_pattern_input_invalid_reason_kind()
    {
        // [SCENARIO] MRP50: DOOR alternative 1 (a standard BOM) → planning.pattern-input-invalid (field alternative, args
        // reason kind); the next step is bom.save-version. A refusal writes nothing (Refuse checks the footprint).
        var k = BaseKernel();

        var error = Error(Refuse(k, Pattern(Door, "1", (Door, 1000m, 1))), PatternInputInvalid, "alternative");

        Assert.Equal("kind", Arg(error, "reason"));
        Assert.Equal("bom.save-version", error.Suggestion?.Command);
        Assert.Null(k.Load(PatternStream(Door, "1")).State);
    }

    [Fact]
    public void MRP50_leaving_out_STRIP_is_allowed_and_is_a_new_version_with_used_width_1000()
    {
        // [SCENARIO] MRP50: BLANK C with only BLANK: the used width is 1000 and STRIP counts as width scrap. The first
        // version is kept (design rule 4).
        var k = BaseKernel(GPatterns());

        RunSimulated(k, Pattern(Blank, "C", (Blank, 1000m, 1)));

        Assert.Equal(2L, k.Load(PatternStream(Blank, "C")).Version);
        Assert.Equal("BLANK C [BLANK 1000×1] u=1000 ℓ=3", State(k, Blank, "C"));
        var kept = WireJson(k.LoadVersion(PatternStream(Blank, "C"), 1).State!);
        Assert.Equal(1250m, Num(kept, "usedWidth"));
    }

    [Fact]
    public void MRP50_a_piece_that_is_not_an_output_of_the_version_is_refused_on_its_item()
    {
        // [SCENARIO] MRP50: BLANK C with SCREW as a piece → planning.pattern-output-unknown (pieces[1].itemNo).
        var k = BaseKernel(GPatterns());

        var error = Error(Refuse(k, Pattern(Blank, "C", (Blank, 1000m, 1), (Sw, 100m, 1))), PatternOutputUnknown, "pieces[1].itemNo");

        Assert.Equal("bom.save-version", error.Suggestion?.Command);
        Assert.Equal("BLANK C [BLANK 1000×1, STRIP 250×1] u=1250 ℓ=3", State(k, Blank, "C"));
    }

    [Fact]
    public void MRP50_a_pattern_without_the_planned_item_among_its_pieces_is_refused_on_itemNo()
    {
        // Planning records: "the planned item is one of the pieces (planning.pattern-output-unknown, itemNo)". STRIP is an
        // output of C, so the piece itself is valid; BLANK is missing.
        var k = BaseKernel();

        Error(Refuse(k, Pattern(Blank, "C", (Strip, 250m, 1))), PatternOutputUnknown, "itemNo");
        Error(Refuse(k, Pattern(Blank, "C")), PatternOutputUnknown, "itemNo");
    }

    public static TheoryData<string, string> BadPieces() => new()
    {
        { "width 0", "pieces[0].width" },
        { "width -1000", "pieces[0].width" },
        { "width 4 decimals", "pieces[0].width" },
        { "count 0", "pieces[0].count" },
        { "second count 0", "pieces[1].count" },
    };

    [Theory]
    [MemberData(nameof(BadPieces))]
    public void MRP50_a_width_that_is_not_positive_with_3_decimals_or_a_count_below_1_is_parameter_invalid(string name, string field)
    {
        // [SCENARIO] MRP50: BLANK with width 0 → planning.parameter-invalid (pieces[0].width). "width in mm with 3 decimals
        // and > 0, and count, a whole number ≥ 1" hold the same way.
        var k = BaseKernel();
        SetCutPattern command = name switch
        {
            "width 0" => Pattern(Blank, "A", (Blank, 0m, 2)),
            "width -1000" => Pattern(Blank, "A", (Blank, -1000m, 2)),
            "width 4 decimals" => Pattern(Blank, "A", (Blank, 1000.0005m, 2)),
            "count 0" => Pattern(Blank, "A", (Blank, 1000m, 0)),
            "second count 0" => Pattern(Blank, "C", (Blank, 1000m, 1), (Strip, 250m, 0)),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        var error = Error(Refuse(k, command), PlanningErrors.ParameterInvalid, field);

        Assert.Equal("planning.set-cut-pattern", error.Suggestion?.Command);
    }

    [Fact]
    public void MRP50_a_width_with_3_decimals_is_accepted_and_the_used_width_keeps_them()
    {
        var k = BaseKernel();

        RunSimulated(k, Pattern(Blank, "C", (Blank, 999.875m, 1), (Strip, 250.125m, 1)));

        Assert.Equal("BLANK C [BLANK 999.875×1, STRIP 250.125×1] u=1250 ℓ=3", State(k, Blank, "C"));
        Assert.Equal(1250.000m, Num(WireJson(k.Load(PatternStream(Blank, "C")).State!), "usedWidth"));
    }

    [Fact]
    public void MRP50_the_input_must_be_exactly_one_lot_tracked_length_item_with_width()
    {
        // Planning records: planning.pattern-input-invalid args reason inputs (two inputs), not-length (the input's quantity
        // is not a length), no-width (a length item without the width attribute).
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
            Item("TWIN", "Twin blank", "PCS", Products, CostingMethod.Fifo),
            CoBom("TWIN", V1Code, Oct(1), [Line(Coil1000, 3m), Line(Coil2000, 3m)], [new BomOutput("TWIN", 1m, Weight: 1m)], area),
            Certify("TWIN", V1Code),
            Item("PAIR", "Blank pair", "PCS", Products, CostingMethod.Fifo),
            CoBom("PAIR", V1Code, Oct(1), [Line(Blank, 1m)], [new BomOutput("PAIR", 1m, Weight: 1m)], area),
            Certify("PAIR", V1Code),
            Item("ROD", "Rod", "M", Goods, CostingMethod.Fifo, ItemTracking.Lot).WithLotAttributes([LotAttribute.Length], lengthIsQuantity: true),
            Item("PIN", "Pin", "PCS", Products, CostingMethod.Fifo),
            CoBom("PIN", V1Code, Oct(1), [Line("ROD", 3m)], [new BomOutput("PIN", 1m, Weight: 1m)], area),
            Certify("PIN", V1Code));

        Assert.Equal("inputs", Arg(Error(Refuse(k, Pattern("TWIN", "1", ("TWIN", 500m, 1))), PatternInputInvalid, "alternative"), "reason"));
        Assert.Equal("not-length", Arg(Error(Refuse(k, Pattern("PAIR", "1", ("PAIR", 500m, 1))), PatternInputInvalid, "alternative"), "reason"));
        Assert.Equal("no-width", Arg(Error(Refuse(k, Pattern("PIN", "1", ("PIN", 500m, 1))), PatternInputInvalid, "alternative"), "reason"));
    }

    [Fact]
    public void MRP50_the_check_uses_the_latest_certified_version_that_is_not_closed()
    {
        // "the BOM alternative's latest certified version that is not closed": a draft V2 of B with two inputs is not
        // looked at; once certified it is (reason inputs); once closed, V1 is the latest again and the pattern is accepted.
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
            CoBom(Blank, "V2", new DateOnly(2027, 1, 1), [Line(Coil1000, 3m), Line(Coil1250, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m)], area, alternative: "B"));

        RunSimulated(k, Pattern(Blank, "B", (Blank, 1000m, 1)));

        Run(k, Certify(Blank, "V2").WithAlternative("B"));
        Assert.Equal("inputs", Arg(Error(Refuse(k, Pattern(Blank, "B", (Blank, 1000m, 1))), PatternInputInvalid, "alternative"), "reason"));

        Run(k, new CloseBomVersion(Id(), Blank, "V2", "B"));
        RunSimulated(k, Pattern(Blank, "B", (Blank, 1000m, 1)));
        Assert.Equal(2L, k.Load(PatternStream(Blank, "B")).Version);
    }

    [Fact]
    public void MRP50_an_unknown_item_is_refused_and_a_retry_is_the_kernels_duplicate()
    {
        var k = BaseKernel();
        Error(Refuse(k, Pattern("NOPE", "A", ("NOPE", 1000m, 1))), "item.not-found", "itemNo");

        var command = Pattern(Blank, "A", (Blank, 1000m, 2));
        Run(k, command);
        var retry = k.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(retry.Succeeded, Json(retry.Errors));
        Assert.Equal(1L, k.Load(PatternStream(Blank, "A")).Version);
    }

    [Fact]
    public void MRP50_blocking_a_pattern_is_a_new_version_and_unblocking_another()
    {
        // MRP59's "pattern B blocked" is a version of the record with blocked true; the earlier versions are kept.
        var k = BaseKernel(GPatterns());

        RunSimulated(k, Pattern(Blank, "B", (Blank, 1000m, 1)) with { Blocked = true });
        Assert.Equal("BLANK B [BLANK 1000×1] u=1000 ℓ=3 blocked", State(k, Blank, "B"));
        RunSimulated(k, Pattern(Blank, "B", (Blank, 1000m, 1)));

        Assert.Equal(3L, k.Load(PatternStream(Blank, "B")).Version);
        Assert.Equal("BLANK B [BLANK 1000×1] u=1000 ℓ=3", State(k, Blank, "B"));
        Assert.True(Bool(WireJson(k.LoadVersion(PatternStream(Blank, "B"), 2).State!), "blocked"));
    }

    [Fact]
    public void MRP50_the_command_reads_no_date_a_pattern_set_before_a_later_version_keeps_its_record()
    {
        // Decision 2 and "The command reads no date": the record does not depend on the day it is set. A version of B valid
        // from 2027 that is certified later is the latest certified version, whatever "today" is.
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
            CoBom(Blank, "V2", new DateOnly(2027, 6, 1), [Line(Coil1250, 4m)], [new BomOutput(Blank, 1m, Weight: 3.0m)], area, alternative: "B"),
            Certify(Blank, "V2").WithAlternative("B"));

        RunSimulated(k, Pattern(Blank, "B", (Blank, 1000m, 1)));

        // ℓ comes from V2 (4 m), although V2 is valid only from 1 Jun 2027 and the kernel's clock is in 2026.
        Assert.Equal("BLANK B [BLANK 1000×1] u=1000 ℓ=4", State(k, Blank, "B"));
    }

    [Fact]
    public async Task MRP50_the_cut_pattern_list_shows_each_records_current_version()
    {
        // The setup list planning.cut-pattern-list (MRP84; entry 92 of manufacturing, erratum PE24): one row per record,
        // its current version, with the used width and piece length.
        var k = BaseKernel([.. GPatterns(), Pattern(Blank, "C", (Blank, 1000m, 1))]);

        var rows = (await All<object>(k, CutPatternList, Filter(("itemNo", Blank)))).Select(WireJson).ToArray();

        Assert.Equal(
            ["BLANK A u=2000 ℓ=3 v1", "BLANK B u=1000 ℓ=3 v1", "BLANK C u=1000 ℓ=3 v2"],
            rows.Select(r => $"{Txt(r, "itemNo")} {Txt(r, "alternative")} u={N(Num(r, "usedWidth"))} ℓ={N(Num(r, "pieceLength"))} v{N(Num(r, "version"))}").Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(await All<object>(k, CutPatternList, Filter(("itemNo", Door))));
    }

    [Fact]
    public async Task MRP50_the_cut_pattern_list_reads_O_page()
    {
        // A list index: a page of 1 reads every row through its cursors with 30 other items' patterns around.
        var area = new BomAllocation(AllocationMethod.Physical);
        var more = Enumerable.Range(1, 30).SelectMany(i => new Command[]
        {
            Item($"CP-{i:00}", "Cut " + i, "PCS", Products, CostingMethod.Fifo),
            CoBom($"CP-{i:00}", V1Code, Oct(1), [Line(Coil1000, 1m + i / 10m)], [new BomOutput($"CP-{i:00}", 1m, Weight: 1m)], area),
            Certify($"CP-{i:00}", V1Code),
            Pattern($"CP-{i:00}", "1", ($"CP-{i:00}", 100m + i, 1)),
        }).ToArray();
        var k = BaseKernel(more);

        Assert.Equal(30, (await All<object>(k, CutPatternList, limit: 1)).Count);
        var one = WireJson(Assert.Single(await All<object>(k, CutPatternList, Filter(("itemNo", "CP-07")), limit: 1)));
        Assert.Equal((107m, 1.7m), (Num(one, "usedWidth"), Num(one, "pieceLength")));
    }
}
