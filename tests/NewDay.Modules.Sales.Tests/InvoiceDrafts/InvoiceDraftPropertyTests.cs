using System.Globalization;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.InvoiceDrafts.DraftKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests.InvoiceDrafts;

/// <summary>
/// The invariants DR100–DR107 of docs/specs/sales-invoice-drafts.md (#350). Every command is simulated before it is executed
/// and the two compared (<c>SimulateThenExecute</c>), so each property also proves simulate = execute.
/// </summary>
public sealed class InvoiceDraftPropertyTests
{
    private enum Kind
    {
        SaveNew,
        Change,
        Discard,
        Post,
        PostWithoutDraft,
    }

    /// <param name="Kind">What to do.</param>
    /// <param name="Slot">Which draft.</param>
    /// <param name="Version">0 the current version, -1 and 1 beside it, 2 none.</param>
    /// <param name="Quantity">The first line's quantity.</param>
    /// <param name="Retry">Send the command a second time.</param>
    private sealed record Op(Kind Kind, int Slot, int Version, int Quantity, bool Retry);

    private sealed record Model(Guid Id, long Version, string Status, int Quantity, string? InvoiceNo);

    private static readonly Gen<Op> OpGen = Gen.Select(
        Gen.Frequency((3, Gen.Const(Kind.SaveNew)), (5, Gen.Const(Kind.Change)), (2, Gen.Const(Kind.Discard)), (4, Gen.Const(Kind.Post)), (1, Gen.Const(Kind.PostWithoutDraft))),
        Gen.Int[0, 2],
        Gen.Frequency((6, Gen.Const(0)), (1, Gen.Const(-1)), (1, Gen.Const(1)), (1, Gen.Const(2))),
        Gen.Int[1, 4],
        Gen.Int[0, 4].Select(i => i == 0),
        (kind, slot, version, quantity, retry) => new Op(kind, slot, version, quantity, retry));

