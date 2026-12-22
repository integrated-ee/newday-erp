import type { ReactNode } from 'react';
import type { ApiClient } from '../api/client';
import type { DocumentsClient } from '../api/documents';
import type { CommandMeta, CommandResult, QueryMeta, RecordMeta, SuggestedCommand } from '../contracts/types';
import type { CommitLanding } from '../shell/landing';
import type { ListParams } from './listParams';
import type { ViewDefinition } from './viewDefinition';

/**
 * Renders a command as a form from its metadata (U2) or from a designed view, and runs it.
 * Exported as `FormRenderer` from `src/views/FormRenderer.tsx`.
 */
export interface FormRendererProps {
  command: CommandMeta;
  /** A designed form view for this command. Invalid views are ignored (with a notice) and the generated form is shown. */
  view?: ViewDefinition;
  /**
   * The view's draft command (`ViewDefinition.draft`, docs/specs/sales-invoice-drafts.md, #350), given only when the session
   * permits it. Without it the form ignores the view's `draft` and has no *Save draft* button.
   */
  draftCommand?: CommandMeta;
  client: ApiClient;
  companyId: string;
  /** Currency for money fields whose currency field is empty (the company's base currency). */
  currency?: string;
  /**
   * The company's IANA time zone: date shortcuts (`t`, `+3`) and `$today` defaults resolve "today" in it (#222,
   * spec company-time-zone W1–W3). Absent: the browser's zone.
   */
  timeZone?: string;
  /**
   * The company has no time zone, so "today" is the browser's: a form with a date field says so in a note naming the
   * browser's zone (spec company-time-zone W4–W5).
   */
  browserZoneNote?: boolean;
  /** Available width in px; when omitted the renderer measures its container (1280 when it cannot). */
  width?: number;
  /** Prefilled values by field name. */
  initialValues?: Record<string, unknown>;
  /**
   * Fields shown read-only with their prefilled value and still sent, e.g. the record's own reference on
   * a record action (spec slice-1-hardening H15): an Edit form must not be able to switch to another record.
   */
  lockedFields?: readonly string[];
  /** The person picked a suggested next command from an error. */
  onSuggestion?: (suggestion: SuggestedCommand) => void;
  /** Label for a contract name (used on suggestion buttons). */
  commandLabel?: (command: string) => string;
  /** Called after a committed execute. */
  onDone?: (result: CommandResult) => void;
  /** Delay between a field commit and the live simulate call, in ms. Default 150. */
  simulateDelay?: number;
  /**
   * Simulate once as soon as the form opens (for flows that open prefilled, e.g. a credit memo from an
   * invoice), so the preview shows without the person leaving a field first.
   */
  simulateOnOpen?: boolean;
  /**
   * The prefilled values are a record as it is stored (a record's action, `prefillFor`): a line cell that still holds
   * the record's value counts as filled, also empty text the record holds (a budget line stored with an empty
   * description, #360 item 3), so it neither holds back the simulation nor is marked "Required."; the server judges it.
   * Values a caller drafted (a list action's lines) are checked as typed ones.
   */
  prefilledFromRecord?: boolean;
  /**
   * Record types: after a commit, the first event whose stream belongs to one of them gets a link
   * "Open {label} {number or title}" that calls `onOpenRecord(entity, key)`.
   */
  records?: readonly RecordMeta[];
  onOpenRecord?: (entity: string, id: string) => void;
  /**
   * The catalog's queries: a view's `queryPreview` (production-web.md mechanism 5) is checked against them and shows
   * the query's columns. Without them the preview's query is not checked and the panel shows the rows' members.
   */
  queries?: readonly QueryMeta[];
  /**
   * After a commit that made or changed a record of `records`, the page goes there instead of showing the result
   * (spec ui-polish U50-U52): called once with the landing (`landingAfterCommit`). A commit without a record stays on
   * the result. Without it the result is shown as before.
   */
  onLanding?: (landing: CommitLanding) => void;
  /** The record a record action was started from: the commit lands there when it changed that record (`landingAfterCommit`). */
  landingOrigin?: { entity: string; id: string };
  /**
   * The fields that carry the version of `landingOrigin` (the record action's `$version` prefill, e.g. `expectedVersion`).
   * When an earlier send of the form whose answer was lost turns out to have changed that record, they take its new
   * version, so the next press sends what is on the form (review 3 of #871).
   */
  versionFields?: readonly string[];
  /**
   * Called when the form becomes dirty (a value differs from what it opened with, defaults and prefills
   * included) or clean again (committed, or a new entry started). The page asks before leaving a dirty
   * form (#237, spec form-usability F12–F17).
   */
  onDirtyChange?: (dirty: boolean) => void;
  /**
   * Uploads source documents on a form whose view says `attachments: true` (spec file-upload FU35-FU41). Given only when
   * the person may run `attachment.add`; without it, or without `uploadAttachmentContent`, the form has no such section.
   */
  documents?: DocumentsClient;
  /**
   * Puts the cursor in the first editable field when the form opens (F29). Default true: the form is the
   * page's main content. A form embedded beside other content passes false.
   */
  autoFocus?: boolean;
}

/** Renders a grid view of a query's rows. Exported as `GridViewRenderer` from `src/views/GridViewRenderer.tsx`. */
export interface GridViewRendererProps {
  query: QueryMeta;
  view?: ViewDefinition;
  client: ApiClient;
  companyId: string;
  /** Currency of money columns when the rows do not carry one (the company's base currency). */
  currency?: string;
  /** Called with the row when a person opens it. */
  onOpen?: (row: Record<string, unknown>) => void;
  /**
   * Amount columns whose field has `hints.explain` become explainable (Explain from a report cell):
   * clicking opens the explain panel, whose source documents open with `onOpenRecord`.
   */
  records?: readonly RecordMeta[];
  commandLabel?: (command: string) => string;
  onOpenRecord?: (entity: string, id: string) => void;
  /** Page actions next to the title, e.g. a link to the list entity's create command. */
  actions?: ReactNode;
  /**
   * The address of a row's record (spec list-usability LU56), e.g. `/records/sales-invoice/SI-1`: the first visible cell
   * becomes a real link, so Ctrl+click and the middle button open it in a new tab. Without it rows are not links.
   */
  rowHref?: (row: Record<string, unknown>) => string | undefined;
  /**
   * The list's search, sort and filters as the address holds them (LU59, LU60): `q`, `sort`, and the view's filters
   * (`status`, `postingDateFrom`, …). Given, the renderer is controlled and reports changes with `onParamsChange`;
   * absent, it keeps them itself, starting empty.
   */
  params?: ListParams;
  /** Called with the new parameters when the person changes the search, the sort or a filter (LU60). */
  onParamsChange?: (params: ListParams) => void;
}
