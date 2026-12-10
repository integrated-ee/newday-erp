import type { ReactNode } from 'react';
import type { ApiClient } from '../api/client';
import type { DocumentsClient } from '../api/documents';
import type { DownloadClient } from '../api/downloads';
import type { PlanClient } from '../api/plans';
import type { CommandMeta, ExplainTarget, QueryMeta, RecordAction, RecordData, RecordHistory, RecordMeta } from '../contracts/types';

// Component contracts of the record engine (#118) and the explain panel (#119).
// Every component reads the UI language from I18nProvider and uses only the design tokens.

/**
 * One record: header (kind, title, number, status, primary fields as facts, actions), and the tabs
 * "Details" and, when `meta.history`, "History" (ARIA tabs; arrow keys move between them).
 *
 * Details shows the remaining visible fields as a definition list, every `lines` field as a read-only
 * table, the document's journal entries when `meta.journal` (explain of the number field, each line
 * amount explainable), and every related list (`client.query(related.query, companyId, { [filter]: id })`)
 * with its rows opening their record. Amounts whose field has `hints.explain` are `ExplainableAmount`s
 * that open the `ExplainPanel`. A reference value whose entity has a record type links to that record.
 *
 * History loads `client.history(record.stream, companyId)` when the tab is first opened and shows
 * a `HistoryTable`.
 *
 * While loading it shows "Loading…"; a missing record (getRecord → null) shows "This record does not exist.".
 */
export interface RecordViewProps {
  meta: RecordMeta;
  id: string;
  client: ApiClient;
  companyId: string;
  /** Every record type (to link references, related rows and explain source documents). */
  records: readonly RecordMeta[];
  /** Queries, for related lists' columns. */
  queries: readonly QueryMeta[];
  /** Commands, for action labels and prefill (actions whose command is missing are not offered). */
  commands: readonly CommandMeta[];
  /** Currency of amounts when the record has no `currency` value (the company's base currency). */
  currency?: string;
  /** Label for a contract name (history and explain show commands by label). */
  commandLabel: (command: string) => string;
  /** The person chose an action; `prefill` is `prefillFor(...)` of it. */
  onAction: (action: RecordAction, prefill: Record<string, unknown>) => void;
  /** Opens another record (related rows, references, explain source documents). */
  onOpenRecord: (entity: string, id: string) => void;
  /** ISO date for `$today` prefills; defaults to the browser's today. */
  today?: string;
  /**
   * Rendered documents and attachment content (spec documents D46-D49). Used when `meta.document` is set (the
   * "PDF" section on Details) or `meta.attachments` (the Attachments tab); without it neither is shown.
   */
  documents?: DocumentsClient;
  /** Downloads the record's files (`meta.downloads`, spec bank-web BW51); without it no download is offered. */
  downloads?: DownloadClient;
  /**
   * The person may store new files (the route operation `attachment.upload`, spec file-upload decision 12). The
   * Attachments tab uploads only when this and `attachment.add` (in `commands`) are permitted. Default true: a caller
   * that does not know the operation leaves the decision to `attachment.add`.
   */
  uploadPermitted?: boolean;
  /** Called with the record's title once it is loaded, or null when the record does not exist (the tab title, U53). */
  onLoaded?: (title: string | null) => void;
  /** Moves the focus to the record's heading once it is shown (after landing on it from a commit, spec ui-polish U50). */
  focusTitle?: boolean;
  /** Runs plans (a record action with `each`, spec operations-web OW55); without it such an action says it is not available. */
  plans?: PlanClient;
  /** `limits.planMaxSteps` of the UI metadata (OW58, OW59); undefined: the server does not say, and `each` actions are not available. */
  planMaxSteps?: number;
  /** Shown under "This record does not exist.": the way back (its list, or home; U55). */
  notFound?: ReactNode;
}

/**
 * The History tab's table: one row per change, oldest first. Columns "When" (date and time in the
 * UI language), "Who" (a person's id; an agent as the tag "Agent · {id}" followed by "for {onBehalfOf}"
 * when it acted for someone), "Command" (`commandLabel(command)`; "Data migration" when there is none),
 * "Changes" (one line per changed field: "{field label}: {before} → {after}", values formatted like the
 * record's fields; the first change of a record shows its after values only) and "Reason".
 * No changes shows "No changes yet.".
 */
export interface HistoryTableProps {
  history: RecordHistory;
  meta: RecordMeta;
  commandLabel: (command: string) => string;
  /**
   * Restore a version (spec slice-1-hardening H16, H17): when given, every row but the current version
   * offers "Restore this version", which calls this with the row's version (`toVersion`).
   */
  onRestore?: (version: number) => void;
}

/**
 * The explain panel: a dialog titled "Explain" with `title` under it. Loads `client.explain(target)`
 * when opened and shows the amount (with currency) and the entry count, then one block per entry:
 * posting date, document number (a link to the source document's record when one of
 * `entry.command.streams` belongs to a record type: `onOpenRecord(entity, key)`), description, the
 * command by label, who (person, or "Agent · {id}" and "for {person}"), when it committed, the reason
 * and the evidence (sources), and the entry's lines (account, description, debit, credit) whose amounts
 * are buttons that drill into that line (`{ kind: 'line', sequence, line: index }`).
 *
 * A line target shows the line and its facts table ("Fact", "Value"; decimal values formatted for the
 * UI language, ISO dates as dates). "Back" returns to the previous target; "Show more entries" loads the
 * next page when the explanation is truncated; "Close" and Escape close it. A missing target
 * (explain → null) shows "Nothing to explain: the target does not exist."; a failure shows
 * "Could not load the explanation.".
 */
export interface ExplainPanelProps {
  /** Null: closed. */
  target: ExplainTarget | null;
  /** What is explained, in words, e.g. "Balance — Põhja Puit OÜ" or "Total — SI-1". */
  title: string;
  client: ApiClient;
  companyId: string;
  records: readonly RecordMeta[];
  commandLabel: (command: string) => string;
  onOpenRecord: (entity: string, id: string) => void;
  onClose: () => void;
}

/**
 * An amount that can be explained: a button showing the formatted amount (tabular figures, right
 * aligned by its container) whose accessible name is "Explain {label}: {amount}" (Estonian
 * "Selgita – {label}: {amount}"). `currency`, when given, is appended to the accessible name only.
 */
export interface ExplainableAmountProps {
  /** Canonical decimal; "" shows nothing and no button. */
  value: string;
  /** What the amount is, e.g. "Balance" or "Total". */
  label: string;
  /** Decimals to pad to (money: 2). */
  scale?: number;
  currency?: string;
  onExplain: () => void;
  /** -1 inside a grid row: the row is the Tab stop, the amount stays a mouse target (spec list-usability LU57). */
  tabIndex?: number;
}

/** Route data for pages: re-exported so tests can render pages with a fake session. */
export type { RecordData };
