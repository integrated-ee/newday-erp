// The client-side model of the contract metadata the server generates from the C# command records
// (design rule 5: one contract). Nothing here is hand-written per command: the web app renders every
// form and grid from these shapes. `api/http.ts` adapts the server's wire format to them.

/** UI languages. Every label exists in both. */
export type Locale = 'et' | 'en';

export const LOCALES: readonly Locale[] = ['et', 'en'];

/** A text in both UI languages. */
export interface LocalizedText {
  et: string;
  en: string;
}

/**
 * Field types the renderer understands.
 * - `id`: an identifier the client generates (e.g. `commandId`); never shown.
 * - `decimal` and `money`: exact decimal values, carried as canonical decimal strings ("1234.50").
 * - `date`: an ISO calendar date ("2026-11-05"), DateOnly on the server.
 * - `reference`: the id of another record, picked with a lookup.
 * - `enum`: one of `options`.
 * - `lines`: a list of child records described by `fields` (e.g. invoice lines).
 * - `object`: one record inside a read record, described by `fields` (a contract's billing problem, #748). Records only;
 *   shown as text (its label or id) unless its `fields` say more (a list of stored errors, `hints.storedErrors`).
 */
export type FieldType =
  | 'id'
  | 'text'
  | 'integer'
  | 'decimal'
  | 'money'
  | 'date'
  | 'boolean'
  | 'reference'
  | 'enum'
  | 'lines'
  /** One record inside a read record, with its `fields` (records only, never a command form; #748). */
  | 'object'
  /** A list of texts without a lookup (e.g. serial numbers): typed comma, space or line separated, sent as an array. */
  | 'text-list'
  /** A list of dates (e.g. a calendar's non-working days): sent as an array of yyyy-MM-dd in picked order. */
  | 'date-list'
  /** A record's custom field values (docs/specs/sales-invoice-drafts.md DR59a): never shown, only a source for prefilling. */
  | 'custom';

/** How prominent a field is. The layout algorithm orders by it; tertiary fields start collapsed. */
export type Importance = 'primary' | 'secondary' | 'tertiary';

/** Widgets in the catalog. Adding one is an architecture decision (design doc, "UI and UX"). */
export type WidgetType =
  | 'text'
  | 'number'
  | 'money'
  | 'date'
  | 'lookup'
  | 'grid'
  | 'journal-lines'
  | 'form-section'
  | 'error-display'
  | 'record-header'
  | 'tag';

/** UI hints a module ships with its schema (labels live on the field itself). */
export interface FieldHints {
  /** Id of the field group (see `CommandMeta.groups`). */
  group?: string;
  /** Default `secondary`. */
  importance?: Importance;
  /** Preferred widget; ignored when it is not compatible with the field type. */
  widget?: WidgetType;
  /** Sort key inside the group; fields without it keep declaration order after those with it. */
  order?: number;
  /** Takes the full row of its section. */
  wide?: boolean;
  /** Never shown in generated forms (the client or server fills it). */
  hidden?: boolean;
  /**
   * For amounts shown on a record or in a grid row: clicking the amount opens the explain panel for
   * this target (design doc "Explain"). See `ExplainHint`.
   */
  explain?: ExplainHint;
  /**
   * A read column whose value links to another record named by two other fields of the same row (spec general-journal-ui
   * §4): `entityField` holds the record type, `idField` its id; a row without an entity shows plain text.
   */
  link?: { entityField: string; idField: string };
  /**
   * For a grid column holding a principal's id (spec provenance-and-activity-log PV79): the column holding its kind. The
   * grid shows the principal's name, tags an agent ("AI agent") so its row stands out, and marks the row with the kind.
   */
  actor?: { kindField: string };
  /** For a grid column holding `{entity}/{id}` of a record: a link to the record, reading its type's label and the id. */
  recordLink?: boolean;
  /**
   * For a read member listing warnings (`TypedError[]`, the C# `[Warnings]`; spec command-warnings CW35): any grid shows
   * each warning's localized text, one per line (the activity log's Warnings column).
   */
  warnings?: boolean;
  /**
   * For a read member listing stored errors (`StoredError[]`, the C# `[StoredErrors]`; #748): code, field, rule, args and
   * suggested command, no message. A record shows each by the catalogue's text and next step in the UI language, filled
   * from its args, never as a table of codes.
   */
  storedErrors?: boolean;
}