    [Fact]
    public void DR100_DR101_DR105_any_sequence_keeps_one_invoice_per_draft_and_saves_and_discards_touch_nothing_else()
    {
        // [INVARIANT] DR100, DR101, DR105 against a model of three drafts.
        OpGen.Array[1, 16].Sample(
            ops =>
            {
                var kernel = DraftBooks();
                var drafts = new Model?[3];
                var invoices = 0;
                foreach (var op in ops)
                {
                    var draft = drafts[op.Slot];
                    if (draft is null && op.Kind is not (Kind.SaveNew or Kind.PostWithoutDraft))
                    {
                        NotFound(Refused(kernel, CommandOf(op, Id(), 1)));
                        continue;
                    }

                    if (op.Kind == Kind.SaveNew && draft is { Status: "draft" })
                    {
                        continue; // the slot is taken; a new draft would only add an unwatched one
                    }

                    long? version = draft is null ? 1 : op.Version == 2 ? null : draft.Version + op.Version;
                    var command = CommandOf(op, draft?.Id ?? Guid.Empty, version);
                    var outside = Outside(kernel);
                    var before = Snapshot(kernel);
                    var result = SimulateThenExecute(kernel, TestContexts.Default, command);

                    // What the model says of this step.
                    if (op.Kind == Kind.SaveNew)
                    {
                        Assert.True(result.Committed, Json(result.Errors));
                        drafts[op.Slot] = new Model(command.CommandId, 1, "draft", op.Quantity, null);
                    }
                    else if (op.Kind == Kind.PostWithoutDraft)
                    {
                        Assert.True(result.Committed, Json(result.Errors));
                        Assert.DoesNotContain(result.Events, e => e.Event is SalesInvoiceDraftPosted);
                        invoices++;
                    }
                    else if (draft!.Status != "draft")
                    {
                        Closed(result.Errors, draft.Status, draft.InvoiceNo);
                    }
                    else if (version is null)
                    {
                        VersionRequired(result.Errors);
                    }
                    else if (version != draft.Version)
                    {
                        Conflict(result.Errors, draft.Version);
                    }
                    else
                    {
                        Assert.True(result.Committed, Json(result.Errors));
                        switch (op.Kind)
                        {
                            case Kind.Change when op.Quantity == draft.Quantity:
                                Assert.Empty(result.Events);
                                break;
                            case Kind.Change:
                                drafts[op.Slot] = draft with { Version = draft.Version + 1, Quantity = op.Quantity };
                                break;
                            case Kind.Discard:
                                drafts[op.Slot] = draft with { Version = draft.Version + 1, Status = "discarded" };
                                break;
                            default:
                                invoices++;
                                var no = "SI-" + invoices.ToString(CultureInfo.InvariantCulture);
                                Assert.Equal([no], result.Numbers.Select(n => n.Value));
                                drafts[op.Slot] = draft with { Version = draft.Version + 1, Status = "posted", InvoiceNo = no };
                                break;
                        }
                    }

                    if (!result.Committed)
                    {
                        Assert.Equal(before, Snapshot(kernel));
                    }

                    // DR101: saving and discarding touch only the draft's own stream.
                    if (op.Kind is Kind.SaveNew or Kind.Change or Kind.Discard)
                    {
                        Assert.Equal(outside, Outside(kernel));
                    }

                    if (op.Retry && result.Committed)
                    {
                        var after = Snapshot(kernel);
                        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
                        Assert.Equal(after, Snapshot(kernel));
                    }
                }

                foreach (var draft in drafts.OfType<Model>())
                {
                    var state = StateOf(kernel, draft.Id);
                    Assert.Equal(
                        (draft.Version, draft.Status, draft.InvoiceNo, (draft.Quantity * 100m) + 50m),
                        (VersionOf(kernel, draft.Id), state.Status.ToString().ToLowerInvariant(), state.InvoiceNo, state.Content.Net));
                }

                OneInvoicePerDraft(kernel);
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
                Assert.Equal(Enumerable.Range(1, invoices).Select(i => $"SI-{i}"), Invoices(kernel).Select(i => i.No));

                // DR105: the list holds exactly the open drafts, also after a replay.
                var listed = ListedAsync(kernel).GetAwaiter().GetResult();
                Assert.Equal(drafts.OfType<Model>().Where(d => d.Status == "draft").Select(d => d.Id).Order(), listed.Intersect(drafts.OfType<Model>().Select(d => d.Id)).Order());
                Assert.All(listed, id => Assert.Equal(SalesInvoiceDraftStatus.Draft, StateOf(kernel, id).Status));
                Assert.Equal(listed, ListedAsync(kernel.Replay()).GetAwaiter().GetResult());
            },
            iter: 80,
            threads: 1,
            print: ops => Json(ops));
    }

    private static Command CommandOf(Op op, Guid draft, long? version) => op.Kind switch
    {
        Kind.SaveNew => new SaveSalesInvoiceDraft(Id(), C1, XLines(op.Quantity)),
        Kind.Change => Resave(draft, version, op.Quantity),
        Kind.Discard => Discard(draft, version),
        Kind.Post => PostX(draft, version, op.Quantity),
        _ => PostX(first: op.Quantity),
    };

    /// <summary>
    /// DR100 over the log: at most one posted event per draft, by the same command as exactly one invoice with its number,
    /// and nothing after a posted or discarded event.
    /// </summary>
    private static void OneInvoicePerDraft(InMemoryKernel kernel)
    {
        foreach (var stream in kernel.Log.Where(e => e.Stream.Category == SalesStreams.InvoiceDraftCategory).GroupBy(e => e.Stream))
        {
            var events = stream.OrderBy(e => e.Version).ToArray();
            Assert.All(events[..^1], e => Assert.IsType<SalesInvoiceDraftSaved>(e.Event));
            if (events[^1].Event is SalesInvoiceDraftPosted closing)
            {
                var invoice = Assert.Single(kernel.Log, e => e.CommandId == events[^1].CommandId && e.Event is SalesInvoicePosted);
                Assert.Equal(closing.InvoiceNo, ((SalesInvoicePosted)invoice.Event).No);
            }
        }
    }

    // --- DR102 -----------------------------------------------------------------------------------------------------------

