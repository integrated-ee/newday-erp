using System.Globalization;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// The P3 kit (docs/specs/planning.md "Proposal sets and acceptance (P3)", planning-extensions X2): the codes and names of
/// the P3 surface, the actors of G-APP, the mapping of a plan's proposal rows to <see cref="ProposalInput"/> (what the web's
/// <i>Save proposals</i> and an agent send), the save, accept and discard helpers that simulate first and check that the
/// simulation wrote nothing and agrees with execute (design rule 3), and the reads of the set record, the set list and the
/// read model <c>planning.accepted-orders</c>, by wire name. SIGNATURES-P3.md lists the surface.
/// </summary>
public static class ProposalKit
{
    // ---- codes and names (the tests use the strings; PlanningErrors gains the constants with the implementation) --------

    public const string SetIdInvalid = "planning.set-id-invalid";
    public const string SetExists = "planning.set-exists";
    public const string ProposalsRequired = "planning.proposals-required";
    public const string ProposalDuplicateId = "planning.proposal-duplicate-id";
    public const string ProposalIdInvalid = "planning.proposal-id-invalid";
    public const string ProposalSetTooLarge = "planning.proposal-set-too-large";
    public const string QuantityInvalid = "planning.quantity-invalid";
    public const string DateInvalid = "planning.date-invalid";
    public const string PatternNotFound = "planning.pattern-not-found";
    public const string CutLotNotFound = "planning.cut-lot-not-found";
    public const string CutLotWrongItem = "planning.cut-lot-wrong-item";
    public const string CutTooNarrow = "planning.cut-too-narrow";
    public const string CutOverLength = "planning.cut-over-length";
    public const string CutSourceInvalid = "planning.cut-source-invalid";
    public const string ProposalSkipped = "planning.proposal-skipped";
    public const string AcceptNeedsPerson = "planning.accept-needs-person";
    public const string SetNotFound = "planning.set-not-found";
    public const string SetNotOpen = "planning.set-not-open";
    public const string ProposalNotFound = "planning.proposal-not-found";
    public const string ProposalDepends = "planning.proposal-depends";
    public const string ProposalsSuperseded = "planning.proposals-superseded";
    public const string ProposalsStale = "planning.proposals-stale";
    public const string StaleCheckFailed = "planning.stale-check-failed";
    public const string NothingToSave = "planning.nothing-to-save";
    public const string ScopeRequired = "planning.scope-required";
    public const string SourceInvalid = "planning.source-invalid";
    public const string ExternalRefInvalid = "planning.external-ref-invalid";
    public const string PlannedLotInvalid = "production.planned-lot-invalid";

    /// <summary>The set number series (not gapless).</summary>
    public const string PlnSeries = "PLN";

    public const string SetEntity = "planning-proposal-set";
    public const string SetCategory = "planning-proposal-set";
    public const string AcceptanceCategory = "planning-acceptance";
    public const string SetList = "planning.proposal-set-list";
    public const string AcceptedOrdersModel = "planning.accepted-orders";

    public const string SaveName = "planning.save-proposals";
    public const string AcceptName = "planning.accept-proposals";
    public const string DiscardName = "planning.discard-proposals";

    // ---- actors (G-APP) --------------------------------------------------------------------------------------------------

    /// <summary>Person P: the kit's default context (a person with every scope in process).</summary>
    public static CommandContext P => TestContexts.Default;

    /// <summary>Agent G acting for P.</summary>
    public static CommandContext G => TestContexts.AgentForUser;

    /// <summary>The integration principal <c>acme-aps</c> (actor kind agent, acting for no person).</summary>
    public static CommandContext AcmeAps => TestContexts.Default with { Actor = new Actor("acme-aps", ActorKind.Agent), OnBehalfOf = null };

    /// <summary>P with the reason <paramref name="reason"/> (a <c>[RequiresReason]</c> command takes it from the provenance).</summary>
    public static CommandContext PWithReason(string reason) => TestContexts.Default with { Provenance = new Provenance(reason) };

