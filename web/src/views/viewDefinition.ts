import type { LocalizedText, WidgetType } from '../contracts/types';

/**
 * A view is data, not code (design doc, "How the UI is defined"). Later it is stored with the
 * `ui.define-view` command; until then views ship with the module metadata (GET /views).
 *
 * - `form` views lay out the fields of one command (`command`), optionally as designed sections.
 * - `grid` views show the rows of one query (`query`) with the given columns.
 * - `page` views put an app page in the navigation (spec reports-and-navigation-ui RN62, RN63): `page` names it.
 */
export interface ViewDefinition {
  id: string;
  version: number;
  kind: 'form' | 'grid' | 'page';
  title: LocalizedText;
  /** Form views: the command the form submits. */
  command?: string;
  /**
   * Form views: the command that saves the form's content as a draft (docs/specs/sales-invoice-drafts.md, #350), e.g.
   * `sales.save-invoice-draft`. The form shows *Save draft* when the page gives it that command's metadata (only when the
   * session permits it). Both commands have the members `draftId` and `draftVersion` (`DRAFT_MEMBERS`).
   */
  draft?: string;
  /** Grid views: the query whose rows are shown. */
  query?: string;
  /** Page views: the app page it opens, e.g. `reports` (`/reports`). Spec reports-and-navigation-ui RN63. */
  page?: string;
  /** Grid and page views: the place in its navigation section, lower first (spec reports-and-navigation-ui RN64). */
  navOrder?: number;
  /**
   * Form views: the form takes source documents (spec docs/specs/file-upload.md FU35-FU41): files are uploaded as they
   * are chosen and linked with `attachment.add` to the record the commit made. Only a boolean, only on a form view.
   */
  attachments?: boolean;
  /** Form views: designed sections. Without them the layout algorithm groups the fields. */
  sections?: ViewSection[];
  /** Grid views: columns in order. Without them every query column is shown. */
  columns?: ViewColumn[];
  /**
   * Form views: show a live simulate preview. `journal-lines`: the totals and the journal lines the command
   * would post. `totals`: only the totals, for a command that posts nothing (a quote, CRM open question 10).
   */
  preview?: 'journal-lines' | 'totals';
  /**
   * Form views with a preview: amounts shown above the journal lines, read from the simulate result's
   * events (the first event of type `event`, its data member `field`), e.g. net, VAT and total.
   * The UI computes none of them (ADR 0004 §4).
   */
  totals?: ViewTotal[];
  /**
   * Form views: lists the simulation panel shows under the number, each the rows of a list member of the simulate
   * result's events (the first event of type `event`, its data member `field`), a column per row member, e.g. the
   * proposals *Save proposals* would save (spec planning MRP82). Like `totals`, the UI computes nothing.
   */
  previewLists?: ViewPreviewList[];
  /**
   * Form views: UI hints a designed layout adds to the command's fields, for what the generated
   * metadata does not say yet. Keys are field paths: `postingGroup` or `lines[].taxCategory`.
   * See `ViewFieldHint` and `applyFieldHints` (views/fieldHints.ts).
   */
  fieldHints?: Record<string, ViewFieldHint>;
  /**
   * Grid views: the form view that creates this list's rows (#221), e.g. `{ "view": "sales.invoice" }` on
   * Sales invoices. The list offers it under the form view's title. Without it, a list whose entity has an
   * `<entity>.create` command offers that command (ADR 0009 item 10). `false`: the list offers no New, whatever its
   * entity's commands (spec operations-web "create: false", OW8).
   */
  create?: ViewCreate | false;
  /**
   * Grid views: commands the list offers above its rows, each opening that command's form prefilled from the list's
   * filters and every page of its rows (docs/system/components/Web.md "List actions"; spec planning MRP82, PE47), e.g.
   * *Save proposals* on *Planned orders*. Offered when the session permits the command and the required filters are filled in, also when the list has no rows.
   */
  listActions?: ViewListAction[];
  /**
   * Form views: a query read alongside the form and shown read-only under its fields (production-web.md mechanism 5),
   * e.g. what a costing method change would revalue. `filters` maps the query's declared filters to `$field` (a top-level
   * field of the command; a picked option sends its id) or a literal. Nothing of it is sent with the command.
   */
  queryPreview?: ViewQueryPreview;
  /** Extra palette words per language, e.g. { et: ['arve', 'uus arve'] } (docs/specs/explain-palette-et.md decision 8). */
  keywords?: { et?: string[]; en?: string[] };
  /**
   * Form views: starting values by top-level field name, `$today` (the form's today: the company's zone when
   * known, else the browser's) or a literal (#238, spec form-usability F18–F23). Prefilled values win.
   */
  defaults?: Record<string, string>;
  /**
   * Grid and page views: the navigation section the entry belongs to (spec ui-polish U48), e.g. `{ id: "setup", title:
   * Setup / Seadistus, order: 90 }`. Without it the entry is in the main navigation. Sections are ordered by their
   * `order` (spec reports-and-navigation-ui RN64), ties in the order of their first view.
   */
  section?: ViewNavSection;
  /** Grid and page views: shown in the navigation only to users with this scope (e.g. `setup.admin`, U48). Hiding is not access control. */
  scope?: string;
  /**
   * Grid views: the filters shown above the list (spec list-usability LU53, LU61), e.g. `[{ field: 'status' }, { field:
   * 'postingDate' }]`. An equality filter of the query on an option column shows as a select; a range of the query as
   * a From / To pair of dates.
   */
  filters?: ViewFilter[];
}

