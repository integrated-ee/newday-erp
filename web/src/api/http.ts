import type { CommandResult, ContractCatalog, DocumentStatus, ExplainTarget, Explanation, RecordData, RecordHistory, TypedError } from '../contracts/types';
import type { ViewDefinition } from '../views/viewDefinition';
import type { LookupOption } from '../widgets/types';
import {
  adaptAnnualReportList,
  adaptAnnualReportMapping,
  adaptAnnualReportPreview,
  annualReportMappingPath,
  annualReportPath,
  AnnualReportRequestError,
  type AnnualReportList,
  type AnnualReportMapping,
  type AnnualReportPreview,
  type AnnualReportsClient,
} from './annualReports';
import type { Approval, ApprovalsClient, SimulatedApproval } from './approvals';
import { adaptCatalog, adaptError, adaptExplanation, adaptHistory, adaptPlanResult, adaptRecord, adaptResult, parseJsonExact, stepCommands } from './adapt';
import { parseJsonKept } from './exactJson';
import type { PlanBody, PlanClient, PlanOutcome } from './plans';
import type { ApiClient, CommandPayload, Company, Principal, QueryPage, QueueItem } from './client';
import type { DocumentsClient, UploadedContent, UploadOutcome } from './documents';
import { adaptStatementUpload, StatementUploadError, type BankClient, type StatementUpload } from './bank';
import { fileNameFromDisposition, type DownloadClient, type DownloadedFile } from './downloads';
import {
  adaptAgedReport,
  adaptCellExplanation,
  adaptGlDetailPage,
  adaptReportCatalog,
  adaptReportResult,
  agedSearch,
  glDetailSearch,
  ReportRequestError,
  statementSearch,
  type AgedParams,
  type AgedReport,
  type CellExplanation,
  type GlDetailPage,
  type GlDetailParams,
  type ReportCatalogEntry,
  type ReportCellQuery,
  type ReportResult,
  type ReportsClient,
  type StatementParams,
} from './reports';
import { adaptKeyFigures, KeyFiguresRequestError, type KeyFigures, type KeyFiguresClient } from './keyFigures';
import { adaptTaxPeriodDetail, adaptTaxPeriodList, VatReturnsRequestError, type TaxPeriodDetail, type TaxPeriodSummary, type VatReturnsClient } from './vatReturns';
import { adaptVatReconciliation, vatReconciliationPath, type VatReconciliationClient, type VatReconciliationParams, type VatReconciliationReport } from './vatReconciliation';
import { serializeCommand, serializeExplainRequest } from './serialize';
import type { CompanyLogoClient, CompanyLogoRead, CompanyLogoUpload, CompanyLogoUploaded } from './companyLogo';
import { adaptSystemModules, type SystemClient, type SystemModules } from './system';

export interface HttpApiClientOptions {
  /** Prefix of every route, e.g. "/api" (the Vite dev server proxies it to the server). */
  baseUrl: string;
  /** The current access token, or null when signed out. */
  getToken: () => Promise<string | null>;
  /** Called on 401 so the shell can send the person to sign-in. */
  onUnauthorized?: () => void;
  /**
   * Called with the tenant's fresh contracts after the client refetched GET /contracts because they may have changed:
   * a committed `feature.*` or `release-ring.set` command, or a refusal `feature.not-enabled` (spec feature-flags FF43).
   * The session replaces its catalog with it, so the palette and forms show what the tenant may now run.
   */
  onContractsChanged?: (catalog: ContractCatalog) => void;
  fetch?: typeof fetch;
}

/** Thrown for transport failures and unexpected responses (not for refusals, which are results). */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
    /** The typed error's code the server answered with (e.g. `query.invalid-paging`), when it named one. */
    readonly code?: string,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

/** The code of the first typed error of a refusal body (`{ errors: [{ code }] }` or `{ code }`), or undefined. */
function errorCode(json: unknown): string | undefined {
  if (typeof json !== 'object' || json === null) return undefined;
  const body = json as { code?: unknown; errors?: unknown };
  const first = Array.isArray(body.errors) ? (body.errors[0] as { code?: unknown } | undefined) : body;
  return typeof first?.code === 'string' ? first.code : undefined;
}

/** Header that names the company a request works in. */
export const COMPANY_HEADER = 'X-Company-Id';

/** The response header that names the next page of a list query (ReadPaths.NextPageHeader on the server). */
export const NEXT_PAGE_HEADER = 'X-Next-After';
/** The response header that carries a query-level JSON summary when present (ReadPaths.QuerySummaryHeader, #538). */
export const QUERY_SUMMARY_HEADER = 'X-Query-Summary';