    public static TenantId Tenant => TestContexts.Default.Tenant;

    // ---- streams and derived ids ---------------------------------------------------------------------------------------------

    public static StreamId SetStream(string setId, CompanyId? company = null) =>
        StreamId.For(SetCategory, (company ?? Company).Value.ToString("D") + ":" + setId);

    public static StreamId AcceptanceStream(string location = Plant, CompanyId? company = null) =>
        StreamId.For(AcceptanceCategory, (company ?? Company).Value.ToString("D") + ":" + location);

    /// <summary>The version of <c>planning-acceptance/{company}:{location}</c> (0 before the first acceptance there).</summary>
    public static long AcceptanceVersion(InMemoryKernel kernel, string location = Plant) => kernel.Load(AcceptanceStream(location)).Version;

    /// <summary>The follow-up id of a production proposal, computed independently of the implementation (spec "The follow-ups").</summary>
    public static Guid ProductionFollowUp(string setId, string proposalId) =>
        DerivedIds.For(Tenant, "planning-accept", Company.Value.ToString("D"), setId, "production", proposalId);

    /// <summary>The follow-up id of a vendor group: vendor id <c>D</c>, the ISO currency, the order date <c>yyyy-MM-dd</c>.</summary>
    public static Guid PurchaseFollowUp(string setId, Guid vendor, string currency, DateOnly orderDate) =>
        DerivedIds.For(Tenant, "planning-accept", Company.Value.ToString("D"), setId, "purchase", vendor.ToString("D"), currency, orderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    // ---- proposals: from a read, and by hand --------------------------------------------------------------------------------

    public static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// A proposal row of <c>planning.proposals</c> (wire JSON) as the input the web's <i>Save proposals</i> sends: a purchase
    /// with its vendor, quantity, price, currency and order date; a production proposal with its alternative, start date
    /// and quantity, or its batches (a co-product BOM), and each cut with its batches and its one source.
    /// </summary>
    public static ProposalInput ToInput(JsonObject row)
    {
        var id = Txt(row, "id");
        var item = Txt(row, "itemNo");
        var due = Date(Txt(row, "dueDate"));
        if (Txt(row, "kind") == "purchase")
        {
            return new ProposalInput(
                id,
                ProposalKind.Purchase,
                item,
                due,
                Quantity: Num(row, "quantity"),
                OrderDate: Date(Txt(row, "orderDate")),
                VendorId: Opt(row, "vendorId") is { Length: > 0 } vendor ? Guid.Parse(vendor, CultureInfo.InvariantCulture) : null,
                UnitPrice: NumOpt(row, "unitPrice"),
                Currency: Opt(row, "currency"));
        }

        var batches = NumOpt(row, "batches");
        var cuts = Cuts(row);
        return new ProposalInput(
            id,
            ProposalKind.Production,
            item,
            due,
            Quantity: batches is null ? Num(row, "quantity") : null,
            Batches: batches,
            StartDate: Date(Txt(row, "startDate")),
            BomAlternative: Opt(row, "alternative"),
            Cuts: cuts.Length == 0 ? null : [.. cuts.Select(ToCut)]);
    }

    private static ProposalCutInput ToCut(JsonObject cut) =>
        new(
            Num(cut, "batches"),
            Lot: Opt(cut, "lot") is { Length: > 0 } lot ? lot : null,
            Receipt: Opt(cut, "orderNo") is { Length: > 0 } order ? new CutReceipt(order, (int)(NumOpt(cut, "lineNo") ?? 0m)) : null,
            PurchaseProposal: Opt(cut, "proposalId") is { Length: > 0 } proposal ? proposal : null);

    /// <summary>A production proposal by hand: <paramref name="batches"/> for a co-product BOM, else <paramref name="quantity"/>.</summary>
    public static ProposalInput Production(string id, string item, string alternative, DateOnly start, DateOnly due, decimal? quantity = null, decimal? batches = null, params ProposalCutInput[] cuts) =>
        new(id, ProposalKind.Production, item, due, Quantity: quantity, Batches: batches, StartDate: start, BomAlternative: alternative, Cuts: cuts.Length == 0 ? null : cuts);

    /// <summary>A cut proposal by hand: its batches are the sum of its cuts' batches.</summary>
    public static ProposalInput CutProposal(string id, string alternative, DateOnly start, DateOnly due, params ProposalCutInput[] cuts) =>
        Production(id, Blank, alternative, start, due, batches: cuts.Sum(c => c.Batches), cuts: cuts);

    public static ProposalCutInput LotCut(string lot, decimal batches) => new(batches, Lot: lot);

    public static ProposalCutInput PurchaseCut(string proposal, decimal batches) => new(batches, PurchaseProposal: proposal);

    public static ProposalCutInput ReceiptCut(string order, int line, decimal batches) => new(batches, Receipt: new CutReceipt(order, line));

    /// <summary>A purchase proposal by hand; <paramref name="vendor"/> null is a proposal without a vendor.</summary>
    public static ProposalInput Purchase(string id, string item, Guid? vendor, decimal quantity, DateOnly order, DateOnly due, decimal? price = null, string? currency = null) =>
        new(id, ProposalKind.Purchase, item, due, Quantity: quantity, OrderDate: order, VendorId: vendor, UnitPrice: price, Currency: currency);

    /// <summary>MRP51's P-1: DOOR 4, alternative 1, start 12 Dec, due 14 Dec.</summary>
    public static ProposalInput DoorP1(string id = "P-1") => Production(id, Door, "1", Dec(12), Dec(14), quantity: 4m);

    /// <summary>MRP51's P-2: BLANK B from remnant K-23, 2 batches, start 8 Dec, due 9 Dec.</summary>
    public static ProposalInput BlankBFromK23(string id = "P-2") => CutProposal(id, "B", Dec(8), Dec(9), LotCut("K-23", 2m));

    /// <summary>MRP71's plan, made by an agent: P-1 DOOR 4 (as MRP51) and P-2 BLANK A with a cut of K-21, 3 batches, start 8 Dec, due 9 Dec.</summary>
    public static ProposalInput[] Mrp71Proposals() => [DoorP1(), CutProposal("P-2", "A", Dec(8), Dec(9), LotCut("K-21", 3m))];

    public static SaveProposals Save(
        IReadOnlyList<ProposalInput> proposals,
        string? setId = null,
        string? basis = null,
        ProposalScope? scope = null,
        string location = Plant,
        DateOnly? asOf = null,
        string? source = null,
        string? externalRef = null,
        string? note = null) =>
        new(Id(), location, asOf ?? AsOf, proposals, setId, scope, basis, note, source, externalRef);

    /// <summary>Every proposal row of <c>planning.proposals</c> for <paramref name="items"/> (every page) and their basis.</summary>
    public static async Task<(JsonObject[] Rows, string Basis)> ReadProposalsAsync(InMemoryKernel kernel, string items, DateOnly? asOf = null)
    {
        var (rows, _) = await QueryAllAsync(kernel, PlanningReadNames.Proposals, Filters(items, asOf ?? AsOf));
        Assert.NotEmpty(rows);
        var basis = Txt(rows[0], "basis");
        Assert.All(rows, r => Assert.Equal(basis, Txt(r, "basis")));
        return ([.. rows], basis);
    }

    /// <summary>
    /// MRP70's command: the proposals and basis of <c>planning.proposals?itemNo=DOOR&amp;locationCode=PLANT&amp;asOf=2026-12-07</c>
    /// (every page), with <paramref name="setId"/>, PLANT, 7 Dec and the scope {[DOOR], 90}.
    /// </summary>
    public static async Task<(SaveProposals Command, JsonObject[] Rows)> SaveFromReadAsync(InMemoryKernel kernel, string? setId = "S1", string items = Door, DateOnly? asOf = null)
    {
        var (rows, basis) = await ReadProposalsAsync(kernel, items, asOf);
        var command = Save([.. rows.Select(ToInput)], setId, basis, new ProposalScope(items.Split(','), 90), asOf: asOf);
        return (command, rows);
    }

    // ---- running: simulate first, then execute -----------------------------------------------------------------------------

    /// <summary>What a simulation must leave as it was: the log, the states, the PLN, MO and PO series.</summary>
    public static string Footprint(InMemoryKernel kernel) =>
        Json(new
        {
            log = kernel.Log.Count,
            states = kernel.Streams().Count,
            series = new[] { PlnSeries, MoSeries, "PO" }.Select(s => kernel.LastSequence(Company, s)).ToArray(),
        });

    /// <summary>What simulate and execute must agree on: each step's command, events, numbers, errors and warnings.</summary>
    public static string Outcome(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = ContractNameAttribute.Of(s.Command.GetType()),
        commandJson = s.Command,
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        numbers = s.Numbers.Select(n => n.Value),
        errors = s.Errors,
        warnings = s.Warnings,
    }));

    /// <summary>Simulates <paramref name="command"/> (which must write nothing), then executes it; both must agree. Returns both.</summary>
    public static (ExecutionResult Simulated, ExecutionResult Executed) SimulateThenExecute(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var before = Footprint(kernel);
        var simulated = kernel.Simulate(context ?? P, CommandPlan.Of(command));
        Assert.Equal(before, Footprint(kernel));
        var executed = kernel.Execute(context ?? P, CommandPlan.Of(command));
        Assert.Equal(Outcome(simulated), Outcome(executed));
        return (simulated, executed);
    }

    /// <summary>Simulates then executes; the plan must commit.</summary>
    public static ExecutionResult Commit(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var (_, executed) = SimulateThenExecute(kernel, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        return executed;
    }

    /// <summary>Simulates then executes; the plan must be refused, write nothing and draw no number, and give the simulation's errors.</summary>
    public static ExecutionResult Refused(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var before = Footprint(kernel);
        var (_, executed) = SimulateThenExecute(kernel, command, context);
        Assert.False(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must be refused, but it committed.");
        Assert.NotEmpty(executed.Errors);
        Assert.Equal(before, Footprint(kernel));
        return executed;
    }

    /// <summary>The error with <paramref name="code"/> on <paramref name="field"/>; fails with every error when there is none.</summary>
    public static TypedError ErrorOn(ExecutionResult result, string code, string? field)
    {
        var error = result.Errors.FirstOrDefault(e => e.Code == code && e.Field == field);
        Assert.True(error is not null, $"Expected {code} on {field ?? "(no field)"}, got {string.Join("; ", result.Errors.Select(ErrorText))}");
        return error;
    }

    /// <summary>An arg as a number (args are invariant text without trailing zeros, PXE4; compared by value here).</summary>
    public static decimal ArgNum(TypedError error, string name)
    {
        var text = error.Args?.GetValueOrDefault(name);
        Assert.True(text is not null, $"{ErrorText(error)} has no arg '{name}'.");
        Assert.True(decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value), $"{ErrorText(error)}: arg '{name}' is not a number.");
        return value;
    }

    public static string? ArgText(TypedError error, string name) => error.Args?.GetValueOrDefault(name);

    public static ExecutionResult Accept(InMemoryKernel kernel, string setId, IReadOnlyList<string>? ids = null, CommandContext? context = null) =>
        Commit(kernel, new AcceptProposals(Id(), setId, ids), context ?? P);

    public static T[] EventsOf<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    public static T[] LogOf<T>(InMemoryKernel kernel)
        where T : Event => [.. kernel.Log.Select(e => e.Event).OfType<T>()];

    /// <summary>The MO numbers an acceptance drew, in step order.</summary>
    public static string[] OrderNumbers(ExecutionResult result, string series = MoSeries) =>
        [.. result.Numbers.Where(n => n.Series == series).Select(n => n.Value)];

    // ---- texts of the follow-ups ----------------------------------------------------------------------------------------------

    /// <summary>A production create-order as "id ITEM LOCATION alt=A q=Q batches=B start … due … lots=[line lot q] ref=…".</summary>
    public static string CreateText(CreateProductionOrder c) =>
        $"{c.CommandId:D} {c.ItemNo} {c.LocationCode} alt={c.BomAlternative} q={N(c.Quantity)} batches={(c.Batches is { } b ? N(b) : "-")} "
        + $"start {Iso(c.StartDate)} due {(c.DueDate is { } d ? Iso(d) : "-")} lots=[{string.Join(", ", (c.PlannedLots ?? []).Select(l => $"{l.ComponentLineNo} {l.Lot} {N(l.Quantity)}"))}] ref={c.SourceRef}";

    /// <summary>A purchase create-order as "id VENDOR CURRENCY yyyy-MM-dd LOCATION ref=… [ITEM q price expected, …]".</summary>
    public static string CreateText(CreatePurchaseOrder c) =>
        $"{c.CommandId:D} {c.VendorId:D} {c.Currency} {Iso(c.OrderDate)} {c.LocationCode} ref={c.SourceRef} ["
        + string.Join(", ", c.Lines.Select(l => $"{l.ItemNo} {N(l.Quantity)} {(l.UnitPrice is { } p ? N(p) : "-")} {(l.ExpectedDate is { } e ? Iso(e) : "-")}")) + "]";

    public static string StepText(StepResult step) => step.Command switch
    {
        CreateProductionOrder p => "production " + CreateText(p),
        CreatePurchaseOrder o => "purchase " + CreateText(o),
        var other => ContractNameAttribute.Of(other.GetType()) ?? other.GetType().Name,
    };

    public static string ExpectedProduction(Guid id, string item, string alternative, decimal quantity, decimal? batches, DateOnly start, DateOnly due, string sourceRef, params (int Line, string Lot, decimal Quantity)[] lots) =>
        $"production {id:D} {item} {Plant} alt={alternative} q={N(quantity)} batches={(batches is { } b ? N(b) : "-")} start {Iso(start)} due {Iso(due)} "
        + $"lots=[{string.Join(", ", lots.Select(l => $"{l.Line} {l.Lot} {N(l.Quantity)}"))}] ref={sourceRef}";

    public static string ExpectedPurchase(Guid id, Guid vendor, string currency, DateOnly order, string sourceRef, params (string Item, decimal Quantity, decimal Price, DateOnly Expected)[] lines) =>
        $"purchase {id:D} {vendor:D} {currency} {Iso(order)} {Plant} ref={sourceRef} [" + string.Join(", ", lines.Select(l => $"{l.Item} {N(l.Quantity)} {N(l.Price)} {Iso(l.Expected)}")) + "]";

    // ---- reading the set record, the list and the read model --------------------------------------------------------------

    /// <summary>The <c>planning-proposal-set</c> record of <paramref name="setId"/> as wire JSON, or null when the record read finds none.</summary>
    public static async Task<JsonObject?> SetRecordAsync(InMemoryKernel kernel, string setId, ReadScope? scope = null)
    {
        var record = kernel.Catalog.RecordReads.SingleOrDefault(r => r.Entity == SetEntity)
            ?? throw new Xunit.Sdk.XunitException($"Planning must register the record read '{SetEntity}' (planning.md P3, The set record).");
        var snapshot = await record.Read(scope ?? ScopeOf(kernel, AsOf), setId, PlanningKit.Ct);
        return snapshot is null ? null : WireJson(snapshot.Values);
    }

    /// <summary>The set record, which must exist.</summary>
    public static async Task<JsonObject> SetAsync(InMemoryKernel kernel, string setId, ReadScope? scope = null) =>
        await SetRecordAsync(kernel, setId, scope) ?? throw new Xunit.Sdk.XunitException($"No set record '{setId}'.");

    /// <summary>The record's warnings as "code field {name=value, …}".</summary>
    public static string[] RecordWarnings(JsonObject record) => [.. Arr(record, "warnings").Select(WarningText)];

    /// <summary>The record's proposals as "id status".</summary>
    public static string[] ProposalStatuses(JsonObject record) => [.. Arr(record, "proposals").Select(p => $"{Txt(p, "id")} {Txt(p, "status")}")];

    /// <summary>The record's created orders as "commandId kind [ids] orderNo" (orderNo "-" while being recorded).</summary>
    public static string[] CreatedOrders(JsonObject record) =>
        [.. Arr(record, "createdOrders").Select(o => $"{Txt(o, "commandId")} {Txt(o, "kind")} [{string.Join(",", StringsOf(o, "proposalIds"))}] {Opt(o, "orderNo") ?? "-"}")];

    private static string[] StringsOf(JsonObject row, string member) =>
        row[member] is JsonArray a ? [.. a.Select(n => n!.GetValue<string>())] : [];

    /// <summary>The rows of <c>planning.proposal-set-list</c> under <paramref name="filters"/>, as wire JSON.</summary>
    public static async Task<JsonObject[]> SetListAsync(InMemoryKernel kernel, params (string Key, string Value)[] filters)
    {
        var query = QueryOf(kernel, SetList);
        var page = await query.Read(ScopeOf(kernel, AsOf), new QueryRequest(filters.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal), null, 100), PlanningKit.Ct);
        return [.. page.Rows.Select(WireJson)];
    }

    /// <summary>The row of <c>planning.accepted-orders</c> keyed by the follow-up id (<c>D</c> format), or null.</summary>
    public static Task<AcceptedOrderRow?> AcceptedOrderAsync(InMemoryKernel kernel, Guid followUp) =>
        kernel.GetAsync<AcceptedOrderRow>(AcceptedOrdersModel, followUp.ToString("D"), PlanningKit.Ct);

    public static string AcceptedText(AcceptedOrderRow? row) =>
        row is null ? "none" : $"{row.SetId} {row.Kind} [{string.Join(",", row.ProposalIds)}] {row.OrderNo ?? "-"}";

    /// <summary>A JSON value with every number written as <see cref="PlanningKit.N"/> (so 6 and 6.000000 compare equal).</summary>
    public static string Canon(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject o => "{" + string.Join(",", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ":" + Canon(p.Value))) + "}",
        JsonArray a => "[" + string.Join(",", a.Select(Canon)) + "]",
        JsonValue v when v.TryGetValue<decimal>(out var d) && v.GetValueKind() == System.Text.Json.JsonValueKind.Number => N(d),
        _ => node.ToJsonString(),
    };

    // ---- worlds ----------------------------------------------------------------------------------------------------------------

    /// <summary>MRP51: G-PLAN with G-PATTERNS, then <paramref name="more"/>.</summary>
    public static (InMemoryKernel Kernel, GPlanDocs Docs) Mrp51(GPlanOptions? options = null, params Command[] more) => GPlanCut(options, more);

    /// <summary>MRP70: MRP51 and S1 saved by agent G from the read (PLN-1).</summary>
    public static async Task<(InMemoryKernel Kernel, GPlanDocs Docs, SaveProposals Save, JsonObject[] Rows)> Mrp70Async(GPlanOptions? options = null, params Command[] more)
    {
        var (k, d) = Mrp51(options, more);
        var (save, rows) = await SaveFromReadAsync(k);
        Commit(k, save, G);
        return (k, d, save, rows);
    }

    /// <summary>MRP54's givens: master data, G-PATTERNS, G-SOURCING, no stock or orders; SO-5 BLANK 10 requested 11 Jan 2027.</summary>
    public static (InMemoryKernel Kernel, string So5) Mrp54()
    {
        var k = BaseKernel([.. GPlanParameters(), .. GSourcing(), .. GPatterns()]);
        return (k, ReleasedSale(k, Blank, 10m, new DateOnly(2027, 1, 11)));
    }
}