    /// <summary>Postings, right and wrong in every way the handler checks.</summary>
    private static readonly Gen<PostSalesInvoice> PostingGen = Gen.Select(
        Gen.Int[0, 11], Gen.Int[-1, 5], Gen.Int[0, 100_000],
        (variant, quantity, cents) =>
        {
            var post = new PostSalesInvoice(Id(), C1, Dec22, [Line(quantity, cents / 1000m)], Reference: "PO 7");
            return variant switch
            {
                0 => post with { Lines = [] },
                1 => post with { Lines = [Line(1m, 1m, description: "")] },
                2 => post with { Lines = [Line(1m, 1m, productGroup: "NO-GROUP")] },
                3 => post with { DueDate = new DateOnly(2026, 12, 1) },
                4 => post with { Currency = "XXX" },
                5 => post with { Currency = Usd },
                6 => post with { CustomerId = C2 },
                7 => post with { PostingDate = new DateOnly(2019, 1, 1) },
                8 => post with { IssuedNo = "MA-1" },
                9 => post with { CustomerId = new Guid("00000000-0000-4000-8000-0000003500ff") },
                _ => post,
            };
        });

    [Fact]
    public void DR102_a_draft_adds_only_the_closing_event_to_a_posting()
    {
        // [INVARIANT] DR102: two copies of one kernel, one command with and one without the draft members.
        var seed = DraftBooks(CreateUsd(), UsdRate(new DateOnly(2026, 12, 1), 0.92m), new UpdateCustomer(Id(), C2, Blocked: true), V1Invoice() with { IssuedNo = "MA-1" }, SaveD());
        var accepted = 0;
        var refused = 0;
        PostingGen.Sample(
            post =>
            {
                var (one, two) = (seed.Replay(), seed.Replay());

                var without = SimulateThenExecute(one, TestContexts.Default, post);
                var with = SimulateThenExecute(two, TestContexts.Default, post with { DraftId = D, DraftVersion = 1 });

                Assert.Equal(without.Committed, with.Committed);
                Assert.Equal(Json(without.Errors), Json(with.Errors));
                Assert.Equal(Json(without.JournalEntries), Json(with.JournalEntries));
                Assert.Equal(Json(without.Numbers), Json(with.Numbers));
                if (with.Committed)
                {
                    accepted++;
                    Assert.Equal(new EmittedEvent(Stream(D), new SalesInvoiceDraftPosted(D, "SI-2")), with.Events[^1]);
                    Assert.Equal(Json(without.Events), Json(with.Events.SkipLast(1)));
                }
                else
                {
                    refused++;
                    AssertOpen(two, D);
                }
            },
            iter: 120,
            threads: 1,
            print: p => Json(p));
        Assert.True(accepted > 5 && refused > 5, $"The generator must give both: {accepted} accepted, {refused} refused.");
    }

    // --- DR103, DR104, DR107 ------------------------------------------------------------------------------------------------

    private static Gen<T?> Maybe<T>(Gen<T> gen)
        where T : struct => Gen.Select(Gen.Int[0, 2], gen, (n, v) => n == 0 ? (T?)null : v);

    private static Gen<string?> Maybe(params string[] values) => Gen.Int[-1, values.Length - 1].Select(i => i < 0 ? null : values[i]);

    private static readonly Gen<decimal> QuantityGen = Gen.Int[1, 5_000_000].Select(n => n / 1_000_000m);

    private static readonly Gen<decimal> PriceGen = Gen.Int[0, 900_000_000].Select(n => n / 1_000_000m);

    private static readonly Gen<DateOnly> DateGen = Gen.Int[0, 20].Select(d => new DateOnly(2026, 12, 1).AddDays(d));

    private static readonly Gen<IReadOnlyList<DimensionValueRef>?> DimensionGen =
        Gen.Int[0, 1].Select(n => n == 0 ? null : (IReadOnlyList<DimensionValueRef>?)[new DimensionValueRef("DEPARTMENT", "SALES")]);