/** A form view's query preview (production-web.md mechanism 5). */
export interface ViewQueryPreview {
  query: string;
  filters: Record<string, string>;
  title: LocalizedText;
}

/** A filter a grid view shows above its list (spec list-usability LU53). */
export interface ViewFilter {
  /** An equality filter with options, or a range, of the view's query. */
  field: string;
}

/** A navigation section of grid and page views (spec ui-polish U48, reports-and-navigation-ui RN64). */
export interface ViewNavSection {
  id: string;
  title: LocalizedText;
  /** The section's place in the navigation, lower first (spec reports-and-navigation-ui RN64). */
  order?: number;
}

/**
 * A list action of a grid view (Web.md "List actions"). `prefill` maps the command's top-level fields to a value spec:
 * - `$filter.{name}`: the list's filter value (one text);
 * - `$filterList.{name}`: the filter's values as a list (a multi-value filter is comma separated);
 * - `$first.{member}`: the first row's member;
 * - `{ "$each": "$rows", "map": {...} }`: one object per row, each member of `map` a spec read from that row: `$.{member}`
 *   or a nested `{ "$each": "$.{member}", "map": {...} }` over a list member of the row;
 * - any other object: an object of specs; any other value: the literal.
 * Members whose value is null or missing are left out, and so is an object or list left empty.
 */
export interface ViewListAction {
  command: string;
  label: LocalizedText;
  prefill: Record<string, unknown>;
}

/** The form a grid view offers for new rows (#221). `view` is the id of a form view. */
export interface ViewCreate {
  view: string;
}

/**
 * A hint a view adds to one field.
 * - `lookup`: a `text` field holds the code or id of a record of this entity; it is picked from the
 *   lookup (`GET /lookup/{entity}`), and the picked option's id is sent as the text value.
 * - `currencyField`: a `decimal` field is an amount in the currency held by this top-level text
 *   field; it is shown as money (padded to 2 decimals, never rounded, currency once).
 * - `defaultFrom`: while the field is empty, its placeholder shows the value the live simulation chose,
 *   read from `field` of the simulated `event` (for a `lines[].x` field, the line at the same index), e.g.
 *   "Default: EU-SERVICES" (spec vat-from-item T31). Nothing is sent for the empty field.
 */
