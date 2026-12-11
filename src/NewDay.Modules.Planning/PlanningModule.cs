using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Planning;

/// <summary>
/// The Planning module (<c>planning</c>, docs/specs/planning.md increment P1): the item planning parameters and sourcing
/// records, the plan reads <c>planning.requirements</c>, <c>planning.proposals</c> and <c>planning.plan</c> (computed per
/// read from committed state, never stored), the two record lists, the cut pattern record and list (P2), the Manufacturing entries 36, 37, 90, 91 and 92, and the agent
/// read tool <c>planning_plan</c>. Country-neutral; deterministic (no clock: a read's today is its scope's).
/// </summary>
public sealed class PlanningModule : IHostedModule
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "planning";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(
            null,
            "Planning",
            "Planeerimine",
            "Material requirements planning: what each demand needs, what covers it, and the production and purchase orders to propose.",
            "Materjalivajaduse planeerimine: mida iga vajadus nõuab, mis selle katab ning milliseid tootmis- ja ostutellimusi esitada."));
        builder
            .Record<ItemPlanningParametersState>(PlanningStreams.ItemCategory)
            .Record<SourcingState>(PlanningStreams.SourcingCategory)
            .Record<CutPatternState>(PlanningStreams.CutPatternCategory)
            .Handle<SetItemPlanningParameters>(PlanningHandlers.SetItemParameters)
            .Handle<SetSourcing>(PlanningHandlers.SetSourcing)
            .Handle<SetCutPattern>(PlanningHandlers.SetCutPattern)
            .ListIndex<ItemPlanningParametersState>(PlanningReads.ParameterIndex, PlanningStreams.ItemCategory, PlanningReads.ParameterEntries)
            .ListIndex<SourcingState>(PlanningReads.SourcingIndex, PlanningStreams.SourcingCategory, PlanningReads.SourcingEntries)
            .ListIndex<CutPatternState>(PlanningReads.CutPatternIndex, PlanningStreams.CutPatternCategory, PlanningReads.CutPatternEntries)
            .Query(QueryDefinition.For<RequirementRow>(PlanningReadNames.Requirements, "item", PlanningReads.RequirementsAsync).WithOpenField("itemNo"))
            .Query(QueryDefinition.For<ProposalRow>(PlanningReadNames.Proposals, "item", PlanningReads.ProposalsAsync))
            .Query(QueryDefinition.For<PlanRow>(PlanningReadNames.Plan, "item", PlanningReads.PlanRowAsync))
            .Query(QueryDefinition.For<ItemPlanningParameterListRow>(PlanningReadNames.ItemParameterList, PlanningReadNames.ItemParameters, PlanningReads.ParameterListAsync))
            .Query(QueryDefinition.For<SourcingListRow>(PlanningReadNames.SourcingList, PlanningReadNames.Sourcing, PlanningReads.SourcingListAsync))
            .Query(QueryDefinition.For<CutPatternListRow>(PlanningReadNames.CutPatternList, PlanningReadNames.CutPattern, PlanningReads.CutPatternListAsync));

        // P3 and X2 (docs/specs/planning.md "Proposal sets and acceptance (P3)", planning-extensions X2): proposal sets,
        // their acceptance and its follow-ups, the created orders, the set list and record, the scheduled save.
        builder
            .RecordDirectory(PlanningStreams.CutPatternDirectoryCategory, PlanningStreams.CutPatternCategory, PlanningStreams.CompanyPart)
            .Event<ProposalsSaved>()
            .Event<ProposalsAccepted>()
            .Event<AcceptanceRecorded>()
            .Event<ProposalsDiscarded>()
            .Projection<ProposalSetState>(PlanningStreams.ProposalSetCategory, ProposalSetState.Apply)
            .Projection<AcceptanceState>(PlanningStreams.AcceptanceCategory, AcceptanceState.Apply)
            .Handle<SaveProposals>(ProposalHandlers.Save)
            .Handle<AcceptProposals>(ProposalHandlers.Accept)
            .Handle<DiscardProposals>(ProposalHandlers.Discard)
            .React(new AcceptanceReactor())
            .ReadModel<AcceptedOrderRow>(PlanningReadNames.AcceptedOrders, AcceptedOrders.Version, AcceptedOrders.Apply)
            .SyncProjection<AcceptanceOrdersState>(PlanningStreams.AcceptanceOrdersCategory, AcceptanceOrders.Events, AcceptanceOrders.Key, AcceptanceOrders.Apply)
            .ListIndex<ProposalSetState>(ProposalReads.SetIndex, PlanningStreams.ProposalSetCategory, ProposalReads.SetEntries)
            .Query(QueryDefinition.For<ProposalSetListRow>(PlanningReadNames.ProposalSetList, PlanningReadNames.ProposalSet, ProposalReads.SetListAsync))
            .RecordRead(ProposalReads.Record())
            .ScheduledInput<SaveProposals>("asOf", "proposals", "basis")
            .Provide(PlanningSlots.Registered, new RegisteredProvider());
        // The six planning decision rules (docs/specs/planning-extensions.md X1, X3 and C1, ADR 0041): each built-in rule is the
        // planner's code before X1; a company may bind any of them to an installed provider (rule-binding.set).
        builder
            .DecisionRule(
                PlanningRules.Sourcing,
                ModuleTexts.Of("Purchase vendor choice", "Hankija valik ostul"),
                ModuleTexts.Of(
                    "Cheapest on-time vendor; if none is on time, the earliest arrival.",
                    "Odavaim õigeaegne hankija; kui ükski pole õigeaegne, siis varaseim saabumine."))
            .DecisionRule(
                PlanningRules.Demands,
                ModuleTexts.Of("Demand priority", "Vajaduste järjekord"),
                ModuleTexts.Of(
                    "Demands by date; on one date production components, sales lines, planned components, then safety stock, by document number and line.",
                    "Vajadused kuupäeva järgi; samal kuupäeval tootmiskomponendid, müügiread, planeeritud komponendid ja siis kindlustusvaru, dokumendi numbri ja rea järgi."))
            .DecisionRule(
                PlanningRules.Supplies,
                ModuleTexts.Of("Stock and receipt order", "Varude ja laekumiste järjekord"),
                ModuleTexts.Of(
                    "Stock first, the lots that expire soonest first, then receipts by date.",
                    "Esmalt laovaru, enne kõige varem aeguvad partiid, siis laekumised kuupäeva järgi."))
            .DecisionRule(
                PlanningRules.LotSizing,
                ModuleTexts.Of("Order quantity (lot size)", "Tellimiskogus (partii suurus)"),
                ModuleTexts.Of(
                    "What the proposal serves, raised to the minimum (for a purchase the larger of the item's and the vendor's) and a whole order multiple; whole batches for a co-product BOM.",
                    "Ettepaneku kaetav kogus, tõstetud miinimumini (ostul kauba ja tarnija miinimumist suurem) ja tellimuse kordsuseni; kaaskoosluse puhul täispartiid."))
            .DecisionRule(
                PlanningRules.CutCandidates,
                ModuleTexts.Of("Coil choice for cutting", "Rulli valik lõikamisel"),
                ModuleTexts.Of(
                    "Remnants first, then opened and new coils, then incoming material; within each the lowest cost per unit, then the shortest coil. New supply: the cheapest on time.",
                    "Esmalt jäägid, siis avatud ja uued rullid, siis saabuv materjal; igas grupis madalaim ühiku kulu, siis lühim rull. Uus varu: odavaim õigeaegne."))
            .DecisionRule(
                PlanningRules.DraftOrderJoins,
                ModuleTexts.Of("Joining draft orders", "Mustandtellimustega liitmine"),
                ModuleTexts.Of(
                    "For an item that changes draft orders: the latest draft order a planning acceptance created that is due within the batching window before the need.",
                    "Kaubal, mis muudab mustandtellimusi: viimane planeerimise kinnitusega loodud mustandtellimus, mille tähtaeg on koondamise aknas enne vajadust."));
        // Price rules (docs/specs/price-rules.md): a named provider of Orders' purchase.price that a company may bind.
        builder.Rule(OrderSlots.PurchasePrice, SourcingPriceProvider.Definition, new SourcingPriceProvider());
        foreach (var view in PlanningViews.All)
        {
            builder.View(view);
        }

        builder.Endpoint(PlanningEndpoints.Plan);
    }

    private sealed class RegisteredProvider : IChainedProvider<CompanyId, bool>
    {
        public bool Provide(CompanyId request, bool previous, IReadContext reads) => true;
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // The plan reads use the host's kernel; no services of their own.
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => routes.MapContract(PlanningEndpoints.Plan, (Delegate)PlanningEndpoints.PlanAsync);
}

