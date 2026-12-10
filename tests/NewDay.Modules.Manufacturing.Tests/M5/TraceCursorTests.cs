using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Localization.EE;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The review of PR #533 (errata E81–E85): the <c>lot.trace</c> cursor is input from the caller, so a cursor from another
/// company, or one that was changed, is refused with the typed <c>trace.cursor-invalid</c> on <c>after</c>, never read
/// and never a 500; repeat marks stay page-size independent with the slimmer cursor; a production row's document is
/// its order.
/// <para>
/// The tamper cases open the cursor envelope seen on the PR (<c>t1.{hash}.{base64url raw deflate of JSON}</c>, with the
/// path's frames in <c>F</c>, each with its after-key in <c>S</c> and <c>K</c>, and the expanded nodes in <c>X</c>) and
/// change it without depending on the other members: string values inside a frame, the order and number of frames. <see cref="Cursor.Open"/> first checks that it re-encodes a real cursor byte for byte,
/// so a tamper case can never pass on a broken encoding; if the envelope changes, that check fails and names it.
/// </para>
/// </summary>
public sealed class TraceCursorTests
{
    private const string CursorInvalid = "trace.cursor-invalid";

    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000b2"));

    private static readonly CommandContext InB = TestContexts.Default with { Company = CompanyB };

    private static ReadScope ScopeOf(InMemoryKernel kernel, CompanyId company) =>
        new(TestContexts.Default.Tenant, company, kernel, kernel, kernel.Explainer()) { Committed = kernel };

    private static Task<QueryPage> ReadAsync(InMemoryKernel kernel, CompanyId company, Dictionary<string, string> filters, string? after, int limit) =>
        TraceQuery(kernel).Read(ScopeOf(kernel, company), new QueryRequest(filters, after, limit), Ct);

    /// <summary>The refusal of a page read with <paramref name="after"/>; fails on any other exception (a 500 on the wire).</summary>
    private static async Task<TypedError> RefusedAsync(InMemoryKernel kernel, CompanyId company, Dictionary<string, string> filters, string after, int limit = 1)
    {
        QueryPage page;
        try
        {
            page = await ReadAsync(kernel, company, filters, after, limit);
        }
        catch (QueryRefusedException refused)
        {
            return refused.Error;
        }
        catch (Exception other)
        {
            throw new InvalidOperationException($"A bad cursor must be a typed refusal ({CursorInvalid}), not {other.GetType().Name}: {other.Message}", other);
        }

        Assert.Fail($"The cursor was read, not refused: {page.Rows.Count} rows, {Outline([.. page.Rows.Cast<LotTraceRow>()])}");
        return null!;
    }

    private static void AssertCursorInvalid(TypedError error)
    {
        Assert.Equal((CursorInvalid, "after"), (error.Code, error.Field));
    }