    private static readonly Gen<SalesInvoiceDraftLine> AnyLine = Gen.Select(
        Maybe("Consulting", "Travel"), Maybe(QuantityGen), Maybe(PriceGen), Maybe(EstonianPostingGroups.Services, "NO-GROUP"), DimensionGen, Maybe(DateGen),
        (description, quantity, price, group, dimensions, supply) =>
            new SalesInvoiceDraftLine(description, quantity, price, group, group is null ? null : EstonianTaxCategories.Standard, dimensions, SupplyDate: supply));

    private static readonly Gen<SalesInvoiceDraftLine> CompleteLine = Gen.Select(
        Gen.Int[10_000, 5_000_000].Select(n => n / 1_000_000m), Gen.Int[1_000_000, 900_000_000].Select(n => n / 1_000_000m), DimensionGen, Maybe(DateGen), Gen.Int[0, 1],
        (quantity, price, dimensions, supply, category) => new SalesInvoiceDraftLine(
            "Consulting", quantity, price, EstonianPostingGroups.Services, category == 0 ? null : EstonianTaxCategories.Standard, dimensions, SupplyDate: supply));

    /// <summary>A draft of these lines; the header dates keep the posting rules (due after document).</summary>
    private static Gen<SaveSalesInvoiceDraft> DraftOf(Gen<SalesInvoiceDraftLine> line, int minLines) => Gen.Select(
        line.Array[minLines, 5], Maybe(DateGen), Maybe(DateGen), Maybe(DateGen), Gen.Int[0, 1], Maybe("PO 7", " PO 8 "),
        Gen.Select(Maybe("""{"region":"north"}""", """{"note":"call first","region":"south"}"""), Maybe(Usd, Eur), Maybe("MA-7"), Gen.Bool),
        (lines, posting, document, supply, due, reference, more) =>
        {
            var (custom, currency, issued, quote) = more;
            return new SaveSalesInvoiceDraft(
                D, C1, lines, posting, document, supply, due == 0 ? null : new DateOnly(2027, 2, 1), currency, reference, quote ? new Guid("00000000-0000-4000-8000-0000003500ab") : null,
                custom is null ? null : V(custom), issued);
        });

    /// <summary>The values of a posted line's dimension set; a posted line names only the set.</summary>
    private static IReadOnlyList<DimensionValueRef> ValuesOf(InMemoryKernel kernel, Dimensions posted) =>
        posted.DimensionSetId == 0 ? [] : kernel.State<DimensionSetState>(FinanceStreams.DimensionSet(Company, posted.DimensionSetId))!.Values;

    private static InMemoryKernel Rich() => DraftBooks(
        CreateUsd(), UsdRate(new DateOnly(2026, 1, 1), 0.92m), InvoiceField("region"), InvoiceField("note"),
        new CreateDimension(Id(), "DEPARTMENT", "Department"), new CreateDimensionValue(Id(), "DEPARTMENT", "SALES", "Sales"));

    /// <summary>The test's own net: each line rounded to cents, half away from zero, then added.</summary>
    private static decimal Net(IEnumerable<SalesInvoiceDraftLine> lines) =>
        lines.Where(l => l.Quantity is not null && l.UnitPrice is not null).Sum(l => Math.Round(l.Quantity!.Value * l.UnitPrice!.Value, 2, MidpointRounding.AwayFromZero));

    [Fact]
    public void DR103_DR107_the_net_adds_the_rounded_lines_and_the_record_can_be_sent_back_unchanged()
    {
        // [INVARIANT] DR103 (first half) and DR107, over finished and unfinished drafts.
        var seed = Rich();
        DraftOf(AnyLine, 0).Sample(
            save =>
            {
                var kernel = seed.Replay();
                var saved = Saved(Ok(kernel, save), D);
                Assert.Equal(Net(save.Lines!), saved.Net);

                var (record, version) = RecordAsync(kernel, D).GetAwaiter().GetResult();
                Assert.Equal(saved.Net, record["lines"]!.AsArray().Sum(l => Dec(l!["amount"]) ?? 0m));
                Assert.Equal(saved.Net, Dec(record["net"]));

                Assert.Empty(Ok(kernel, SaveBack(record, version)).Events);
                Assert.Equal(1, VersionOf(kernel, D));
            },
            iter: 120,
            threads: 1,
            print: s => Json(s));
    }