/// <summary>The provider slots of Planning.</summary>
public static class PlanningSlots
{
    /// <summary>
    /// True when the planning module is part of the system: it answers true, the default is false. A country pack skips its
    /// planning setup steps (the series <c>PLN</c>) without it; the pack names the slot by its name only.
    /// </summary>
    public static readonly ProviderSlot<CompanyId, bool> Registered =
        ProviderSlot.Chained<CompanyId, bool>("planning.registered", _ => false);
}

/// <summary>The query parameters of <c>GET /planning/plan</c> (the agent tool <c>planning_plan</c>).</summary>
/// <param name="ItemNo">The top items, comma-separated (1–20).</param>
/// <param name="LocationCode">The location planned.</param>
/// <param name="AsOf">The planning date; the company's today when left out.</param>
/// <param name="HorizonDays">The horizon in days, 1–366; 90 when left out.</param>
public sealed record PlanQuery(
    [Hint("en", "The top items to plan, comma-separated, 1 to 20 (e.g. DOOR,FRAME).")] string ItemNo,
    [Hint("en", "The location planned.")] string LocationCode,
    [Hint("en", "The planning date, as yyyy-MM-dd; the company's today when left out.")] DateOnly? AsOf,
    [Hint("en", "The horizon in days, 1 to 366; 90 when left out.")] int? HorizonDays);