    /// <summary>
    /// Company B: the same item and lot as G-TRACE's RESIN L-R1 (10, received 2 Nov), issued three times, so a cursor
    /// read in B's partitions would return B's rows under A's request.
    /// </summary>
    private static void GivenCompanyB(InMemoryKernel kernel)
    {
        Command[] givens =
        [
            new CreateCompany(Id(), CompanyB.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
            new CreateLocation(Id(), Plant, "Plant"),
            Item(R, "Resin", "KG", Goods, CostingMethod.Fifo, ItemTracking.Lot),
            StockIn(Nov(2), Plant, RLine(R, 10m, 8.00m, lot: "L-R1")),
            StockOut(Nov(3), Plant, ILine(R, 1m, "L-R1")),
            StockOut(Nov(4), Plant, ILine(R, 1m, "L-R1")),
            StockOut(Nov(5), Plant, ILine(R, 1m, "L-R1")),
        ];
        foreach (var command in givens)
        {
            Run(kernel, command, InB);
        }
    }

    // --- E81: a cursor of another company ------------------------------------------------------------------------------------

    [Fact]
    public async Task E81_a_cursor_from_company_Bs_own_trace_sent_in_company_As_request_is_refused_and_returns_no_B_rows()
    {
        var (h, _) = GTraceHarness();
        GivenCompanyB(h.Kernel);
        var filters = TraceFilters(R, "L-R1", null, Forward, null, false);
        var inB = await ReadAsync(h.Kernel, CompanyB, filters, null, 1);
        Assert.Equal(TraceEdgeKind.Issue, Assert.Single(inB.Rows.Cast<LotTraceRow>()).Kind);
        Assert.NotNull(inB.Next);

        AssertCursorInvalid(await RefusedAsync(h.Kernel, TestContexts.Default.Company, filters, inB.Next));

        // And the other way round: A's cursor in B's request.
        var inA = await ReadAsync(h.Kernel, TestContexts.Default.Company, filters, null, 1);
        AssertCursorInvalid(await RefusedAsync(h.Kernel, CompanyB, filters, inA.Next!));
    }

    [Fact]
    public async Task E81_a_cursor_forged_with_company_Bs_partition_in_company_As_request_is_refused_and_returns_no_B_rows()
    {
        var (h, _) = GTraceHarness();
        GivenCompanyB(h.Kernel);
        var filters = TraceFilters(R, "L-R1", null, Forward, null, false);
        var first = await ReadAsync(h.Kernel, TestContexts.Default.Company, filters, null, 1);
        var cursor = Cursor.Open(first.Next!);
        var a = TestContexts.Default.Company.Value.ToString();
        var b = CompanyB.Value.ToString();
        Assert.Contains(a, cursor.Body.ToJsonString(), StringComparison.Ordinal);

        // The first frame, read from its start in B's data: a reader that trusts the frame lists B's three issues.
        var forged = Cursor.Open(first.Next!);
        var frame = Obj(Frames(forged)[0]).DeepClone().AsObject();
        Replace(frame, a, b);
        Restart(frame);
        Frames(forged).Clear();
        Frames(forged).Add(frame);
        AssertCursorInvalid(await RefusedAsync(h.Kernel, TestContexts.Default.Company, filters, forged.Close(), limit: 50));

        // Every company id in the cursor swapped for B's.
        var swapped = Cursor.Open(first.Next!);
        var all = new Cursor(swapped.Prefix, JsonNode.Parse(swapped.Body.ToJsonString().Replace(a, b, StringComparison.Ordinal))!.AsObject());
        AssertCursorInvalid(await RefusedAsync(h.Kernel, TestContexts.Default.Company, filters, all.Close(), limit: 50));
    }

    // --- E82: tampered cursors ---------------------------------------------------------------------------------------------------

    /// <summary>A real cursor of G-TRACE forward from L-R1 that holds at least <paramref name="frames"/> frames.</summary>
    private static async Task<(InMemoryKernel Kernel, Dictionary<string, string> Filters, string Next)> DeepCursorAsync(int frames)
    {
        var (h, _) = GTraceHarness();
        var filters = TraceFilters(R, "L-R1", null, Forward, null, false);
        string? after = null;
        do
        {
            var page = await ReadAsync(h.Kernel, TestContexts.Default.Company, filters, after, 1);
            after = page.Next;
            if (after is not null && Frames(Cursor.Open(after)).Count >= frames)
            {
                return (h.Kernel, filters, after);
            }
        }
        while (after is not null);

        throw new InvalidOperationException($"No cursor of G-TRACE holds {frames} frames.");
    }

    [Fact]
    public async Task E82_a_cursor_with_more_frames_than_maxDepth_is_refused()
    {
        var (kernel, filters, next) = await DeepCursorAsync(2);
        var cursor = Cursor.Open(next);
        var template = Frames(cursor)[^1]!;
        for (var depth = Frames(cursor).Count + 1; depth <= DefaultMaxDepth + 2; depth++)
        {
            var frame = template.DeepClone().AsObject();
            if (frame.ContainsKey("D"))
            {
                frame["D"] = depth;
            }

            Frames(cursor).Add(frame);
        }

        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, cursor.Close()));