    [Fact]
    public void DR103_DR104_a_complete_draft_sent_back_as_an_invoice_loses_nothing()
    {
        // [INVARIANT] DR104 and the second half of DR103.
        var seed = Rich();
        DraftOf(CompleteLine, 1).Sample(
            save =>
            {
                var kernel = seed.Replay();
                Ok(kernel, save);
                var (record, version) = RecordAsync(kernel, D).GetAwaiter().GetResult();

                var result = Ok(kernel, PostBack(record, version, Dec22));

                var invoice = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                var content = StateOf(kernel, D).Content;
                Assert.Equal(content.Net, invoice.Net);
                Assert.Equal(
                    (C1, save.Reference?.Trim(), save.QuoteId, save.IssuedNo, save.Currency ?? Eur, save.PostingDate ?? Dec22),
                    (invoice.CustomerId, invoice.Reference?.Trim(), invoice.QuoteId, invoice.IssuedNo, invoice.Currency, invoice.PostingDate));
                AssertCustom(save.Custom, invoice.Custom);
                Assert.Equal(save.DocumentDate ?? invoice.PostingDate, invoice.DocumentDate);
                Assert.Equal(save.DueDate ?? invoice.DocumentDate.AddDays(14), invoice.DueDate);
                Assert.Equal(
                    save.Lines!.Select(l => (l.Description, l.Quantity, l.UnitPrice, l.ProductGroup, (string?)EstonianTaxCategories.Standard, Json(l.Dimensions ?? []))),
                    invoice.Lines.Select(l => ((string?)l.Description, (decimal?)l.Quantity, (decimal?)l.UnitPrice, (string?)l.ProductGroup, (string?)l.TaxCategory, Json(ValuesOf(kernel, l.Dimensions)))));

                // Supply dates are not on the posted event, so they are read from the command the kernel recorded.
                var command = Assert.IsType<PostSalesInvoice>(Assert.Single(kernel.Audit, a => a.CommandName == "sales.post-invoice").Command);
                Assert.Equal(save.SupplyDate, command.SupplyDate);
                Assert.Equal(save.Lines!.Select(l => l.SupplyDate), command.Lines.Select(l => l.SupplyDate));
                Assert.Equal(new SalesInvoiceDraftPosted(D, "SI-1"), result.Events[^1].Event);
            },
            iter: 120,
            threads: 1,
            print: s => Json(s));
    }

    // --- DR106 ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public void DR106_the_footprint_of_a_draft_does_not_grow_with_its_lines()
    {
        // [INVARIANT] DR106: the names a plan touches become locks on PostgreSQL and count against the plan limit.
        var kernel = DraftBooks(CreateUsd());
        SaveSalesInvoiceDraft Save(int lines) => new(Id(), C1, [.. Enumerable.Range(0, lines).Select(i => DLine(1m, i, "Line " + i.ToString(CultureInfo.InvariantCulture)))], Currency: Usd);
        var (one, many) = (Save(1), Save(500));

        var small = Names(Ok(kernel, one));
        var large = Names(Ok(kernel, many));
        Assert.Equal(small.Count, large.Count);
        Assert.Contains(Stream(one.CommandId).ToString(), small);
        Assert.Equal(Names(Ok(kernel, Discard(one.CommandId))).Count, Names(Ok(kernel, Discard(many.CommandId))).Count);
    }

    [Fact]
    public void DR106_a_draft_adds_exactly_its_stream_to_a_posting()
    {
        // [INVARIANT] DR106.
        var kernel = DraftBooks(SaveD());
        var post = PostX(D);

        var without = Names(kernel.Simulate(TestContexts.Default, CommandPlan.Of(post with { DraftId = null, DraftVersion = null })));
        var with = Names(Ok(kernel, post));

        Assert.Equal([Stream(D).ToString()], with.Except(without));
        Assert.Empty(without.Except(with));
    }
}