/**
 * How an amount of a record (or a grid row) is explained:
 * - `balance`: the balance of the party `{ kind: party, id: <the record's or row's id> }` (E1);
 * - `document`: every entry of the document whose number is in `numberField` of the record or row.
 */
export type ExplainHint = { kind: 'balance'; party: string } | { kind: 'document'; numberField: string };

export interface EnumOption {
  value: string;
  label: LocalizedText;
}

export interface FieldMeta {
  /** JSON property name in the command, camelCase. */
  name: string;
  type: FieldType;
  required: boolean;
  /**
   * The member must be sent but may be null (`nullable` in the metadata, e.g. a budget line's optional resource:
   * `Guid?` without a default). A line cell that is required and nullable may stay blank; it is sent as null.
   */
  nullable?: boolean;
  /**
   * An optional member that may not be null (the server fills a default, e.g. a production order's cost sharing): left
   * empty, it is left out of the body (production-web PW12).
   */
  omitWhenEmpty?: boolean;
  label: LocalizedText;
  help?: LocalizedText;
  maxLength?: number;
  /**
   * For `text`: the member takes any JSON value (kind `any` in the metadata, e.g. the arguments of a schedule's step). The
   * box shows and takes JSON text; what reads as JSON is sent as that value, anything else as text (#1102).
   */
  json?: true;
  /**
   * The member is optional in the contract (`required` false) but must be filled while none of these members of the
   * same record has a value (`requiredUnless` in the metadata, from `[RequiredUnless]`): a purchase line's account
   * unless the line names a receipt, a return or a charge (#468). A form marks it required on each line that lacks them.
   */
  requiredUnless?: string[];
  /** Decimal places for `decimal`/`money`. Money defaults to 2. */
  scale?: number;
  /** For `money`: the name of the field that holds the currency code, looked up on the same record then on the command. */
  currencyField?: string;
  /** For `reference`: the entity the lookup searches, e.g. `customer`. */
  reference?: {
    entity: string;
    /** What the lookup's options are codes of (`LookupMeta.codesOf`): the picker names them (`CodeLookup`). */
    codesOf?: string;
  };
  /**
   * For `reference`: the field holds several picked records (an array of ids in the contract, e.g. a count's
   * `countedBy`). The form shows a multi-picker and the serializer sends an array of ids. Absent for a single reference.
   */
  multiple?: boolean;
  /** For `enum`; with `multiple` a group of check boxes sent as an array in option order. */
  options?: EnumOption[];
  /** For `lines`: the fields of one line. */
  fields?: FieldMeta[];
  /**
   * For `lines`: the lists of objects inside each line (e.g. a saved proposal's `cuts`), each a `lines` field with its
   * own fields. The widgets do not edit them; a prefilled line keeps them, and the serializer sends them with their
   * types (numbers as JSON numbers), as it sends the line's own fields (Web.md "List actions").
   */
  nested?: FieldMeta[];
  hints?: FieldHints;
  /**
   * The member is optional on a change command (`Optional<T>` on the server, `nullClears` in the metadata):
   * left out keeps the stored value, null clears it. A form sends it only when the person changed it.
   */
  nullClears?: boolean;
  /**
   * A company's custom field (`custom.<name>`, spec slice-4/custom-fields): its field type (text, number, money, date,
   * yes-no, option, link), group (`main` with the command's own fields, `more` behind "More fields") and order. The
   * serializer sends its value inside the command's `custom` object.
   */
  custom?: { type: string; group: 'main' | 'more'; order: number };
  /**
   * For an optional `lines` field (`keepWhenEmpty` in the metadata, docs/specs/production-web.md mechanism 3): a grid
   * left with no filled line is left out of the command (keep the stored lines), not sent as [].
   */
  keepWhenEmpty?: boolean;
  /**
   * For a member of an object field (named `{object}.{member}`, production-web.md mechanism 2): whether the object
   * itself is required. The serializer sends the filled members as one object, `{}` when none is filled and the
   * object is required, and leaves the object out otherwise.
   */
  objectRequired?: boolean;
  /**
   * A `reference` made from an integer by a view's `lookup` hint (a line-number picker, production-web.md mechanism 6):
   * a prefilled plain number is shown as the option whose id equals it, and the picked id is sent as a JSON number.
   */
  lookupInteger?: boolean;
}