/// <summary>The module's route: the plan's header as the agent read tool <c>planning_plan</c> (erratum PE13).</summary>
internal static class PlanningEndpoints
{
    /// <summary>
    /// <c>GET /planning/plan</c>: the one row of <c>planning.plan</c>, as <c>GET /queries/planning.plan</c> answers it. A
    /// member read (<c>home.read</c>), as every member reads a query of the company.
    /// </summary>
    public static readonly EndpointContract Plan = new(
        "GET",
        "/planning/plan",
        "planning_plan",
        "Material plan",
        "The material plan of up to 20 items at a location: its scope (the items and their BOM levels), the planning date and horizon, the plan's status (covered, proposed, late or uncovered: the worst of its requirements), its warnings and its basis. Read the requirements and the proposed orders with the queries planning.requirements and planning.proposals under the same arguments; their rows carry the same basis.",
        null,
        typeof(PlanRow[]),
        "One row: the plan's header.",
        [],
        [
            new EndpointRefusal(
                400,
                "The arguments are refused (query.parameter-required, query.parameter-invalid, item.not-found, location.not-found, planning.cycle-in-scope, planning.scope-too-large), or the plan is refused (planning.amount-out-of-range, or a company decision rule's kernel.rule-provider-missing, kernel.rule-provider-failed, kernel.rule-result-invalid, kernel.rule-reads-exceeded)."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller has no membership ({AccessErrorCodes.NoMembership}) or no role in the company ({AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(500, $"The read would exceed the row cap ({ContractErrorCodes.ReadTooManyRows})."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.ReadUnavailable})."),
        ])
    {
        Query = typeof(PlanQuery),
        Operation = MemberOperations.HomeRead,
        AgentReadable = true,
    };

    /// <summary>Answers the route: the caller's read access, then the plan row; a refusal is 400 as on <c>/queries/{name}</c>.</summary>
    public static async Task<IResult> PlanAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is not { } scope)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, "Reading is not available on this server: no kernel is configured.", rule: "kernel-installed"));
        }

        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in new[] { "itemNo", "locationCode", "asOf", "horizonDays" })
        {
            if (http.Request.Query.TryGetValue(name, out var values) && values.Count > 0 && values[^1] is { } value)
            {
                filters[name] = value;
            }
        }

        try
        {
            var page = await PlanningReads.PlanRowAsync(scope, new QueryRequest(filters, null, 1), http.RequestAborted).ConfigureAwait(false);
            return Results.Json(page.Rows.Cast<PlanRow>().ToArray(), ContractJson.Options);
        }
        catch (QueryRefusedException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, e.Error);
        }
        catch (ReadLimitExceededException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(ContractErrorCodes.ReadTooManyRows, e.Message, rule: "read-row-cap"));
        }
    }
}

