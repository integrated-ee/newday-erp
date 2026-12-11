// The planning views as the server registers them (PlanningViews.All in src/NewDay.Modules.Planning/PlanningModule.cs,
// GET /views of the host), unchanged: Manufacturing entries 36, 37 (with its Save proposals list action), 38, 90, 91, 92
// and the planning forms (Save proposals lists its proposals in the simulation panel) (spec planning "Web and MCP", MRP80, MRP84, MRP87).
import type { ViewDefinition } from "../src/views/viewDefinition.ts";

const section = { id: "manufacturing", title: { en: "Manufacturing", et: "Tootmine" }, order: 27 };
const filters = (...fields: string[]) => fields.map((field) => ({ field }));

const planGrid = (query: string, navOrder: number, en: string, et: string): ViewDefinition => ({
  id: query,
  version: 1,
  kind: "grid",
  title: { en, et },
  query,
  section,
  navOrder,
  filters: filters("itemNo", "locationCode", "asOf"),
  create: false,
});

const setupGrid = (query: string, navOrder: number, en: string, et: string, create: string, ...by: string[]): ViewDefinition => ({
  id: query,
  version: 1,
  kind: "grid",
  title: { en, et },
  query,
  section,
  navOrder,
  scope: "planning.setup",
  filters: filters(...by),
  create: { view: create },
});

const form = (command: string, en: string, et: string, today?: string): ViewDefinition => ({
  id: command,
  version: 1,
  kind: "form",
  title: { en, et },
  command,
  ...(today ? { defaults: { [today]: "$today" } } : {}),
});

export const PLANNING_VIEWS: ViewDefinition[] = [
  planGrid("planning.requirements", 36, "Material requirements", "Materjalivajadus"),
  {
    ...planGrid("planning.proposals", 37, "Planned orders", "Planeeritud tellimused"),
    listActions: [
      {
        command: "planning.save-proposals",
        label: { en: "Save proposals", et: "Salvesta ettepanekud" },
        prefill: {
          locationCode: "$filter.locationCode",
          asOf: "$first.asOf",
          scope: { itemNo: "$filterList.itemNo", horizonDays: "$first.horizonDays" },
          basis: "$first.basis",
          proposals: {
            $each: "$rows",
            map: {
              id: "$.id",
              kind: "$.kind",
              itemNo: "$.itemNo",
              dueDate: "$.dueDate",
              quantity: "$.quantity",
              batches: "$.batches",
              startDate: "$.startDate",
              orderDate: "$.orderDate",
              bomAlternative: "$.alternative",
              vendorId: "$.vendorId",
              // No unitPrice: the save defaults a purchase price from the sourcing (price-rules decision 14, #549).
              currency: "$.currency",
              // C1 (#610): a change proposal keeps the order it changes, at the version and quantity the plan read.
              changesOrder: "$.changesOrder",
              changesLine: "$.changesLine",
              orderVersion: "$.orderVersion",
              quantityBefore: "$.quantityBefore",
              cuts: {
                $each: "$.cuts",
                map: {
                  batches: "$.batches",
                  lot: "$.lot",
                  receipt: { orderNo: "$.orderNo", lineNo: "$.lineNo" },
                  purchaseProposal: "$.proposalId",
                },
              },
            },
          },
        },
      },
    ],
  },
  {
    id: "planning.proposal-set-list",
    version: 1,
    kind: "grid",
    title: { en: "Planning proposals", et: "Planeerimise ettepanekud" },
    query: "planning.proposal-set-list",
    section,
    navOrder: 38,
    filters: filters("status", "locationCode", "origin"),
    create: false,
  },
  setupGrid("planning.item-parameter-list", 90, "Planning setup", "Planeerimise seadistus", "planning.set-item-parameters", "itemNo", "locationCode"),
  setupGrid("planning.sourcing-list", 91, "Sourcing", "Hankeallikad", "planning.set-sourcing", "itemNo", "vendorId"),
  setupGrid("planning.cut-pattern-list", 92, "Cutting patterns", "Lõikemustrid", "planning.set-cut-pattern", "itemNo"),
  form("planning.set-item-parameters", "Set planning parameters", "Määra planeerimise parameetrid"),
  form("planning.set-sourcing", "Set sourcing", "Määra hankeallikas", "validFrom"),
  form("planning.set-cut-pattern", "Set cutting pattern", "Määra lõikemuster"),
  {
    ...form("planning.save-proposals", "Save proposals", "Salvesta ettepanekud"),
    previewLists: [
      {
        label: { en: "Proposals", et: "Ettepanekud" },
        event: "planning.proposals-saved",
        field: "proposals",
        columns: [
          { field: "id", label: { en: "Proposal", et: "Ettepanek" } },
          { field: "kind", label: { en: "Kind", et: "Liik" } },
          { field: "itemNo", label: { en: "Item", et: "Kaup" } },
          { field: "startDate", label: { en: "Start date", et: "Alguskuupäev" } },
          { field: "dueDate", label: { en: "Due date", et: "Tähtaeg" } },
          { field: "quantity", label: { en: "Quantity", et: "Kogus" } },
          { field: "batches", label: { en: "Batches", et: "Partiide arv" } },
          { field: "changesOrder", label: { en: "Changes order", et: "Muudab tellimust" } },
          { field: "changesLine", label: { en: "Order line", et: "Tellimuse rida" } },
          { field: "quantityBefore", label: { en: "Quantity before", et: "Kogus enne" } },
        ],
      },
    ],
  },
  form("planning.accept-proposals", "Accept proposals", "Kinnita ettepanekud"),
  form("planning.discard-proposals", "Discard proposals", "Loobu ettepanekutest"),
];