export interface FieldGroup {
  id: string;
  label: LocalizedText;
}

/**
 * The JSON Schema of a command or an event as the metadata gives it, with the annotations generated from the C# record. The
 * approval card reads stored inputs and what an approval writes by it: `CommandMeta.fields` is what a form edits, and leaves
 * out what no form shows.
 */
export interface ContractSchema {
  type?: string | string[];
  format?: string;
  /** The only values there are. */
  enum?: string[];
  properties?: Record<string, ContractSchema>;
  items?: ContractSchema;
  'x-labels'?: Partial<LocalizedText>;
  /** The label of each value of an enum. */
  'x-options'?: Record<string, Partial<LocalizedText>>;
  /** The entity whose record the value names. */
  'x-reference'?: string;
  'x-money'?: boolean;
  /** The most decimals the number has. */
  'x-scale'?: number;
  /** Null clears the stored value, and the member may be left out to keep it. Without it nothing says what a null does. */
  'x-null-clears'?: boolean;
  /** The id of the record the command creates, drawn by whoever sends it. */
  'x-new-id'?: boolean;
}

export interface CommandMeta {
  /** Contract name, e.g. `customer.create`. */
  name: string;
  module: string;
  /** A partner module brought it: its label and the names of its fields are the module's own, not the product's. */
  partner?: boolean;
  label: LocalizedText;
  /** The command's own schema, as the metadata gives it; absent on an older server. */
  schema?: ContractSchema;
  /**
   * What the command does, from its `[Hint]` (the metadata's `hints`), only in the languages it is written in (no
   * fallback). A form with nothing to fill in shows it under its title in the person's language; forms with fields do
   * not (spec company-archive CA59). Absent when the command has none.
   */
  hint?: Partial<LocalizedText>;
  /** Extra words the command palette matches, per language, e.g. "new customer". */
  keywords?: { et?: string[]; en?: string[] };
  fields: FieldMeta[];
  /** Declared group order. */
  groups?: FieldGroup[];
  /** True when the command can be simulated (dry run). */
  simulate: boolean;
  /** The compensating command, when there is one (design rule 4). */
  reversal?: string;
  /** Scopes a caller needs. */
  scopes?: string[];
  /**
   * The command needs a reason whoever runs it (`[RequiresReason]`; spec provenance-and-activity-log PV41): its form
   * shows a required Reason field, sent as `provenance.reason`. Absent or false: no Reason field.
   */
  requiresReason?: boolean;
  /** The command's own member that holds the reason (e.g. `reason` of a credit memo): the form asks for it once there. */
  reasonField?: string;
}