/// <summary>The views of P1 (docs/specs/planning.md "Web and MCP", MRP80, PE17, PE24): Manufacturing entries 36, 37, 90, 91 and 92 and the record forms.</summary>
internal static class PlanningViews
{
    private static JsonObject Section() => new()
    {
        ["id"] = "manufacturing",
        ["title"] = new JsonObject { ["en"] = "Manufacturing", ["et"] = "Tootmine" },
        ["order"] = 27,
    };

    private static JsonObject Title(string en, string et) => new() { ["en"] = en, ["et"] = et };

    private static JsonArray Filters(params string[] fields) => new([.. fields.Select(f => (JsonNode)new JsonObject { ["field"] = f })]);

    /// <summary>A plan grid: no scope (every member reads the plan), no New, the item picker, the location picker, and the planning date (#544).</summary>
    private static string PlanGrid(string query, int navOrder, string en, string et) => new JsonObject
    {
        ["id"] = query,
        ["version"] = 1,
        ["kind"] = "grid",
        ["title"] = Title(en, et),
        ["query"] = query,
        ["section"] = Section(),
        ["navOrder"] = navOrder,
        ["filters"] = Filters("itemNo", "locationCode", "asOf"),
        ["create"] = false,
    }.ToJsonString();

    /// <summary>
    /// <i>Planned orders</i> (entry 37) with the list action <i>Save proposals</i> (MRP82, PE47): the form of
    /// <c>planning.save-proposals</c> prefilled from the grid's filters and every page of its rows. Generic list action
    /// metadata (docs/system/components/Web.md "List actions"): each prefill value is <c>$filter.{name}</c> (the filter's
    /// value), <c>$filterList.{name}</c> (the filter's values as a list), <c>$first.{member}</c> (the first row's member),
    /// or an object <c>{ "$each": "$rows", "map": … }</c> whose map takes <c>$.{member}</c> of each row (nested <c>$each</c>
    /// over a member of the row); null members are left out, and an object left empty is left out.
    /// </summary>
    private static string PlannedOrders()
    {
        var view = JsonNode.Parse(PlanGrid(PlanningReadNames.Proposals, 37, "Planned orders", "Planeeritud tellimused"))!.AsObject();
        view["listActions"] = new JsonArray(new JsonObject
        {
            ["command"] = "planning.save-proposals",
            ["label"] = Title("Save proposals", "Salvesta ettepanekud"),
            ["prefill"] = new JsonObject
            {
                ["locationCode"] = "$filter.locationCode",
                ["asOf"] = "$first.asOf",
                ["scope"] = new JsonObject { ["itemNo"] = "$filterList.itemNo", ["horizonDays"] = "$first.horizonDays" },
                ["basis"] = "$first.basis",
                ["proposals"] = new JsonObject
                {
                    ["$each"] = "$rows",
                    ["map"] = new JsonObject
                    {
                        ["id"] = "$.id",
                        ["kind"] = "$.kind",
                        ["itemNo"] = "$.itemNo",
                        ["dueDate"] = "$.dueDate",
                        ["quantity"] = "$.quantity",
                        ["batches"] = "$.batches",
                        ["startDate"] = "$.startDate",
                        ["orderDate"] = "$.orderDate",
                        ["bomAlternative"] = "$.alternative",
                        ["vendorId"] = "$.vendorId",
                        // No unitPrice: a purchase price is the sourcing default, which the save fills and marks
                        // PriceDefaulted, so a bound purchase.price prices it (price-rules decision 14, #549). A price
                        // typed in the form is sent.
                        ["currency"] = "$.currency",
                        // C1 (#610): a change proposal keeps the order it changes, at the version and quantity the plan read.
                        ["changesOrder"] = "$.changesOrder",
                        ["changesLine"] = "$.changesLine",
                        ["orderVersion"] = "$.orderVersion",
                        ["quantityBefore"] = "$.quantityBefore",
                        ["cuts"] = new JsonObject
                        {
                            ["$each"] = "$.cuts",
                            ["map"] = new JsonObject
                            {
                                ["batches"] = "$.batches",
                                ["lot"] = "$.lot",
                                ["receipt"] = new JsonObject { ["orderNo"] = "$.orderNo", ["lineNo"] = "$.lineNo" },
                                ["purchaseProposal"] = "$.proposalId",
                            },
                        },
                    },
                },
            },
        });
        return view.ToJsonString();
    }

