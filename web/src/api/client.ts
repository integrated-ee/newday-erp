import type { ActorRef, CommandResult, ContractCatalog, ExplainTarget, Explanation, LocalizedText, RecordData, RecordHistory } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import type { LookupOption } from '../widgets/types';

/** A company the signed-in user may work in. */
export interface Company {
  id: string;
  name: string;
  registrationNumber?: string;
  baseCurrency: string;
  /**
   * The company's IANA time zone (`GET /companies`, spec company-time-zone Z15): "today" in forms is the date there.
   * Null or absent for a company without one; forms then use the browser's zone and say so (W4).
   */
  timeZone?: string | null;
  /**
   * The company is archived (`GET /companies?includeArchived=true`, spec company-archive section 3): readable, but it
   * accepts no commands. Absent on an older server.
   */
  archived?: boolean;
}

/** An item in the home queue: a proposal or exception waiting for a person. */
export interface QueueItem {
  id: string;
  title: string;
  /** Contract name of the proposed command, when it is a proposal. */
  command?: string;
  /** Who raised it: the principal's id, or what of the system it was. */
  actor: { kind: ActorRef['kind']; name: string };
  /** ISO timestamp (UTC). */
  createdAt: string;
  /** `notice` is work that ran by itself (spec approval-review-card RV10). */
  status: 'waiting' | 'snoozed' | 'notice';
  /** What it is: only an `approval` has a card (`/approvals/{id}`). Absent on an older server. */
  kind?: 'approval' | 'notice' | 'problem';
  /** The title in every language; null for a problem, absent on an older server. */
  labels?: Partial<LocalizedText> | null;
}

/**
 * A principal for display (GET /principals/{id}): a person, an agent (with the person it acts for) or
 * a plugin (an integration). `kind` is the actor kind explain and history write.
 */
export interface Principal {
  id: string;
  kind: 'person' | 'agent' | 'plugin';
  name: string;
  email: string | null;
  onBehalfOf: Principal | null;
}

/**
 * One page of a read query (GET /queries/{name}): the rows in the server's order and the cursor of the
 * next page (the response header `X-Next-After`), or null when this is the last page.
 */
export interface QueryPage {
  rows: Record<string, unknown>[];
  nextAfter: string | null;
  /** Optional query-level summary from the `X-Query-Summary` response header (#538). */
  summary?: Record<string, unknown> | null;
}

/** Command payload as the form holds it: decimals and dates as strings, lines as arrays of records. */
export type CommandPayload = Record<string, unknown>;

/**
 * Everything the web app asks the server. `HttpApiClient` talks to the real endpoints; the mock
 * server (web/mock) serves the same routes for development and tests.
 */
export interface ApiClient {
  /** GET /contracts — commands and queries with their fields and UI hints. */
  getContracts(): Promise<ContractCatalog>;
  /** GET /views — view definitions (designed layouts, lists). */
  getViews(): Promise<ViewDefinition[]>;
  /** Companies the signed-in user may switch to. */
  listCompanies(): Promise<Company[]>;
  /** The home queue for the current company. */
  listQueue(companyId: string): Promise<QueueItem[]>;
  /** POST /commands/{name} — execute. A refusal resolves with status `refused` and typed errors. */
  execute(command: string, payload: CommandPayload, companyId: string): Promise<CommandResult>;
  /** POST /commands/{name}/simulate — the same command as a dry run; writes nothing. */
  simulate(command: string, payload: CommandPayload, companyId: string, signal?: AbortSignal): Promise<CommandResult>;
  /**
   * Rows of a read query: GET /queries/{name}, with `filter` as query parameters (`?customerId=c-1`):
   * only rows whose column equals the value.
   */
  query(name: string, companyId: string, filter?: Record<string, string>): Promise<Record<string, unknown>[]>;
  /**
   * One page of a read query: GET /queries/{name}?{filter}&after={after}. `after` is the previous page's
   * `nextAfter`; omitted for the first page. Lists load further pages with it (spec slice-1-hardening H13, H14).
   * `signal` aborts the request when a newer search, sort or filter supersedes it (spec list-usability LU65).
   */
  queryPage(name: string, companyId: string, filter?: Record<string, string>, after?: string, signal?: AbortSignal): Promise<QueryPage>;
  /**
   * Lookup search for a reference field: GET /lookup/{entity}?q={text}&{filters}. `filters` are the lookup's equality
   * filters (spec ui-polish U35, e.g. `{ partyId }`); omitted when the field has none. `limit` asks for more options
   * than the server's default (at most 100); omitted, the server's default.
   */
  lookup(entity: string, text: string, companyId: string, filters?: Record<string, string>, limit?: number): Promise<LookupOption[]>;
  /** GET /records/{entity}/{id} — one record; null when it does not exist (404). */
  getRecord(entity: string, id: string, companyId: string): Promise<RecordData | null>;
  /**
   * GET /history/{category}/{key}?includeFreeText=true — every change of a record's stream
   * (`category/key`), oldest first. The UI asks for free text (reasons) because a person reads it.
   */
  history(stream: string, companyId: string): Promise<RecordHistory>;
  /**
   * POST /explain with `{ target, maxEntries, after, includeFreeText: true }` — the entries behind a
   * number. Null when the target does not exist (404). `after` is the last sequence of the previous page.
   */
  explain(target: ExplainTarget, companyId: string, page?: { after?: string; maxEntries?: number }): Promise<Explanation | null>;
  /** GET /principals/{id} — who a person, agent or plugin is, for display; null when not found (404). */
  getPrincipal(id: string, companyId: string): Promise<Principal | null>;
  /**
   * GET /me/commands with the company header: the names of the commands the server would accept from the signed-in
   * person in that company (spec ui-permissions U60-U66). Optional: test clients and older servers lack it.
   */
  getMyCommands?(companyId: string): Promise<string[]>;
}