/** A read query a grid can show, e.g. the customer list. */
export interface QueryMeta {
  name: string;
  label: LocalizedText;
  /** The entity its rows are; a row's `id` opens that record. */
  entity: string;
  columns: FieldMeta[];
  /** Equality filters (`?{name}=`), e.g. `customerId`, `status` (ADR 0008 item 5). Absent on an older server. */
  filters?: string[];
  /** Date range filters by column (`?{name}From=` / `?{name}To=`, ISO, inclusive; spec list-usability LU1, LU32). */
  ranges?: string[];
  /** The columns `?q=` searches; empty or absent: the list has no search box (LU1, LU50). */
  search?: string[];
  /** The columns `?sort=` takes (`name` or `-name`); their headers sort the list (LU1, LU51). */
  sortable?: string[];
  /** The order without `sort`, e.g. `-postingDate`; its header shows `aria-sort` by default (LU51). */
  defaultSort?: string;
  /**
   * The equality filters whose values are ids of a lookup's options, by filter name, e.g. `{ customerId: 'customer' }`
   * (spec filter-pickers FP3): the filter bar shows them as pickers over that lookup. Absent or empty: none.
   */
  filterLookups?: Record<string, string>;
  /**
   * The filters that take several values, sent as one comma-separated parameter (spec filter-pickers FP70): the filter
   * bar shows their picker with removable chips. Absent or empty: none.
   */
  filterMultiple?: string[];
  /**
   * The filters the query needs before it reads (spec list-usability-2 LV80), in the query's order: the grid sends no
   * request until each has a value and says which to fill in. Absent or empty: none.
   */
  filterRequired?: string[];
  /**
   * The row member whose value is the id of a record of `entity` (spec operations-web "OpenField", OW17): the row opens
   * that record instead of `row.id`. When that column has a `link` hint, the link's fields name the entity and id (OW19).
   */
  openField?: string;
}

/** What GET /contracts returns, after adaptation. */
export interface ContractCatalog {
  version: string;
  commands: CommandMeta[];
  queries: QueryMeta[];
  /** Record types the record engine can open. Optional: absent means none (the server does not generate them yet). */
  records?: RecordMeta[];
  /** Server texts by code in both languages (docs/specs/explain-palette-et.md decision 6); absent on an older server. */
  messages?: MessageCatalog;
  /** Event contracts by name with their labels, e.g. `sales.invoice-posted` → Sales invoice posted (E21); absent on an older server. */
  events?: EventMeta[];
  /**
   * The lookups (`GET /lookup/{entity}`) and the filters each takes besides `q` and `limit` (spec ui-polish U30, U39).
   * Optional: absent when the metadata does not say (then a view's `lookupFilter` names are not checked).
   */
  lookups?: LookupMeta[];
  /**
   * The running kernel's limits (spec operations-web OW58, OW59): `planMaxSteps` is the most steps one plan may have.
   * Absent on an older server; the web never supplies a number of its own.
   */
  limits?: { planMaxSteps: number };
  /**
   * The named providers of the decision rules (`rules[].providers` of the UI metadata, ADR 0041), so a line marker names
   * the rule that priced it by its title ("Price rule: Toy list price", spec price-rules PR55, PR56). Absent on an older
   * server.
   */
  ruleProviders?: RuleProviderMeta[];
}

/** A named provider of a decision rule slot, e.g. `{ slot: 'purchase.price', name: 'planning.sourcing-price', label: Sourcing price }`. */
export interface RuleProviderMeta {
  slot: string;
  name: string;
  label: LocalizedText;
}

/** A lookup and its filters, e.g. `{ entity: 'open-item', filters: ['partyId', 'partyOf'] }`. */
export interface LookupMeta {
  entity: string;
  filters: string[];
  /**
   * The options are codes of a standard list, without names (e.g. the countries, #1014): the `Intl.DisplayNames` type that
   * names them, e.g. `region`. The lookup answers every option at once when no limit is given.
   */
  codesOf?: string;
}

/** An event contract as the UI shows it: its name and label, and its members for the approval card. */
export interface EventMeta {
  name: string;
  label: LocalizedText;
  module?: string;
  /** As in {@link CommandMeta}. */
  partner?: boolean;
  schema?: ContractSchema;
}

/**
 * Texts for what the server says, by stable code, generated with the UI metadata (`messages` of GET /contracts).
 * Placeholders are `{name}` or `{name:kind}`, kind `date`, `number`, `amount`, `command` or `scope`.
 */