    /// <summary><i>Planning proposals</i> (entry 38): the set list, no scope (every member reads it), no New; a row opens the set.</summary>
    private static string ProposalSets() => new JsonObject
    {
        ["id"] = PlanningReadNames.ProposalSetList,
        ["version"] = 1,
        ["kind"] = "grid",
        ["title"] = Title("Planning proposals", "Planeerimise ettepanekud"),
        ["query"] = PlanningReadNames.ProposalSetList,
        ["section"] = Section(),
        ["navOrder"] = 38,
        ["filters"] = Filters("status", "locationCode", "origin"),
        ["create"] = false,
    }.ToJsonString();

    /// <summary>A setup list of the Manufacturing section (scope <c>planning.setup</c>) whose New opens <paramref name="create"/>.</summary>
    private static string SetupGrid(string query, int navOrder, string en, string et, string create, params string[] filters) => new JsonObject
    {
        ["id"] = query,
        ["version"] = 1,
        ["kind"] = "grid",
        ["title"] = Title(en, et),
        ["query"] = query,
        ["section"] = Section(),
        ["navOrder"] = navOrder,
        ["scope"] = PlanningScopes.Setup,
        ["filters"] = Filters(filters),
        ["create"] = new JsonObject { ["view"] = create },
    }.ToJsonString();

    private static string Form(string command, string en, string et, string? today = null)
    {
        var view = new JsonObject
        {
            ["id"] = command,
            ["version"] = 1,
            ["kind"] = "form",
            ["title"] = Title(en, et),
            ["command"] = command,
        };
        if (today is not null)
        {
            view["defaults"] = new JsonObject { [today] = "$today" };
        }

        return view.ToJsonString();
    }

    /// <summary>
    /// <i>Save proposals</i>: its simulation panel lists the proposals the set would keep (MRP82), read from the simulated
    /// <c>planning.proposals-saved</c> event (generic form-view <c>previewLists</c>, docs/system/components/Web.md).
    /// </summary>
    private static string SaveProposalsForm()
    {
        var view = JsonNode.Parse(Form("planning.save-proposals", "Save proposals", "Salvesta ettepanekud"))!.AsObject();
        JsonObject Column(string field, string en, string et) => new() { ["field"] = field, ["label"] = Title(en, et) };
        view["previewLists"] = new JsonArray(new JsonObject
        {
            ["label"] = Title("Proposals", "Ettepanekud"),
            ["event"] = "planning.proposals-saved",
            ["field"] = "proposals",
            ["columns"] = new JsonArray(
                Column("id", "Proposal", "Ettepanek"),
                Column("kind", "Kind", "Liik"),
                Column("itemNo", "Item", "Kaup"),
                Column("startDate", "Start date", "Alguskuupäev"),
                Column("dueDate", "Due date", "Tähtaeg"),
                Column("quantity", "Quantity", "Kogus"),
                Column("batches", "Batches", "Partiide arv"),
                Column("changesOrder", "Changes order", "Muudab tellimust"),
                Column("changesLine", "Order line", "Tellimuse rida"),
                Column("quantityBefore", "Quantity before", "Kogus enne")),
        });
        return view.ToJsonString();
    }

    /// <summary>Every view Planning ships.</summary>
    internal static readonly string[] All =
    [
        PlanGrid(PlanningReadNames.Requirements, 36, "Material requirements", "Materjalivajadus"),
        PlannedOrders(),
        ProposalSets(),
        SetupGrid(PlanningReadNames.ItemParameterList, 90, "Planning setup", "Planeerimise seadistus", "planning.set-item-parameters", "itemNo", "locationCode"),
        SetupGrid(PlanningReadNames.SourcingList, 91, "Sourcing", "Hankeallikad", "planning.set-sourcing", "itemNo", "vendorId"),
        SetupGrid(PlanningReadNames.CutPatternList, 92, "Cutting patterns", "Lõikemustrid", "planning.set-cut-pattern", "itemNo"),
        Form("planning.set-item-parameters", "Set planning parameters", "Määra planeerimise parameetrid"),
        Form("planning.set-sourcing", "Set sourcing", "Määra hankeallikas", "validFrom"),
        Form("planning.set-cut-pattern", "Set cutting pattern", "Määra lõikemuster"),
        SaveProposalsForm(),
        Form("planning.accept-proposals", "Accept proposals", "Kinnita ettepanekud"),
        Form("planning.discard-proposals", "Discard proposals", "Loobu ettepanekutest"),
    ];
}