        // A real cursor of depth 3 or more, sent with maxDepth 2: also more frames than the request allows.
        var (deepKernel, _, deep) = await DeepCursorAsync(3);
        AssertCursorInvalid(await RefusedAsync(deepKernel, TestContexts.Default.Company, TraceFilters(R, "L-R1", null, Forward, 2, false), deep));
    }

    [Fact]
    public async Task E82_a_cursor_whose_frames_are_not_in_depth_order_is_refused()
    {
        var (kernel, filters, next) = await DeepCursorAsync(2);

        // The frames in the wrong order: the first is no longer the start node, and node and order no longer alternate.
        var swapped = Cursor.Open(next);
        var frames = Frames(swapped);
        var top = frames[0]!.DeepClone();
        frames[0] = frames[1]!.DeepClone();
        frames[1] = top;
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, swapped.Close()));

        // The last frame twice: node and order no longer alternate, and the depths no longer run 1..k.
        var repeated = Cursor.Open(next);
        Frames(repeated).Add(Frames(repeated)[^1]!.DeepClone());
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, repeated.Close()));

        // Where frames carry their depth: a gap and a depth of 0.
        if (Frames(Cursor.Open(next))[0]!.AsObject().ContainsKey("D"))
        {
            var gap = Cursor.Open(next);
            Frames(gap)[^1]!["D"] = Frames(gap)[^1]!["D"]!.GetValue<int>() + 2;
            AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, gap.Close()));
            var zero = Cursor.Open(next);
            Frames(zero)[0]!["D"] = 0;
            AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, zero.Close()));
        }
    }

    [Fact]
    public async Task E82_a_cursor_whose_first_frame_is_not_the_start_node_is_refused()
    {
        var (kernel, filters, next) = await DeepCursorAsync(1);

        // L-R2 exists (G-STOCK's GR-3): a reader that trusts the frame would list another lot's rows under L-R1's request.
        var other = Cursor.Open(next);
        var frame = Obj(Frames(other)[0]);
        Assert.True(Replace(frame, "lL-R1", "lL-R2") > 0, $"The first frame does not name the start node: {frame.ToJsonString()}");
        Restart(frame);
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, other.Close(), limit: 50));

        // The start node's in partition, read by a forward request.
        var direction = Cursor.Open(next);
        Assert.True(Replace(Obj(Frames(direction)[0]), ":out:", ":in:") > 0, $"The first frame names no direction: {Frames(direction)[0]!.ToJsonString()}");
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, direction.Close(), limit: 50));

        // No frames at all.
        var empty = Cursor.Open(next);
        Frames(empty).Clear();
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, empty.Close()));
    }

    [Fact]
    public async Task E82_a_cursor_that_inflates_past_any_real_cursor_is_refused_without_reading_it()
    {
        var (kernel, filters, next) = await DeepCursorAsync(1);
        var cursor = Cursor.Open(next);

        // 32 MB of one character in the expanded set: about 32 KB deflated.
        var bomb = cursor.Body.DeepClone().AsObject();
        bomb["X"] = new JsonArray(JsonValue.Create(new string('A', 32 * 1024 * 1024)));
        var encoded = new Cursor(cursor.Prefix, bomb).Close();
        Assert.True(encoded.Length < 100_000, $"The bomb is {encoded.Length} characters.");

        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, encoded));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("t1..")]
    [InlineData("t1.0000000000000000.!!!!")]
    [InlineData("t1.0000000000000000.AAAA")]
    [InlineData("t9.0000000000000000.q1ZyVrIy1FFyU7KKrlYKULJSMoACXSwEBCQb1pQUJSan6ublp6RaBbkGe_pZ5fjoBhla5ZeWWOVklqUq6SgFA40yMjAy0zU01DUwBgp4E2k2hoH5RSmpRVa-_rqGQFP8lazySnNydJT8YAwXoPtrdUh2O8JUNFdDTPWGMYAWKoEsBtqnhOQyJbDFRrWxOkoRwKCLrQUA")]
    public async Task E82_an_undecodable_cursor_is_refused(string after)
    {
        var (h, _) = GTraceHarness();
        var filters = TraceFilters(R, "L-R1", null, Forward, null, false);

        AssertCursorInvalid(await RefusedAsync(h.Kernel, TestContexts.Default.Company, filters, after));
    }

    [Fact]
    public async Task E82_a_cursor_that_is_not_json_of_the_cursor_shape_is_refused()
    {
        var (kernel, filters, next) = await DeepCursorAsync(1);
        var prefix = Cursor.Open(next).Prefix;

        foreach (var body in new[] { "null", "[]", "{}", "{\"C\":1}", "{\"C\":-1,\"F\":[],\"X\":[]}", "{\"C\":1,\"F\":[null],\"X\":[]}", "not json" })
        {
            AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, filters, Cursor.Encode(prefix, body)));
        }
    }

    [Fact]
    public async Task E82_a_cursor_for_other_filters_is_refused()
    {
        var (kernel, filters, next) = await DeepCursorAsync(1);
        Assert.NotEmpty((await ReadAsync(kernel, TestContexts.Default.Company, filters, next, 1)).Rows);

        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, TraceFilters(R, "L-R2", null, Forward, null, false), next));
        AssertCursorInvalid(await RefusedAsync(kernel, TestContexts.Default.Company, TraceFilters(R, "L-R1", null, Backward, null, false), next));
    }

    // --- E83: repeat marks with the slimmer cursor -----------------------------------------------------------------------------

    /// <summary>
    /// A lattice: MO-1 (G-MO1) L-R1 → T-1; MO-4 L-R1 3 and L-R2 2 → T-2; MO-5 L-R1 2 and L-R2 3 → T-3; MO-6 T-1 2, T-2 2,
    /// T-3 1 → TP-1; MO-7 T-2 3, T-3 2 → TP-2; TP-1 2 and TP-2 1 shipped to C1. TP-1, TP-2, T-2 and T-3 are reached by
    /// more than one path, so their later rows are <c>repeat</c>.
    /// </summary>
    private static ManufacturingHarness Lattice()
    {
        var h = NewHarness();
        GMo1(h);
        var mo4 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(6))));
        h.Run(Release(mo4, Nov(6)));
        h.Run(Consume(mo4, Nov(6), Comp(3, 3m, lot: "L-R1"), Comp(3, 2m, lot: "L-R2")));
        h.Run(Output(mo4, Nov(7), 10m, lot: "T-2"));
        var mo5 = OrderNo(h.Run(CreateOrder(T, 10m, Nov(6))));
        h.Run(Release(mo5, Nov(6)));
        h.Run(Consume(mo5, Nov(6), Comp(3, 2m, lot: "L-R1"), Comp(3, 3m, lot: "L-R2")));
        h.Run(Output(mo5, Nov(7), 10m, lot: "T-3"));
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(7))));
        h.Run(Release(mo6, Nov(7)));
        h.Run(Consume(mo6, Nov(8), Comp(1, 2m, lot: "T-1"), Comp(1, 2m, lot: "T-2"), Comp(1, 1m, lot: "T-3")));
        h.Run(Output(mo6, Nov(9), 5m, lot: "TP-1"));
        var mo7 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(7))));
        h.Run(Release(mo7, Nov(7)));
        h.Run(Consume(mo7, Nov(8), Comp(1, 3m, lot: "T-2"), Comp(1, 2m, lot: "T-3")));
        h.Run(Output(mo7, Nov(9), 5m, lot: "TP-2"));
        ShipLot(h, C1, Tp, 2m, "TP-1", Nov(10));
        ShipLot(h, C1, Tp, 1m, "TP-2", Nov(10));
        return h;
    }

    [Fact]
    public async Task E83_repeat_marks_are_the_same_at_every_page_size_on_a_lattice_of_shared_lots()
    {
        var h = Lattice();

        foreach (var (item, lot, direction) in new[] { (R, "L-R1", Forward), (R, "L-R2", Forward), (Tp, "TP-1", Backward), (Tp, "TP-2", Backward) })
        {
            var whole = await TraceAsync(h.Kernel, item, lot: lot, direction: direction);
            AssertWalk(whole, direction);
            Assert.True(whole.Count(r => r.Repeat) >= 2, $"{item} {lot} {direction} must have repeats to test: {Outline(whole)}");
            Assert.DoesNotContain(whole, r => r.Cycle);

            // Each node is expanded once. The rows that expand their node (list its own edges) are outputs forward and
            // consumptions backward; a repeat is such a row whose node an earlier one expanded.
            var expanding = direction == Forward ? TraceEdgeKind.Output : TraceEdgeKind.Consumption;
            var expanded = whole.Where(r => r.Kind == expanding && !r.Repeat && !r.Cycle && Children(whole, r).Length > 0).ToArray();
            Assert.Equal(expanded.Length, expanded.Select(Node).Distinct().Count());
            foreach (var repeat in whole.Where(r => r.Repeat))
            {
                Assert.Equal(expanding, repeat.Kind);
                Assert.Contains(expanded, r => Node(r) == Node(repeat) && whole.IndexOf(r) < whole.IndexOf(repeat));
            }

            for (var limit = 1; limit <= whole.Count; limit++)
            {
                var paged = await TraceAsync(h.Kernel, item, lot: lot, direction: direction, limit: limit);
                Assert.Equal(Outline(whole), Outline(paged));
                Assert.Equal(whole.Select(r => (r.Id, r.ParentId, r.Repeat)), paged.Select(r => (r.Id, r.ParentId, r.Repeat)));
            }
        }
    }

    [Fact]
    public async Task E83_the_cursor_of_the_5000_lot_trace_stays_small()
    {
        // MF155's shape: the 5,000 consumed lots are leaves of one order under one output, each reached once, so nothing
        // the cursor must remember grows with them.
        var kernel = ClockedKernel([.. Givens(), .. GStockM2()]);
        for (var d = 0; d < 10; d++)
        {
            Run(kernel, StockIn(Nov(2), Plant, [.. Enumerable.Range((d * 500) + 1, 500).Select(i => new StockReceiptLine(R, 1m, 8.00m, Lot: $"Q-{i:0000}"))]));
        }

        var order = OrderNo(Run(kernel, CreateOrder(T, 10_000m, Nov(2))));
        Run(kernel, Release(order, Nov(2)));
        for (var d = 0; d < 10; d++)
        {
            Run(kernel, Consume(order, Nov(3), [.. Enumerable.Range((d * 500) + 1, 500).Select(i => Comp(3, 1m, lot: $"Q-{i:0000}"))]));
        }

        Run(kernel, Output(order, Nov(4), 1m, lot: "P-1"));
        var filters = TraceFilters(T, "P-1", null, Backward, null, false);
        string? after = null;
        var longest = 0;
        var rows = 0;
        do
        {
            var page = await TraceQuery(kernel).Read(PagedReadProbe.Scope(kernel, kernel), new QueryRequest(filters, after, 50), Ct);
            rows += page.Rows.Count;
            after = page.Next;
            longest = Math.Max(longest, after?.Length ?? 0);
        }
        while (after is not null);

        Assert.Equal(10_001, rows);
        Assert.True(longest <= 2_048, $"The longest cursor is {longest} characters; it must not grow with the consumed lots.");
    }

    // --- E84: a production row's document ------------------------------------------------------------------------------------

    [Fact]
    public async Task E84_a_production_rows_document_is_its_production_order()
    {
        var (h, d) = GTraceHarness();

        var forward = await TraceAsync(h.Kernel, R, lot: "L-R1");
        var backward = await TraceAsync(h.Kernel, Tp, lot: "TP-1", direction: Backward);

        var production = forward.Concat(backward).Where(r => r.Kind is TraceEdgeKind.Consumption or TraceEdgeKind.Output).ToArray();
        Assert.Contains(production, r => r.ProductionOrderNo == d.Mo1);
        Assert.Contains(production, r => r.ProductionOrderNo == d.Mo6);
        Assert.All(production, r => Assert.Equal(r.ProductionOrderNo, r.DocumentNo));
        Assert.All(forward.Concat(backward).Where(r => r.Kind is not (TraceEdgeKind.Consumption or TraceEdgeKind.Output)), r => Assert.Null(r.ProductionOrderNo));
    }

    // --- the cursor envelope -------------------------------------------------------------------------------------------------

    private static JsonArray Frames(Cursor cursor) => cursor.Body["F"]!.AsArray();

    private static JsonObject Obj(JsonNode? node) => node!.AsObject();

    /// <summary>Replaces <paramref name="from"/> in every string value of a frame; returns how many values changed.</summary>
    private static int Replace(JsonObject frame, string from, string to)
    {
        var changed = 0;
        foreach (var (name, value) in frame.ToArray())
        {
            if (value is JsonValue text && text.TryGetValue<string>(out var s) && s.Contains(from, StringComparison.Ordinal))
            {
                frame[name] = s.Replace(from, to, StringComparison.Ordinal);
                changed++;
            }
        }

        return changed;
    }

    /// <summary>Clears a frame's after-key (S, K), so it reads its partition from the start.</summary>
    private static void Restart(JsonObject frame)
    {
        foreach (var key in new[] { "S", "K" }.Where(frame.ContainsKey))
        {
            frame[key] = null;
        }
    }

    /// <summary>The cursor envelope: <c>{prefix}.{base64url(raw deflate(json))}</c>, where the prefix is <c>t1.{hash}</c>.</summary>
    private sealed record Cursor(string Prefix, JsonObject Body)
    {
        public static Cursor Open(string cursor)
        {
            var dot = cursor.LastIndexOf('.');
            Assert.True(dot > 0, $"The cursor envelope changed (no '.'): {cursor}. Update TraceCursorTests.Cursor.");
            var prefix = cursor[..dot];
            var json = Inflate(cursor[(dot + 1)..]);
            var body = JsonNode.Parse(json)!.AsObject();
            Assert.True(
                Encode(prefix, body.ToJsonString()) == cursor,
                $"The cursor envelope changed: {cursor} does not re-encode byte for byte. Update TraceCursorTests.Cursor so the tamper cases test the reader, not the encoding.");
            Assert.True(body["F"] is JsonArray, $"The cursor has no frames F: {json}. Update TraceCursorTests.Cursor.");
            return new Cursor(prefix, body);
        }

        public string Close() => Encode(Prefix, Body.ToJsonString());

        public static string Encode(string prefix, string json)
        {
            using var buffer = new MemoryStream();
            using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(Encoding.UTF8.GetBytes(json));
            }

            return prefix + "." + Convert.ToBase64String(buffer.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Inflate(string payload)
        {
            var base64 = payload.Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
            using var deflate = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
            using var reader = new StreamReader(deflate, Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }
}