export interface MessageCatalog {
  /** Per error code: the message and, when the error suggests a command, the next step. */
  errors: Record<string, ErrorTexts>;
  /** Per explain fact code: its label and how its value is formatted. */
  facts: Record<string, { label: Partial<LocalizedText>; kind: FactKind }>;
  /** Per enum fact code: a label per value, e.g. `tax.treatment` → `normal` → { en: 'Normal', et: 'Tavaline' }. */
  values: Record<string, Record<string, Partial<LocalizedText>>>;
  /** Per scope: what it allows, in words a person understands, e.g. `setup.admin` → Company setup. */
  scopes: Record<string, Partial<LocalizedText>>;
  /**
   * What is called by a contract name that a text, a history or an approval can say but the catalogue's `commands` do not list:
   * an internal command, the kernel's own (`period.open` → Open period, explain-palette-et E38), and the route operation that
   * is the right to one that a person approves (`documents.upload-logo`, #116). Absent on an older server. The events' labels
   * that come the same way are in `ContractCatalog.events`.
   */
  commands?: Record<string, LocalizedText>;
  /**
   * What a record is called that is no kind of record of its own, by its stream category: `finance.company-details` → Company
   * details (explain-palette-et E42, #1027). Absent on an older server.
   */
  records?: Record<string, LocalizedText>;
}

/** The texts of one error code. */
export interface ErrorTexts {
  message: Partial<LocalizedText>;
  nextStep?: Partial<LocalizedText>;
  /** The words of an argument's fixed values, in the form the message needs, e.g. `column` → `prior` → { et: 'eelmisel aastal' }. */
  args?: Record<string, Record<string, Partial<LocalizedText>>>;
}

/** How an explain fact's invariant value is shown. */
export type FactKind = 'text' | 'date' | 'number' | 'amount' | 'enum';

/**
 * A record type (customer, sales invoice): what the record engine shows for one record. Like commands
 * and queries it is metadata generated from the module's C# state record; the mock ships it until the
 * server does (docs/adr/0005-record-and-explain-ui.md).
 */
export interface RecordMeta {
  /** Entity name, used in routes (`/records/{entity}/{id}`) and lookups, e.g. `customer`, `sales-invoice`. */
  entity: string;
  /** Singular name, e.g. "Customer" / "Klient". */
  label: LocalizedText;
  /** Stream category of the record: its history is the stream `{stream}/{id}`; events on such a stream link to this record. */
  stream: string;
  /** The field shown as the record's title. */
  titleField: string;
  /** The field holding the document number, e.g. `number` (SI-1); shown next to the title. */
  numberField?: string;
  /** An enum field shown as a status tag in the header. */
  statusField?: string;
  /**
   * The record's fields. `hints.importance: 'primary'` fields are header facts; `lines` fields are shown
   * as read-only tables; `hints.explain` makes an amount open the explain panel; `hints.hidden` hides one.
   */
  fields: FieldMeta[];
  /** Lists of other records that belong to this one (e.g. a customer's invoices). */
  related?: RelatedMeta[];
  /** Commands offered on the record (e.g. Credit, Edit). */
  actions?: RecordAction[];
  /** Shows the History tab (every change, from the record's stream). */
  history?: boolean;
  /** Shows the journal entries of the document (explain of the `numberField` value), each line explainable. */
  journal?: boolean;
  /**
   * The document type whose rendered PDF the record shows (e.g. `sales-invoice`); the record's id is the document
   * number. Shows the "PDF" section on the Details tab (spec documents D46-D48).
   */
  document?: string;
  /** Shows the Attachments tab (spec documents D49). */
  attachments?: boolean;
  /**
   * The command that sets the record back to an earlier version, offered on each History row but the
   * current one ("Restore this version"). Its prefill may use `$historyVersion` (that row's version) as
   * well as `$self` and `$version`. Absent: the record type cannot be restored (spec slice-1-hardening H17).
   */
  restore?: RecordAction;
  /**
   * Files the record offers to download (spec bank-web BW51), e.g. a payment file's pain.001: a button per entry that GETs
   * `route` with `{id}` replaced by the record's id (URL-encoded); hidden while the record's `hideWhen.field` equals
   * `hideWhen.equals`.
   */
  downloads?: RecordDownloadMeta[];
  /** Named, localized field sections added by UI extensions (#553, spec docs/specs/ui-extensions.md). */
  sections?: RecordSectionMeta[];
  /** Explicit field display order added by UI extensions (#553); listed fields render first, unlisted follow in declaration order. */
  fieldOrder?: string[];
  /** Display fields hidden by UI extensions (#553); never hides titleField, numberField, statusField or warnings. */
  hiddenFields?: string[];
}