/** The upload route's refusal of a file over its limit (spec file-upload FU3). */
const UPLOAD_TOO_LARGE = 'attachment.too-large';

/** The answer of GET /documents/logo for a company without a logo. */
const LOGO_NOT_SET = 'company-logo.not-set';

/** The 404 answers of GET /documents/logo/approvals/{approvalId} once no picture waits there (#920). */
const NO_LONGER_WAITING: ReadonlySet<string> = new Set(['approval.not-pending', 'approval.not-found']);

/** The refusal of a command whose preview feature the tenant has not turned on. */
const FEATURE_NOT_ENABLED = 'feature.not-enabled';

/** True for the commands that change the tenant's contract view when they commit: feature.* and release-ring.set (FF43). */
export function changesContracts(command: string): boolean {
  return command.startsWith('feature.') || command === 'release-ring.set';
}

/** The ApiClient over HTTP. Routes: see docs/adr/0004-web-ui-shell.md. */
export class HttpApiClient
  implements
    ApiClient,
    DocumentsClient,
    ReportsClient,
    BankClient,
    DownloadClient,
    VatReturnsClient,
    VatReconciliationClient,
    AnnualReportsClient,
    KeyFiguresClient,
    SystemClient,
    PlanClient,
    ApprovalsClient,
    CompanyLogoClient
{
  private catalog: ContractCatalog | undefined;
  private readonly fetchImpl: typeof fetch;

  constructor(private readonly options: HttpApiClientOptions) {
    this.fetchImpl = options.fetch ?? ((...args) => fetch(...args));
  }

  private async request(method: string, path: string, body?: string, companyId?: string, signal?: AbortSignal, exact = false): Promise<{ status: number; json: unknown; headers: Headers; text: string }> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    const token = await this.options.getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (companyId) headers[COMPANY_HEADER] = companyId;
    const response = await this.fetchImpl(`${this.options.baseUrl}${path}`, { method, headers, body, signal });
    if (response.status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    const text = await response.text();
    let json: unknown = null;
    try {
      // Results and rows keep decimals exact (numbers become their literal text); metadata parses normally.
      json = exact ? parseJsonExact(text) : text.trim() === '' ? null : JSON.parse(text);
    } catch {
      throw new ApiError(`Unexpected response from ${path} (${response.status}).`, response.status);
    }
    return { status: response.status, json, headers: response.headers, text };
  }

  private async getJson(path: string, companyId?: string, exact = false): Promise<unknown> {
    const { status, json } = await this.request('GET', path, undefined, companyId, undefined, exact);
    if (status < 200 || status >= 300) throw new ApiError(`GET ${path} failed (${status}).`, status);
    return json;
  }

  async getContracts(): Promise<ContractCatalog> {
    this.catalog = adaptCatalog(await this.getJson('/contracts'));
    return this.catalog;
  }

  /** Raw view definitions; callers validate them (see usableViews) before use. */
  async getViews(): Promise<ViewDefinition[]> {
    try {
      const json = await this.getJson('/views');
      return Array.isArray(json) ? (json as ViewDefinition[]) : [];
    } catch (error) {
      // Views are optional until ui.define-view lands: without them every form is generated.
      if (error instanceof ApiError && error.status === 404) return [];
      throw error;
    }
  }

  /**
   * Every company the user may see, the archived ones too (spec company-archive section 6, CA29): the switcher shows
   * those in their own group, and a remembered archived company is opened (CA56). Each row keeps its `archived`.
   */
  async listCompanies(): Promise<Company[]> {
    const json = await this.getJson('/companies?includeArchived=true');
    return Array.isArray(json) ? (json as Company[]) : [];
  }

  async listQueue(companyId: string): Promise<QueueItem[]> {
    try {
      const json = await this.getJson('/queue', companyId);
      return Array.isArray(json) ? (json as QueueItem[]) : [];
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) return [];
      throw error;
    }
  }

  private async run(kind: 'commands' | 'simulate', command: string, payload: CommandPayload, companyId: string, signal?: AbortSignal): Promise<CommandResult> {
    return (await this.send(kind, command, payload, companyId, signal)).result;
  }

  /** Sends a command and adapts its answer; `text` is the answer as the server wrote it. */
  private async send(kind: 'commands' | 'simulate', command: string, payload: CommandPayload, companyId: string, signal?: AbortSignal): Promise<{ result: CommandResult; text: string }> {
    const meta = (this.catalog ?? (await this.getContracts())).commands.find((c) => c.name === command);
    if (!meta) throw new ApiError(`Unknown command ${command}.`, 0);
    const body = serializeCommand(meta, payload);
    const commandId = typeof payload.commandId === 'string' ? payload.commandId : '';
    const path = kind === 'simulate' ? `/commands/${encodeURIComponent(command)}/simulate` : `/commands/${encodeURIComponent(command)}`;
    const { status, json, text } = await this.request('POST', path, body, companyId, signal, true);
    const fallback = kind === 'simulate' ? 'simulated' : 'committed';
    if (status >= 200 && status < 300) {
      const done = adaptResult(json, fallback, commandId);
      if (kind === 'simulate' || done.status !== 'committed') return { result: done, text };
      // What an approval carries out, and what runs along with a command, is committed with it (#116).
      const alsoRan = stepCommands(json).filter((ran) => ran !== command);
      // Only a commit changes them: a command held for approval (#812) changed nothing yet.
      if ([command, ...alsoRan].some(changesContracts)) await this.refreshContracts();
      return { result: alsoRan.length > 0 ? { ...done, alsoRan } : done, text };
    }
    const result = adaptResult(json, 'refused', commandId);
    if (result.errors.length > 0) {
      // The view this client holds is stale: someone switched the feature off (spec feature-flags FF43).
      if (result.errors.some((e) => e.code === FEATURE_NOT_ENABLED)) await this.refreshContracts();
      // A 422 is the kernel's refusal, or the gateway's `approval.not-found` (#921), which is as sure an answer: an approval
      // never disappears, so nothing was committed under this id for one that does not exist. Any other status refused the
      // call before the kernel looked at the command id, so it says nothing of what is kept under it (review 3 of #871).
      return { result: { ...result, status: 'refused', ...(status !== 422 ? { gatewayStatus: status } : {}) }, text };
    }
    throw new ApiError(`POST ${path} failed (${status}).`, status);
  }

  /**
   * Refetches the tenant's contracts after they may have changed and hands them to the session (FF43). A failed
   * refetch keeps the catalog it has: the command's own result still stands.
   */
  private async refreshContracts(): Promise<void> {
    let catalog: ContractCatalog;
    try {
      catalog = await this.getContracts();
    } catch {
      return;
    }
    this.options.onContractsChanged?.(catalog);
  }

  execute(command: string, payload: CommandPayload, companyId: string): Promise<CommandResult> {
    return this.run('commands', command, payload, companyId);
  }

  simulate(command: string, payload: CommandPayload, companyId: string, signal?: AbortSignal): Promise<CommandResult> {
    return this.run('simulate', command, payload, companyId, signal);
  }

  /** GET /approvals/{approvalId} (spec approval-review-card, A1): one request, waiting or answered. */
  async getApproval(approvalId: string, companyId: string, signal?: AbortSignal): Promise<Approval | null> {
    const path = `/approvals/${encodeURIComponent(approvalId)}`;
    const { status, text } = await this.request('GET', path, undefined, companyId, signal);
    if (status === 404) return null;
    const body = parseJsonKept(text);
    if (status < 200 || status >= 300 || typeof body !== 'object' || body === null) throw new ApiError(`GET ${path} failed (${status}).`, status, errorCode(body));
    return body as Approval;
  }

  /** POST /commands/approval.approve/simulate, with the answer's steps as the server wrote them (spec approval-review-card, decisions 2 and 14). */
  async simulateApproval(approval: { approvalId: string; commandId: string }, companyId: string, signal?: AbortSignal): Promise<SimulatedApproval> {
    const { result, text } = await this.send('simulate', 'approval.approve', approval, companyId, signal);
    const body = parseJsonKept(text) as { steps?: unknown } | null;
    return { result, steps: result.status !== 'refused' && Array.isArray(body?.steps) ? (body.steps as SimulatedApproval['steps']) : [] };
  }

  /** POST /simulate (spec operations-web OW55): the plan as a dry run, the body exactly as given. */
  simulatePlan(plan: PlanBody, companyId: string): Promise<PlanOutcome> {
    return this.runPlan('/simulate', plan, companyId);
  }

  /** POST /plans (spec operations-web OW55): the same body as was simulated (same planId and command ids). */
  executePlan(plan: PlanBody, companyId: string): Promise<PlanOutcome> {
    return this.runPlan('/plans', plan, companyId);
  }

  private async runPlan(path: '/simulate' | '/plans', plan: PlanBody, companyId: string): Promise<PlanOutcome> {
    const { status, json } = await this.request('POST', path, JSON.stringify(plan), companyId, undefined, true);
    const outcome = adaptPlanResult(json);
    if (status >= 200 && status < 300) return outcome;
    // A refusal with typed errors is an answer (nothing was written); anything else is a failure.
    if (outcome.errors.length > 0) return { ...outcome, succeeded: false, committed: false };
    throw new ApiError(`POST ${path} failed (${status}).`, status);
  }

  async query(name: string, companyId: string, filter?: Record<string, string>): Promise<Record<string, unknown>[]> {
    const search = filter && Object.keys(filter).length > 0 ? `?${new URLSearchParams(filter).toString()}` : '';
    const json = await this.getJson(`/queries/${encodeURIComponent(name)}${search}`, companyId, true);
    return Array.isArray(json) ? (json as Record<string, unknown>[]) : [];
  }

  async queryPage(name: string, companyId: string, filter?: Record<string, string>, after?: string, signal?: AbortSignal): Promise<QueryPage> {
    const params = new URLSearchParams(filter ?? {});
    if (after !== undefined) params.set('after', after);
    const search = params.size > 0 ? `?${params.toString()}` : '';
    const path = `/queries/${encodeURIComponent(name)}${search}`;
    const { status, json, headers } = await this.request('GET', path, undefined, companyId, signal, true);
    if (status < 200 || status >= 300) throw new ApiError(`GET ${path} failed (${status}).`, status, errorCode(json));
    // The server names the next page in X-Next-After; no header: this is the last page (spec slice-1-hardening H13).
    const rawSummary = headers.get(QUERY_SUMMARY_HEADER);
    let summary: Record<string, unknown> | null = null;
    if (rawSummary) {
      try {
        const parsed: unknown = JSON.parse(rawSummary);
        if (typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)) {
          summary = parsed as Record<string, unknown>;
        }
      } catch {
        summary = null;
      }
    }
    return {
      rows: Array.isArray(json) ? (json as Record<string, unknown>[]) : [],
      nextAfter: headers.get(NEXT_PAGE_HEADER),
      ...(summary !== null ? { summary } : {}),
    };
  }

  async lookup(entity: string, text: string, companyId: string, filters?: Record<string, string>, limit?: number): Promise<LookupOption[]> {
    // The lookup's filters (spec ui-polish U35), e.g. partyId: the server refuses names the lookup does not declare.
    const query = new URLSearchParams({ q: text, ...(filters ?? {}), ...(limit !== undefined ? { limit: String(limit) } : {}) });
    const json = await this.getJson(`/lookup/${encodeURIComponent(entity)}?${query.toString()}`, companyId);
    return Array.isArray(json) ? (json as LookupOption[]) : [];
  }

  async getDocumentStatus(documentType: string, number: string, companyId: string): Promise<DocumentStatus | null> {
    const path = `/documents/${encodeURIComponent(documentType)}/${encodeURIComponent(number)}`;
    const { status, json } = await this.request('GET', path, undefined, companyId);
    if (status === 404) return null;
    if (status < 200 || status >= 300 || typeof json !== 'object' || json === null) throw new ApiError(`GET ${path} failed (${status}).`, status);
    return json as DocumentStatus;
  }

  async downloadAttachment(attachmentId: string, companyId: string): Promise<Blob> {
    const path = `/attachments/${encodeURIComponent(attachmentId)}/content`;
    const headers: Record<string, string> = { [COMPANY_HEADER]: companyId };
    const token = await this.options.getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await this.fetchImpl(`${this.options.baseUrl}${path}`, { method: 'GET', headers });
    if (response.status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    if (!response.ok) throw new ApiError(`GET ${path} failed (${response.status}).`, response.status);
    return response.blob();
  }

  /**
   * POST /bank/statements (spec bank-web BW60, BW64, BW65): the file as multipart field `file` (the browser sets the
   * boundary, so no Content-Type is written here), `?simulate=true` for the preview. Amounts stay exact; a refusal with
   * typed errors rejects with StatementUploadError.
   */
  async uploadBankStatement(file: Blob, fileName: string, companyId: string, options: { simulate: boolean }): Promise<StatementUpload> {
    const path = options.simulate ? '/bank/statements?simulate=true' : '/bank/statements';
    const form = new FormData();
    form.append('file', file, fileName);
    const headers: Record<string, string> = { Accept: 'application/json', [COMPANY_HEADER]: companyId };
    const token = await this.options.getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await this.fetchImpl(`${this.options.baseUrl}${path}`, { method: 'POST', headers, body: form });
    if (response.status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    const text = await response.text();
    let json: unknown = null;
    try {
      json = parseJsonExact(text);
    } catch {
      throw new ApiError(`Unexpected response from POST /bank/statements (${response.status}).`, response.status);
    }
    if (response.ok) return adaptStatementUpload(json);
    const raw = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).errors : undefined;
    const errors = Array.isArray(raw) ? raw.map(adaptError).filter((e): e is TypedError => e !== null) : [];
    if (errors.length > 0) throw new StatementUploadError(`POST /bank/statements was refused (${response.status}).`, response.status, errors);
    throw new ApiError(`POST /bank/statements failed (${response.status}).`, response.status);
  }

  /** GET a record's file (spec bank-web BW51) with the token and the company; the name comes from Content-Disposition. */
  async download(path: string, companyId: string): Promise<DownloadedFile> {
    const headers: Record<string, string> = { [COMPANY_HEADER]: companyId };
    const token = await this.options.getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await this.fetchImpl(`${this.options.baseUrl}${path}`, { method: 'GET', headers });
    if (response.status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    if (!response.ok) throw new ApiError(`GET ${path} failed (${response.status}).`, response.status);
    return { blob: await response.blob(), fileName: fileNameFromDisposition(response.headers.get('Content-Disposition')) };
  }

  /** GET /documents/logo (spec invoice-logo-and-address B, #503): only the answer `company-logo.not-set` means "no logo". */
  async getCompanyLogo(companyId: string): Promise<CompanyLogoRead> {
    const response = await this.companyLogo('GET', companyId);
    if (response.ok) return { ok: true, logo: await response.blob() };
    const error = await this.refusalOf(response, 'GET /documents/logo');
    return error.code === LOGO_NOT_SET ? { ok: true, logo: null } : { ok: false, error };
  }

  /** POST /documents/logo (spec invoice-logo-and-address B, #503): 202, a change that waits for approval, is an answer too. */
  async uploadCompanyLogo(file: File, companyId: string): Promise<CompanyLogoUpload> {
    const form = new FormData();
    form.append('file', file, file.name);
    const response = await this.companyLogo('POST', companyId, form);
    if (response.ok) return { ok: true, uploaded: (await response.json()) as CompanyLogoUploaded };
    return { ok: false, error: await this.refusalOf(response, 'POST /documents/logo') };
  }

  /**
   * GET /documents/logo/approvals/{approvalId} (spec invoice-logo-and-address CL39-CL46, #920): the picture of a logo change
   * that waits for approval. A 404 `approval.not-pending` or `approval.not-found` means that nothing waits any more.
   */
  async getWaitingCompanyLogo(approvalId: string, companyId: string): Promise<CompanyLogoRead> {
    const response = await this.companyLogo('GET', companyId, undefined, `/approvals/${encodeURIComponent(approvalId)}`);
    if (response.ok) return { ok: true, logo: await response.blob() };
    const error = await this.refusalOf(response, 'GET /documents/logo/approvals/{approvalId}');
    return response.status === 404 && NO_LONGER_WAITING.has(error.code) ? { ok: true, logo: null } : { ok: false, error };
  }

  /** The logo routes, `/documents/logo` and below it. No Content-Type: the browser writes the multipart boundary itself. */
  private async companyLogo(method: 'GET' | 'POST', companyId: string, body?: FormData, below = ''): Promise<Response> {
    const headers: Record<string, string> = { [COMPANY_HEADER]: companyId };
    const token = await this.options.getToken();
    if (token) headers.Authorization = `Bearer ${token}`;
    const response = await this.fetchImpl(`${this.options.baseUrl}/documents/logo${below}`, { method, headers, body });
    if (response.status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    return response;
  }

  /** The first typed error of a refused answer, of any status; an answer without one rejects. */
  private async refusalOf(response: Response, what: string): Promise<TypedError> {
    let body: unknown = null;
    try {
      body = JSON.parse(await response.text());
    } catch {
      // Not our answer (a proxy's page, say): the status is all there is.
    }
    const errors = typeof body === 'object' && body !== null ? (body as { errors?: unknown }).errors : undefined;
    const error = Array.isArray(errors) ? adaptError(errors[0]) : null;
    if (error) return error;
    throw new ApiError(`${what} failed (${response.status}).`, response.status);
  }

  /**
   * POST /attachments/content (spec file-upload FU1-FU8): the file as the multipart field `file`. XMLHttpRequest, not
   * fetch, because only it reports upload progress. 200/201 resolve the stored content, a typed refusal resolves the
   * error, and 401, a network failure or an answer without typed errors reject.
   */
  async uploadAttachmentContent(file: File, companyId: string, onProgress?: (sent: number, total: number) => void): Promise<UploadOutcome> {
    const path = '/attachments/content';
    const token = await this.options.getToken();
    const body = new FormData();
    body.append('file', file, file.name);
    const { status, text } = await new Promise<{ status: number; text: string }>((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      xhr.open('POST', `${this.options.baseUrl}${path}`);
      // No Content-Type: the browser writes the multipart boundary itself.
      xhr.setRequestHeader('Accept', 'application/json');
      if (token) xhr.setRequestHeader('Authorization', `Bearer ${token}`);
      xhr.setRequestHeader(COMPANY_HEADER, companyId);
      if (onProgress) {
        xhr.upload.addEventListener('progress', (event) => {
          if (event.lengthComputable) onProgress(event.loaded, event.total);
        });
      }
      xhr.addEventListener('load', () => resolve({ status: xhr.status, text: typeof xhr.responseText === 'string' ? xhr.responseText : '' }));
      xhr.addEventListener('error', () => reject(new ApiError(`POST ${path} failed: the network did not answer.`, 0)));
      xhr.addEventListener('abort', () => reject(new ApiError(`POST ${path} was cancelled.`, 0)));
      xhr.addEventListener('timeout', () => reject(new ApiError(`POST ${path} timed out.`, 0)));
      xhr.send(body);
    });
    if (status === 401) {
      this.options.onUnauthorized?.();
      throw new ApiError('Not signed in.', 401);
    }
    let json: unknown = null;
    let parsed = true;
    try {
      json = text.trim() === '' ? null : JSON.parse(text);
    } catch {
      parsed = false;
    }
    if ((status === 200 || status === 201) && isUploadedContent(json)) return { ok: true, content: json };
    const errors = typeof json === 'object' && json !== null ? (json as { errors?: unknown }).errors : undefined;
    const first: unknown = Array.isArray(errors) ? errors[0] : undefined;
    if (status >= 400 && status < 500 && typeof first === 'object' && first !== null && typeof (first as { code?: unknown }).code === 'string') {
      return { ok: false, error: first as TypedError };
    }
    // A proxy or the server's own request limit answers 413 without our body: the same refusal, never a futile retry.
    if (status === 413) return { ok: false, error: { code: UPLOAD_TOO_LARGE, field: 'file', message: 'The file is larger than 50 MB.' } };
    if (!parsed) throw new ApiError(`Unexpected response from ${path} (${status}).`, status);
    throw new ApiError(`POST ${path} failed (${status}).`, status);
  }

  async getRecord(entity: string, id: string, companyId: string): Promise<RecordData | null> {
    const path = `/records/${encodeURIComponent(entity)}/${encodeURIComponent(id)}`;
    const { status, json } = await this.request('GET', path, undefined, companyId, undefined, true);
    if (status === 404) return null;
    if (status < 200 || status >= 300) throw new ApiError(`GET ${path} failed (${status}).`, status);
    return adaptRecord(json);
  }

  async history(stream: string, companyId: string): Promise<RecordHistory> {
    const slash = stream.indexOf('/');
    if (slash <= 0) throw new ApiError(`Not a stream id: ${stream}.`, 0);
    const path = `/history/${encodeURIComponent(stream.slice(0, slash))}/${encodeURIComponent(stream.slice(slash + 1))}?includeFreeText=true`;
    return adaptHistory(await this.getJson(path, companyId, true));
  }

  async explain(target: ExplainTarget, companyId: string, page?: { after?: string; maxEntries?: number }): Promise<Explanation | null> {
    const { status, json } = await this.request('POST', '/explain', serializeExplainRequest(target, page), companyId, undefined, true);
    if (status === 404) return null;
    if (status < 200 || status >= 300) throw new ApiError(`POST /explain failed (${status}).`, status);
    return adaptExplanation(json);
  }

  /** GET /me/commands (spec ui-permissions U66): the command names of `{ commands: [...] }`; throws when the read fails. */
  async getMyCommands(companyId: string): Promise<string[]> {
    const json = await this.getJson('/me/commands', companyId);
    const commands = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).commands : undefined;
    if (!Array.isArray(commands)) throw new ApiError('Unexpected response from /me/commands.', 200);
    return commands.filter((name): name is string => typeof name === 'string');
  }

  // ---- VAT returns (spec vat-returns-web, #373; the hosted routes GET /vat/periods...) ----

  /** A tax period read: the body exactly (parseJsonExact); a typed 400, 403, 404 or 503 rejects with VatReturnsRequestError. */
  private async vatRead<T>(path: string, adapt: (json: unknown) => T, companyId: string, signal?: AbortSignal): Promise<T> {
    const { status, json } = await this.request('GET', path, undefined, companyId, signal, true);
    if (status >= 200 && status < 300) return adapt(json);
    const raw = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).errors : undefined;
    const errors = Array.isArray(raw) ? raw.map(adaptError).filter((e): e is TypedError => e !== null) : [];
    if ((status === 400 || status === 403 || status === 404 || status === 503) && errors.length > 0) {
      throw new VatReturnsRequestError(`GET ${path} was refused (${status}).`, status, errors);
    }
    throw new ApiError(`GET ${path} failed (${status}).`, status);
  }

  /** GET /vat/periods (spec vat-returns-web VR50). */
  listTaxPeriods(companyId: string, signal?: AbortSignal): Promise<TaxPeriodSummary[]> {
    return this.vatRead('/vat/periods', adaptTaxPeriodList, companyId, signal);
  }

  /** GET /vat/periods/{returnCode}/{periodStart} (spec vat-returns-web VR52). */
  getTaxPeriod(returnCode: string, periodStart: string, companyId: string, signal?: AbortSignal): Promise<TaxPeriodDetail> {
    return this.vatRead(`/vat/periods/${encodeURIComponent(returnCode)}/${encodeURIComponent(periodStart)}`, adaptTaxPeriodDetail, companyId, signal);
  }

  /** GET /vat/reconciliation/{returnCode}?from&to (spec standard-reports section 5, #95); read and refused as a report. */
  vatReconciliation(returnCode: string, params: VatReconciliationParams, companyId: string, signal?: AbortSignal): Promise<VatReconciliationReport> {
    return this.report('GET', vatReconciliationPath(returnCode, params), adaptVatReconciliation, companyId, undefined, signal);
  }

  // ---- The annual report (spec annual-report section 7, #89; the reporting routes GET /annual-reports...) ----

  /** An annual report read: the body exactly (parseJsonExact); a typed 400, 403, 404 or 503 rejects with AnnualReportRequestError. */
  private async annualReportRead<T>(path: string, adapt: (json: unknown) => T, companyId: string, signal?: AbortSignal): Promise<T> {
    const { status, json } = await this.request('GET', path, undefined, companyId, signal, true);
    if (status >= 200 && status < 300) return adapt(json);
    const raw = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).errors : undefined;
    const errors = Array.isArray(raw) ? raw.map(adaptError).filter((e): e is TypedError => e !== null) : [];
    if ((status === 400 || status === 403 || status === 404 || status === 503) && errors.length > 0) {
      throw new AnnualReportRequestError(`GET ${path} was refused (${status}).`, status, errors);
    }
    throw new ApiError(`GET ${path} failed (${status}).`, status);
  }

  /** GET /annual-reports (AR71): the definitions offered, and the fiscal years with their filings. */
  listAnnualReports(companyId: string, signal?: AbortSignal): Promise<AnnualReportList> {
    return this.annualReportRead('/annual-reports', adaptAnnualReportList, companyId, signal);
  }

  /** GET /annual-reports/{definition}/{fiscalYearStart}?on= (AR60). */
  getAnnualReport(definition: string, fiscalYearStart: string, on: string, companyId: string, signal?: AbortSignal): Promise<AnnualReportPreview> {
    return this.annualReportRead(annualReportPath(definition, fiscalYearStart, on), adaptAnnualReportPreview, companyId, signal);
  }

  /** GET /annual-reports/{definition}/mapping?fiscalYearStart= (AR63). */
  getAnnualReportMapping(definition: string, fiscalYearStart: string, companyId: string, signal?: AbortSignal): Promise<AnnualReportMapping> {
    return this.annualReportRead(annualReportMappingPath(definition, fiscalYearStart), adaptAnnualReportMapping, companyId, signal);
  }

  // ---- System and modules (spec system-modules §5, #408) ----

  /** GET /system/modules (spec system-modules SM34): the adapted answer; a refusal or a body that is not the record rejects. */
  async getSystemModules(companyId: string, signal?: AbortSignal): Promise<SystemModules> {
    const { status, json } = await this.request('GET', '/system/modules', undefined, companyId, signal);
    if (status < 200 || status >= 300) throw new ApiError(`GET /system/modules failed (${status}).`, status);
    return adaptSystemModules(json);
  }

  async getPrincipal(id: string, companyId: string): Promise<Principal | null> {
    const path = `/principals/${encodeURIComponent(id)}`;
    const { status, json } = await this.request('GET', path, undefined, companyId);
    if (status === 404) return null;
    if (status < 200 || status >= 300) throw new ApiError(`GET ${path} failed (${status}).`, status);
    return adaptPrincipal(json);
  }

  // ---- Home key figures (spec home-key-figures, #403; the home module's GET /home/key-figures) ----

  /** The key figures as of `asOf` (the company's today when left out): the body exactly; a typed 400, 403 or 404 rejects with KeyFiguresRequestError. */
  async keyFigures(companyId: string, options: { asOf?: string } = {}, signal?: AbortSignal): Promise<KeyFigures> {
    const path = options.asOf ? `/home/key-figures?asOf=${encodeURIComponent(options.asOf)}` : '/home/key-figures';
    const { status, json } = await this.request('GET', path, undefined, companyId, signal, true);
    if (status >= 200 && status < 300) return adaptKeyFigures(json);
    const raw = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).errors : undefined;
    const errors = Array.isArray(raw) ? raw.map(adaptError).filter((e): e is TypedError => e !== null) : [];
    if ((status === 400 || status === 403 || status === 404) && errors.length > 0) {
      throw new KeyFiguresRequestError(`GET ${path} was refused (${status}).`, status, errors);
    }
    throw new ApiError(`GET ${path} failed (${status}).`, status);
  }

  // ---- Reports (spec reports-and-navigation-ui, #365; the reporting routes R81-R84) ----

  /**
   * A report read: the body exactly (parseJsonExact); a typed 400, 403, 404 or 503 rejects with ReportRequestError, a 503
   * (a busy server) with the seconds of its Retry-After.
   */
  private async report<T>(method: 'GET' | 'POST', path: string, adapt: (json: unknown) => T, companyId: string, body?: string, signal?: AbortSignal): Promise<T> {
    const { status, json, headers } = await this.request(method, path, body, companyId, signal, true);
    if (status >= 200 && status < 300) return adapt(json);
    const raw = typeof json === 'object' && json !== null ? (json as Record<string, unknown>).errors : undefined;
    const errors = Array.isArray(raw) ? raw.map(adaptError).filter((e): e is TypedError => e !== null) : [];
    if ((status === 400 || status === 403 || status === 404 || status === 503) && errors.length > 0) {
      throw new ReportRequestError(`${method} ${path} was refused (${status}).`, status, errors, status === 503 ? retryAfterSeconds(headers) : undefined);
    }
    throw new ApiError(`${method} ${path} failed (${status}).`, status);
  }

  listReports(companyId: string, signal?: AbortSignal): Promise<ReportCatalogEntry[]> {
    return this.report('GET', '/reports', adaptReportCatalog, companyId, undefined, signal);
  }

  runReport(code: string, params: StatementParams, companyId: string, signal?: AbortSignal): Promise<ReportResult> {
    return this.report('GET', `/reports/run/${encodeURIComponent(code)}?${statementSearch(params).toString()}`, adaptReportResult, companyId, undefined, signal);
  }

  glDetail(params: GlDetailParams, companyId: string, signal?: AbortSignal): Promise<GlDetailPage> {
    return this.report('GET', `/reports/gl-detail?${glDetailSearch(params).toString()}`, adaptGlDetailPage, companyId, undefined, signal);
  }

  agedReport(kind: 'receivables' | 'payables', params: AgedParams, companyId: string, signal?: AbortSignal): Promise<AgedReport> {
    return this.report('GET', `/reports/aged/${encodeURIComponent(kind)}?${agedSearch(params).toString()}`, adaptAgedReport, companyId, undefined, signal);
  }

  explainReportCell(query: ReportCellQuery, companyId: string, maxLines?: number): Promise<CellExplanation> {
    // The cell's query goes back exactly as the result carried it (RN20).
    const body = JSON.stringify(maxLines === undefined ? { query } : { query, maxLines });
    return this.report('POST', '/reports/explain', adaptCellExplanation, companyId, body);
  }
}

