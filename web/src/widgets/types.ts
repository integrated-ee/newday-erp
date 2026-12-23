import type { HTMLAttributes, ReactNode, RefAttributes } from 'react';
import type { JournalLine, SuggestedCommand, TypedError } from '../contracts/types';

// Component contracts of the Slice 1 widgets. Every widget reads the UI language from
// `I18nProvider` (src/i18n) and uses only the design tokens (src/styles/tokens.css).

/** Props shared by field widgets. Values are strings so decimals and dates stay exact. */
export interface FieldWidgetProps {
  /** DOM id of the input; the label points at it. */
  id: string;
  /** Visible label, already localized. */
  label: string;
  /** Marks the field required: a visible marker and aria-required. */
  required?: boolean;
  readOnly?: boolean;
  /** Typed errors for this field (U7): shown under the input, input gets aria-invalid and aria-describedby. */
  errors?: readonly TypedError[];
  /** Called when the person picks a suggested next command from an error. */
  onSuggestion?: (suggestion: SuggestedCommand) => void;
  /** Label for a contract name on suggestion buttons. */
  commandLabel?: (command: string) => string;
  /** Called when the field loses focus after a change (live simulate runs then, not per keystroke). */
  onCommit?: () => void;
  /** Help text under the input. */
  help?: string;
  /**
   * Number and date widgets report whether the typed text parses (false while it shows "Enter a
   * number"), so a form can refuse to post a value the person did not mean.
   */
  onInputValidity?: (valid: boolean) => void;
  /**
   * A picker reports a typed text whose search has not answered yet (#236): the promise settles once the
   * text is taken or marked "No match". A form waits for it before it posts.
   */
  onResolving?: (settled: Promise<void>) => void;
  /**
   * Keeps the label for assistive technology only: all of it (`true`: a cell of a lines grid, whose column header is
   * visible), or this end of it (a text: a cell of a line's card shows "Quantity" of "Quantity, Line 1", #950).
   */
  labelHidden?: boolean | string;
}

/** Plain text. */
export interface TextWidgetProps extends FieldWidgetProps {
  value: string;
  onChange: (value: string) => void;
  maxLength?: number;
  /**
   * Single-line text that wraps and grows instead of scrolling sideways (a line's description, #239). Enter
   * never inserts a line break.
   */
  wrap?: boolean;
}

/**
 * A number. `value` is a canonical decimal string ("1234.5") or "". While focused the input shows
 * what the person types; on blur it parses with `parseDecimalInput` and calls `onChange` with the
 * canonical value, or keeps the text and shows an "enter a number" message when it does not parse.
 * Unfocused, it shows `formatDecimal(value, locale, scale)` padded to `scale` (never rounded); without
 * `scale` it shows the value's own decimals without trailing zeros ("3.000" shows as "3"), so a
 * quantity reads as typed. Right-aligned, tabular figures. `integer` refuses decimals the same way.
 */
export interface NumberWidgetProps extends FieldWidgetProps {
  value: string;
  onChange: (value: string) => void;
  scale?: number;
  integer?: boolean;
}

/** Like NumberWidget, plus the currency code shown once after the input. Scale defaults to 2. */
export interface MoneyWidgetProps extends NumberWidgetProps {
  currency?: string;
}

/**
 * A calendar date. `value` is ISO "YYYY-MM-DD" or "". Unfocused it shows `formatDate(value, locale)`;
 * on blur it parses with `parseDateInput(text, today)` and calls `onChange` with ISO, or keeps the
 * text and shows an "enter a date" message.
 */
export interface DateWidgetProps extends FieldWidgetProps {
  value: string;
  onChange: (value: string) => void;
  /** ISO date used to complete partial input; defaults to the browser's today. */
  today?: string;
  /**
   * ISO date shown as the placeholder while the field is empty, e.g. the due date the simulation would
   * use (#238, spec form-usability F22). Never a value: the field stays empty and nothing is sent.
   */
  placeholderDate?: string;
}

export interface LookupOption {
  id: string;
  label: string;
  /** Second line, e.g. registration number. */
  detail?: string;
}

/**
 * Pick a record (or an enum value) by typing. ARIA combobox: typing calls `search` and lists the
 * options in a listbox; ArrowDown/ArrowUp move, Enter picks, Escape closes the list and keeps the
 * previous value. Picking calls `onChange` with the option. A "Show options" button next to the
 * input (pointer only; not in the tab order, ArrowDown does the same) lists every option, so the
 * field reads as a picker, not free text.
 */
export interface LookupWidgetProps extends FieldWidgetProps {
  value: LookupOption | null;
  onChange: (value: LookupOption | null) => void;
  search: (text: string) => Promise<LookupOption[]>;
  /** Shown while nothing is picked, e.g. the value the server will default ("Default: EU-SERVICES"). */
  placeholder?: string;
  /**
   * Why the picker cannot search yet (spec ui-polish U38), e.g. "Fill in Customer first.": nothing is asked, and the
   * list shows this text instead of options.
   */
  blocked?: string;
  /**
   * What the search depends on besides the text (e.g. the lookup's filters). When it changes, a search still running and
   * the answers of the previous one are dropped, so a typed code is never taken from the previous party's options.
   */
  searchKey?: string;
}