/** A named, localized field section on a generated record view (#553). */
export interface RecordSectionMeta {
  id: string;
  label: LocalizedText;
  fields: string[];
  order?: number;
  collapsed?: boolean;
}

/** A file a record offers to download (spec bank-web BW51). */
export interface RecordDownloadMeta {
  id: string;
  /** The server route, e.g. `/bank/payment-files/{id}`. */
  route: string;
  label: LocalizedText;
  hideWhen?: { field: string; equals: string };
}

/** Where a posted document's PDF stands (GET /documents/{type}/{number}, spec documents D42). */
export interface DocumentStatus {
  status: 'pending' | 'rendered' | 'failed';
  /** The attachment holding the PDF, when rendered. */
  attachmentId?: string;
  /** e.g. `SI-1.pdf`, when rendered. */
  fileName?: string;
  sha256?: string;
  template?: { source: string; code: string; version: number; language: string };
  /** ISO timestamp (UTC), when rendered. */
  renderedAt?: string;
  /** Why rendering failed, when failed. */
  error?: TypedError;
  /** The current version's number (1, 2, …), when rendered. */
  version?: number;
  /** SHA-256 of the HTML the current version was made from, when rendered. */
  htmlSha256?: string;
  /** The reason given for the current version (version 2 on), when rendered. */
  reason?: string | null;
  /** Every rendered version, oldest first; issued versions never change. */
  versions?: DocumentVersion[];
}

/** One rendered version of a posted document's PDF (spec documents D24, D42). */
export interface DocumentVersion {
  version: number;
  attachmentId: string;
  /** e.g. `SI-1.pdf`, from version 2 on `SI-1 (2).pdf`. */
  fileName: string;
  sha256: string;
  /** ISO timestamp (UTC). */
  renderedAt: string;
  reason?: string | null;
}

/** A row of the `attachment.list` query (filter `record`), spec documents D49. */
export interface AttachmentRow {
  id: string;
  record: string;
  fileName: string;
  mediaType: string;
  /** Bytes. */
  length: number;
  sha256: string;
  source: 'upload' | 'email' | 'import' | 'rendered';
  addedBy: string;
  /** ISO timestamp (UTC). */
  addedAt: string;
}

/** A related list on a record: rows of `query` whose `filter` column equals the record's id. */
export interface RelatedMeta {
  id: string;
  label: LocalizedText;
  query: string;
  filter: string;
  /** Columns to show, in order; default every visible column of the query. */
  columns?: string[];
}

/**
 * A command offered on a record. `prefill` maps the command's field names to where the value comes from:
 * `$self` (a reference to this record: `{ id, label: <number, else title> }`), `$version` (the record's
 * current version, for optimistic concurrency, e.g. `expectedVersion`), `$today` (today's date,
 * ISO), or the name of one of the record's fields (its value is copied).
 */
export interface RecordAction {
  command: string;
  /** Button label; default the command's label. */
  label?: LocalizedText;
  prefill: Record<string, string>;
  /** Offered only when the record's `field` equals `equals` (e.g. Credit only while status is `posted`). */
  when?: { field: string; equals: string };
  /** Not offered while the record's `field` has a value (e.g. Create invoice once the quote names its invoice). */
  unless?: { field: string };
  /** Offered only while the record's `field` has a value (e.g. Send e-invoice only on a credit memo of an invoice in New Day). */
  whenPresent?: { field: string };
  /**
   * One plan of one step per row (spec operations-web "Each", OW55): the rows of `query` with `filters` (`$self` = the
   * record id), each step's input from `rowPrefill` (`$row.<member>` or a record source as `prefill`) and the `asked`
   * fields, asked once in a small form.
   */
  each?: RecordActionEach;
}

/** A record action's `each` (spec operations-web "Each"). */
export interface RecordActionEach {
  query: string;
  filters: Record<string, string>;
  rowPrefill: Record<string, string>;
  asked: string[];
}