/** The seconds a Retry-After names; undefined without the header, and when it names a date instead. */
function retryAfterSeconds(headers: Headers): number | undefined {
  const text = headers.get('Retry-After')?.trim() ?? '';
  return /^\d+$/.test(text) ? Number(text) : undefined;
}

/** A principal from the wire; null when the body is not one. */
function adaptPrincipal(raw: unknown): Principal | null {
  if (typeof raw !== 'object' || raw === null) return null;
  const r = raw as Record<string, unknown>;
  if (typeof r.id !== 'string' || typeof r.name !== 'string') return null;
  const kind = r.kind === 'agent' || r.kind === 'plugin' ? r.kind : 'person';
  return {
    id: r.id,
    kind,
    name: r.name,
    email: typeof r.email === 'string' ? r.email : null,
    onBehalfOf: adaptPrincipal(r.onBehalfOf),
  };
}

/** True when the route's answer has the members of `UploadedContent`. */
function isUploadedContent(raw: unknown): raw is UploadedContent {
  if (typeof raw !== 'object' || raw === null) return false;
  const r = raw as Record<string, unknown>;
  return typeof r.sha256 === 'string' && typeof r.length === 'number' && typeof r.mediaType === 'string' && typeof r.fileName === 'string' && typeof r.duplicate === 'boolean';
}