export interface ViewFieldHint {
  lookup?: string;
  currencyField?: string;
  defaultFrom?: { event: string; field: string };
  /**
   * The lookup's filters (spec ui-polish U36-U39): filter name to `$field` (the current value of that top-level field of
   * the form; a picked option sends its id) or a literal. Only on a field with a lookup. An empty `$field` means the
   * picker asks nothing and says which field to fill in first.
   */
  lookupFilter?: Record<string, string>;
  /**
   * Spec general-journal-ui §3 (#363): a decimal or money field of a lines grid (e.g. `lines[].amount` of `journal.post`)
   * is entered in two cells, Debit / Deebet and Credit / Kreedit, and sent as debit − credit. A row with both is invalid
   * on that row; the form shows the running difference under the grid and posts only when it is 0.00
   * (views/debitCredit.ts, views/LinesGrid.tsx, views/FormRenderer.tsx).
   */
  debitCredit?: boolean;
}

/** One amount of a preview's totals. */
export interface ViewTotal {
  label: LocalizedText;
  /** Event contract name, e.g. `sales.invoice-posted`. */
  event: string;
  /** Member of the event's data holding the amount, e.g. `total`. */
  field: string;
}

/** One list of a simulation panel: the rows of an event's list member. */
export interface ViewPreviewList {
  label: LocalizedText;
  /** Event contract name, e.g. `planning.proposals-saved`. */
  event: string;
  /** Member of the event's data holding the list, e.g. `proposals`. */
  field: string;
  /** The row members shown, in order, each with its column heading. */
  columns: { field: string; label: LocalizedText }[];
}

export interface ViewSection {
  id: string;
  title?: LocalizedText;
  /** Requested columns; the layout narrows them on small screens. Default 2. */
  columns?: 1 | 2 | 3;
  fields: ViewField[];
}

export interface ViewField {
  /** Top-level field name of the command. */
  field: string;
  widget?: WidgetType;
  label?: LocalizedText;
  /** Take the full row. */
  wide?: boolean;
}

export interface ViewColumn {
  field: string;
  widget?: WidgetType;
  label?: LocalizedText;
}

/** Stable codes for problems in a view definition. */
export type ViewIssueCode =
  | 'view.invalid-shape'
  | 'view.unknown-command'
  | 'view.unknown-query'
  /** A grid's `create.view` names no view (#221). */
  | 'view.unknown-view'
  /** A grid's `create.view` names a view that is not a form (#221). */
  | 'view.not-a-form'
  | 'view.unknown-field'
  /** A `lookupFilter` names a filter its lookup does not take (spec ui-polish U39). */
  | 'view.unknown-filter'
  /** A page view names a page the web app does not have (spec reports-and-navigation-ui RN63). */
  | 'view.unknown-page'
  | 'view.unknown-widget'
  | 'view.incompatible-widget'
  | 'view.duplicate-field'
  | 'view.missing-required-field'
  | 'view.missing-label';

export interface ViewIssue {
  code: ViewIssueCode;
  /** Where in the definition, e.g. `sections[0].fields[2].widget`. */
  path: string;
  message: string;
}

/**
 * The members a form view's command and its `draft` command both have (docs/specs/sales-invoice-drafts.md, Web): the draft
 * the form was opened from and the version it was read at. Hidden, prefilled from the draft's record, sent as they are.
 */
export const DRAFT_ID = 'draftId';
export const DRAFT_VERSION = 'draftVersion';
export const DRAFT_MEMBERS: readonly string[] = [DRAFT_ID, DRAFT_VERSION];

/** The app pages a page view may name, with their address (spec reports-and-navigation-ui RN63, bank-web BW64, vat-returns-web, shop-floor-planning-board #154). */
export const APP_PAGES: Readonly<Record<string, string>> = Object.freeze({
  reports: '/reports',
  'bank-statement-upload': '/bank/statements/upload',
  'vat-returns': '/vat-returns',
  'annual-report': '/annual-report',
  'system-modules': '/setup/system',
  'company-logo': '/setup/company-logo',
  'e-invoicing': '/setup/e-invoicing',
  'shop-floor': '/manufacturing/shop-floor',
  'planning-board': '/manufacturing/planning-board',
  'follow-ups': '/crm/follow-ups',
});

/** The address of an app page, or undefined when the web app has no page of that name. */
export function appPagePath(page: string | undefined): string | undefined {
  return page !== undefined && Object.hasOwn(APP_PAGES, page) ? APP_PAGES[page] : undefined;
}

export { validateView } from './validateView';