/** One record as GET /records/{entity}/{id} returns it. */
export interface RecordData {
  id: string;
  entity: string;
  /** The record's stream, `category/key`. */
  stream: string;
  /** Current version (number of changes). */
  version: number;
  /** Field values by name; decimals as canonical strings, dates ISO, lines as arrays of objects. */
  values: Record<string, unknown>;
}

/** Who issued a command. Mirrors the kernel's `Actor`. */
export interface ActorRef {
  id: string;
  kind: 'person' | 'agent' | 'plugin' | 'system';
}

/**
 * What explain starts from. Mirrors the kernel's `ExplainTarget` (kinds balance, entry, line,
 * document). Sequences are longs on the server, kept as digit strings here so they never lose digits.
 */
export type ExplainTarget =
  | { kind: 'balance'; account?: string; party?: { kind: string; id: string }; from?: string; to?: string; withoutCostObject?: boolean }
  | { kind: 'entry'; sequence: string }
  | { kind: 'line'; sequence: string; line: number }
  | { kind: 'document'; documentNo: string };

/** A fact a module states about a journal line, e.g. the VAT rate it used. */
export interface ExplainFact {
  code: string;
  /** English label from the module (the kernel has no Estonian label yet). */
  label: string;
  /** The value as invariant text: decimals canonical ("300.00"), dates ISO. */
  value: string;
  /** The record the value comes from, `category/key`, or null. */
  source: string | null;
}

/** A journal line in an explanation. `amount` is signed (debit positive); `debit`/`credit` split it. */
export interface ExplainedLine {
  index: number;
  account: string;
  /** The account's name as it was when the entry was posted (spec chart-of-accounts A13, A14); null without an account record. */
  accountName?: string | null;
  amount: string;
  debit: string;
  credit: string;
  currency: string;
  description: string | null;
  party: { kind: string; id: string } | null;
  facts: ExplainFact[];
}

/** An input or document a command came from (evidence). The label only when free text was requested. */
export interface SourceRef {
  kind: string;
  id: string;
  contentHash: string | null;
  label: string | null;
}

/** The command behind an entry, from its audit record. */
export interface CommandTrace {
  commandId: string;
  /** Contract name, e.g. `sales.post-invoice`. */
  command: string;
  actor: ActorRef;
  onBehalfOf: ActorRef | null;
  /** UTC timestamp, ISO 8601. */
  committedAt: string;
  reason: string | null;
  sources: SourceRef[];
  /** Streams the command appended events to, `category/key`, in order (the source document is among them). */
  streams: string[];
  /** The posting command's stored warnings, in order; empty when it had none (spec command-warnings decision 8). */
  warnings: TypedError[];
}

export interface ExplainedEntry {
  sequence: string;
  postingDate: string;
  documentNo: string | null;
  description: string | null;
  /** Signed sum of `lines`. */
  amount: string;
  lines: ExplainedLine[];
  command: CommandTrace;
}

/** What POST /explain returns, adapted. */
export interface Explanation {
  target: ExplainTarget;
  /** Signed (debit positive), canonical decimal. */
  amount: string;
  currency: string | null;
  entryCount: number;
  /** More entries follow the last one listed: ask again with `after` = the last entry's sequence. */
  truncated: boolean;
  entries: ExplainedEntry[];
}

/** One changed field of a record change; values are canonical text (decimals without trailing zeros), null when absent. */
export interface FieldChange {
  field: string;
  before: string | null;
  after: string | null;
}

/** One change of a record: what one command did to it. */
export interface RecordChange {
  fromVersion: number;
  toVersion: number;
  /** Null for data given without a command (a migration seed). */
  commandId: string | null;
  command: string | null;
  actor: ActorRef | null;
  onBehalfOf: ActorRef | null;
  reason: string | null;
  /** UTC timestamp, ISO 8601. */
  at: string;
  events: string[];
  fields: FieldChange[];
  /**
   * The stored warnings of the command that made the change, in order (spec command-warnings decision 8). The adapter
   * always sets it (empty when none); absent reads as none.
   */
  warnings?: TypedError[];
}