/** Picks several records; `value` holds the picked options (or plain ids) in the order picked. */
export interface MultiLookupWidgetProps extends Omit<LookupWidgetProps, 'value' | 'onChange'> {
  value: readonly (LookupOption | string)[];
  onChange: (value: LookupOption[]) => void;
}

export interface GridColumn {
  key: string;
  label: string;
  kind: 'text' | 'number' | 'money' | 'date' | 'tag';
  /** For money columns: shown once in the header, e.g. "Amount (EUR)". */
  currency?: string;
  /** Money: decimals to pad to (default 2). Number columns show their own decimals without trailing zeros. */
  scale?: number;
  /** Custom cell content (e.g. an explainable amount); the cell keeps its alignment. Clicks in it do not activate the row. */
  render?: (row: Record<string, unknown>) => ReactNode;
  /**
   * The rendered content stops the clicks it handles itself (a link to another record), so the cell lets every other
   * click through to the row (which may open or explain it). Without it a cell with `render` keeps all clicks.
   */
  ownClicks?: boolean;
  /** The header is a button that sorts the list by this column (spec list-usability LU51, LU52); see `GridProps.onSort`. */
  sortable?: boolean;
}

/** The column a list is sorted by and which way (spec list-usability LU51). */
export interface GridSort {
  key: string;
  direction: 'ascending' | 'descending';
}

/**
 * A read-only table: sticky header, compact rows, numbers and money right-aligned with tabular
 * figures and formatted for the locale, dates formatted. Rows are keyboard-focusable when
 * `onRowActivate` is given; Enter or click activates.
 */
export interface GridProps {
  caption: string;
  columns: readonly GridColumn[];
  rows: readonly Record<string, unknown>[];
  rowKey: (row: Record<string, unknown>) => string;
  onRowActivate?: (row: Record<string, unknown>) => void;
  /** Shown in place of rows when there are none. */
  emptyText?: string;
  /**
   * The address a row opens (spec list-usability LU56): the first column's cell is an `<a href>`; a plain click calls
   * `onRowActivate`, Ctrl/⌘+click and the middle button are the browser's (a new tab). Rows are one Tab stop with
   * arrow keys (LU57).
   */
  rowHref?: (row: Record<string, unknown>) => string | undefined;
  /**
   * The id of the element that names the table (the page heading, spec list-usability LU58). Given, the table has no
   * visible caption and is `aria-labelledby` it; otherwise `caption` is shown.
   */
  labelledBy?: string;
  /** The name of the scrolling box around the table (#955), where the section around the grid is named like the table. */
  boxLabel?: string;
  /** The column the rows are sorted by; its header gets `aria-sort` (LU51). */
  sort?: GridSort;
  /** Called with a sortable column's key when its header is clicked (LU52). */
  onSort?: (key: string) => void;
  /** `data-*` attributes of a row, e.g. `{ 'data-actor-kind': 'agent' }` so an agent's row can be styled (PV79). */
  rowData?: (row: Record<string, unknown>) => Record<`data-${string}`, string> | undefined;
}

/**
 * Journal lines with account, description, debit and credit, and a totals row (exact decimal sums).
 * Shows a "Balanced" tag when the totals are equal, otherwise a danger "Not balanced" tag.
 */
export interface JournalLinesTableProps {
  caption: ReactNode;
  lines: readonly JournalLine[];
  /** How many of the lines have a row; the totals and the balance are always those of all. All by default. */
  shown?: number;
  /** How a text of a line is written, for one that did not come from this company's own people; as it is by default. */
  text?: (text: string) => ReactNode;
  /** What else is said of a line, by its place, under its text. */
  details?: (index: number) => ReactNode;
  /** What else the row of a line has, by its place. */
  row?: (index: number) => HTMLAttributes<HTMLTableRowElement> & RefAttributes<HTMLTableRowElement>;
}

/** A titled group of fields laid out in `columns` columns (fieldset + legend when titled). */
export interface FormSectionProps {
  title?: string;
  columns: number;
  children: ReactNode;
}

/**
 * Shows typed errors: the message, the code, and when there is a suggestion its reason and a button
 * labelled with the suggested command (`commandLabel(name)` or the contract name) that calls
 * `onSuggestion`. `variant="summary"` renders a box with role="alert" and a heading;
 * `variant="inline"` renders compactly under a field.
 */
export interface ErrorDisplayProps {
  errors: readonly TypedError[];
  variant?: 'summary' | 'inline';
  /** The summary's heading instead of *Please fix the following*: what the errors are about (review 4 of #871). */
  title?: string;
  /** For inline errors: the id the input's aria-describedby points at. */
  id?: string;
  onSuggestion?: (suggestion: SuggestedCommand) => void;
  commandLabel?: (command: string) => string;
}

export type Tone = 'neutral' | 'accent' | 'success' | 'warning' | 'danger';

/** A small label: status, "Agent · name", "Simulated". Neutral by default; colour only carries meaning. */
export interface TagProps {
  tone?: Tone;
  children: ReactNode;
}

/** The top of a record or document: title (h1), optional number, status tag, key facts, actions. */
export interface RecordHeaderProps {
  /** What kind of record it is, shown small above the title, e.g. "Sales invoice". */
  kind?: string;
  title: string;
  number?: string;
  status?: { label: string; tone: Tone };
  facts?: readonly { label: string; value: ReactNode }[];
  actions?: ReactNode;
}