/** What GET /history/{category}/{key} returns, adapted. Changes oldest first. */
export interface RecordHistory {
  record: string;
  version: number;
  changes: RecordChange[];
}

/** A command the caller could run next, offered with a typed error. Mirrors the C# `SuggestedCommand`. */
export interface SuggestedCommand {
  command: string;
  reason: string;
}

/**
 * An error as a record keeps it (the C# `StoredError` and its kin, e.g. a contract's billing error; #748): its code,
 * field, rule, args and the suggested command's name, without a message or the suggestion's reason. Its text is the
 * message catalogue's, filled from the args (`localizeStoredError`).
 */
export interface StoredError {
  code: string;
  field?: string | null;
  rule?: string | null;
  /** Named values as invariant text (dates yyyy-mm-dd, decimals with a dot); null when none. */
  args?: Record<string, string> | null;
  /** The contract name of the suggested command, or null. */
  suggestedCommand?: string | null;
}

/** A refusal with a stable shape. Mirrors the C# `TypedError`. */
export interface TypedError {
  /** Stable code, e.g. `customer.name-required`. */
  code: string;
  /** Human-readable explanation (English). */
  message: string;
  /** JSON path of the offending field, e.g. `lines[1].quantity`; null when not about one field. */
  field?: string | null;
  rule?: string | null;
  suggestion?: SuggestedCommand | null;
  /** Named values of the error as invariant text (dates yyyy-mm-dd, decimals with a dot), for the localized message. */
  args?: Record<string, string> | null;
}

/** One journal line. Amounts are canonical decimal strings; exactly one of debit and credit is non-zero. */
export interface JournalLine {
  account: string;
  accountName?: string;
  description?: string;
  debit: string;
  credit: string;
  currency: string;
}

export interface NumberDrawn {
  series: string;
  number: string;
  /** True for a simulate preview: the number is not drawn. */
  preview: boolean;
}

export interface EventSummary {
  type: string;
  data: Record<string, unknown>;
  /** The stream the event was appended to, `category/key` (e.g. `sales-invoice/inv-1`), when the server says. */
  stream?: string;
}

export interface CommandResult {
  /**
   * `pending-approval`: a policy rule held the command for a person's approval (#812; docs/specs/slice-4/policy-engine.md
   * decisions 5, 10): nothing was committed, the steps are the proposal and its numbers are previews.
   */
  status: 'committed' | 'simulated' | 'refused' | 'pending-approval';
  /** The approval the held command waits for (the queue item's id), only with `pending-approval`. */
  approvalId?: string;
  /**
   * True when the server answered from what it keeps (kernel idempotency, ADR 0001 point 6): this command id, or plan id,
   * committed before with the same payload, and the answer is that commit's (a simulation's too, with the stored steps).
   * Nothing ran again. A retry of what waits for approval is not a duplicate (review 2 of #871).
   */
  duplicate?: boolean;
  /**
   * The other commands this commit carried out, by contract name: an approval's stored commands, and what ran along with
   * them. Absent when the sent command was the only one. The session refreshes what they changed (#116).
   */
  alsoRan?: string[];
  /**
   * The HTTP status of a refusal the server gave before the command reached the kernel, other than 422 (review 3 of
   * #871): one of the gateway's checks, which run before the kernel looks at the command id: a payload the contract does
   * not take (400), access or a feature (403, 404), or a check that could not run now (503, e.g.
   * `tenant.check-unavailable`). Absent on the kernel's own answers, and on the gateway's one 422, `approval.not-found`
   * (#921): an approval never disappears, so that answer too means that nothing was committed under the id.
   */
  gatewayStatus?: number;
  commandId: string;
  events: EventSummary[];
  journalLines: JournalLine[];
  numbers: NumberDrawn[];
  errors: TypedError[];
  /**
   * What the command was accepted (or would be) despite (spec command-warnings section 9): the body's `warnings`, else
   * every step's in step order. Empty when none; a refusal's are never shown (decision 12).
   */
  warnings: TypedError[];
}
