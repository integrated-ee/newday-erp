import { IconChevronDown, IconChevronUp, IconPlus, IconTrash } from '@tabler/icons-react';
import { flushSync } from 'react-dom';
import { useContext, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, type FormEvent, type KeyboardEvent, type RefObject } from 'react';
import type { CommandMeta, CommandResult, FieldMeta, LocalizedText, RecordData, RecordMeta, SuggestedCommand, TypedError } from '../contracts/types';
import { browserTimeZone, companyToday } from '../format/date';
import { formatDecimal, isCanonicalDecimal } from '../format/decimal';
import { recordForStreams } from '../records/recordModel';
import { useI18n } from '../i18n';
import { PriceRuleMarker } from '../records/PriceRuleMarker';
import { EventLabelsContext, localizeError, ServerTextContext } from '../i18n/serverText';
import { ATTACHMENT_ADD, canUpload, FileDropZone, UploadList, useFileUploads, type StoredUpload } from '../records/AttachmentUpload';
import { foldText } from '../shell/paletteSearch';
import {
  DateWidget,
  ErrorDisplay,
  FormSection,
  JournalLinesTable,
  LookupWidget,
  MoneyWidget,
  MultiLookupWidget,
  NumberWidget,
  Tag,
  TextWidget,
  type LookupOption,
} from '../widgets';
import { FieldShell } from '../widgets/FieldShell';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { columnHeader } from '../widgets/Grid';
import { WarningList, warningFieldLabel } from '../widgets/WarningList';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { CheckboxGroupWidget, DateListWidget } from '../widgets/ListWidgets';
import { CodeLookup } from './CodeLookup';
import { ExactLookup } from './ExactLookup';
import { QueryPreviewPanel } from './QueryPreviewPanel';
import { widgetFor } from './catalog';
import { mapErrorsToFields, normalizeFieldPath } from './errors';
import { debitCreditBlock, debitCreditChild, debitCreditOf, debitCreditTotals, hasBoth, withDebitCredit } from './debitCredit';
import { buildPayload, CREDIT_KEY, DEBIT_KEY, emptyLine, givenRows, initialValues, newId, openingValues, ROW_KEY, type FormValues } from './formValues';
import { lookUpUnanswered, namedIds, outcomeOf, spendsIds, useBoundIds, type FoundSend, type NamedIds } from './commandIds';
import { FoundNotice } from './FoundNotice';
import { layoutForm, type LayoutItem } from './layout';
import { isVisibleField } from './layoutAlgorithm';
import type { FormRendererProps } from './rendererTypes';
import { applyFieldHints } from './fieldHints';
import { resolveLookupFilter } from './lookupFilter';
import { lineCard, lineColumns } from './lineColumns';
import { usePhone } from './usePhone';
import { landingAfterCommit, savedLanding, withDraftSaveWaits, withEarlierMayWait, type CommitLanding } from '../shell/landing';
import { DRAFT_ID, DRAFT_VERSION, validateView, type ViewDefinition, type ViewTotal, type ViewPreviewList } from './viewDefinition';

/** The options a line-number picker reads to show a prefilled line: the lookup's most (LookupDefinition.MaxLimit). */
const EXACT_LOOKUP_LIMIT = 100;

/** Measures the width available to the form; 1280 where it cannot be measured (tests, SSR). */
function useContainerWidth(fixed: number | undefined) {
  const ref = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(fixed ?? 1280);
  useLayoutEffect(() => {
    if (fixed !== undefined) {
      setWidth(fixed);
      return;
    }
    const element = ref.current;
    if (!element || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver((entries) => {
      const measured = entries[0]?.contentRect.width;
      if (measured) setWidth(measured);
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, [fixed]);
  return [ref, width] as const;
}

/**
 * Whether the Simulation panel has wrapped below the form (#222): the flex row wraps when the form's content
 * and the panel's minimum do not fit side by side, which CSS cannot report, so it is measured. Compared
 * horizontally, because the panel is sticky and moves vertically while scrolling.
 */
function usePreviewStacked(enabled: boolean, mainRef: RefObject<HTMLDivElement | null>) {
  const layoutRef = useRef<HTMLDivElement>(null);
  const previewRef = useRef<HTMLElement>(null);
  const [stacked, setStacked] = useState(false);
  useLayoutEffect(() => {
    const layout = layoutRef.current;
    if (!enabled || !layout || typeof ResizeObserver === 'undefined') return;
    const check = () => {
      const main = mainRef.current;
      const preview = previewRef.current;
      if (main && preview) setStacked(preview.getBoundingClientRect().left < main.getBoundingClientRect().right);
    };
    check();
    const observer = new ResizeObserver(check);
    observer.observe(layout);
    if (mainRef.current) observer.observe(mainRef.current);
    return () => observer.disconnect();
  }, [enabled, mainRef]);
  return { layoutRef, previewRef, stacked };
}

const domId = (command: string, path: string) => `f-${command}-${path}`.replace(/[^a-zA-Z0-9_-]/g, '-');
const lineKey = (row: FormValues, index: number) => String(row[ROW_KEY] ?? index);

/** The path of the line cell of this form that has the cursor, e.g. `lines[0].supplyDate`. */
function focusedCell(form: HTMLElement | null): string | null {
  const cell = document.activeElement?.closest<HTMLElement>('td[data-field]');
  const line = cell?.closest<HTMLElement>('tr[data-lines]');
  return cell && line && form?.contains(line) ? `${line.dataset.lines}[${line.dataset.index}].${cell.dataset.field}` : null;
}

interface PreviewState {
  running: boolean;
  result: CommandResult | null;
}

/** A committed posting whose source documents could not all be linked (spec file-upload FU39). */
interface Unlinked {
  result: CommandResult;
  /** The posted number, for the alert. */
  number: string;
  /** The files not linked: refused or failed (`reason`), or held for a person's approval (`waiting`, its approval id). */
  failures: { item: StoredUpload; reason: string; waiting?: string | undefined }[];
  /** What the result adds when it finishes (`CommitNote`). */
  notes: readonly CommitNote[];
}

/**
 * What a commit's result page and landing add (reviews 2 to 4 of #871): `earlierMayWait`, an earlier post of the form got
 * no answer and was not found committed, so it may still wait for approval, or may have been saved (a lookup answered 400
 * tells nothing); `draftSaveWaits`, a *Save draft* of the form waits for approval while its posting committed.
 */
type CommitNote = 'earlierMayWait' | 'draftSaveWaits';

/**
 * Earlier sends of the form whose answer was lost and that the lookup found committed when other content was to go out
 * (review 3 of #871): nothing else was sent, and the form says so with what is on it kept. `mayWait`: another unanswered
 * send was not found committed and may still wait for approval, or may have been saved; `versionUpdated`: they changed
 * the record the form was opened on, and nobody else did since, whose new version the form now holds, so the next press
 * sends its values; `via`: what was pressed; `shown` counts the finds, so each brings the notice into view.
 */
interface FoundEarlier {
  results: readonly CommandResult[];
  mayWait: boolean;
  versionUpdated: boolean;
  /** What was pressed: a post, or *Save draft*, which then saved no draft. */
  via: 'post' | 'draft';
  shown: number;
}

/**
 * The last post, or *Save draft* (`kind`), a policy rule held for a person's approval (#812, policy-engine decision 5):
 * nothing was committed, so the form stays with what was sent. `key` is the payload's (its ids bound to it,
 * commandIds.ts); `values` and `reason` as sent (no longer unsaved, the approval holds them); `earlier`: other approvals
 * sent from this form (a post or a draft save) that still wait; `lostMayWait`: an earlier post got no answer, was not
 * found committed and may wait too, or may have been saved (reviews 2 and 4 of #871); `shown` counts the hold answers,
 * so each one brings the notice into view.
 */
interface Held {
  kind: 'post' | 'draft';
  result: CommandResult;
  key: string;
  values: string;
  reason: string;
  earlier: number;
  lostMayWait: boolean;
  shown: number;
}

/** Renders a command as a form from metadata or a designed view, with live simulate and typed errors. */
export function FormRenderer({
  command: contractCommand,
  view,
  draftCommand,
  client,
  companyId,
  currency,
  timeZone,
  browserZoneNote = false,
  width: fixedWidth,
  initialValues: given,
  lockedFields,
  onSuggestion,
  commandLabel,
  onDone,
  simulateDelay = 150,
  simulateOnOpen = false,
  prefilledFromRecord = false,
  records,
  onOpenRecord,
  queries,
  onLanding,
  landingOrigin,
  versionFields = [],
  onDirtyChange,
  autoFocus = true,
  documents,
}: FormRendererProps) {
  const { t, text, locale } = useI18n();
  const serverText = useContext(ServerTextContext);
  const [containerRef, width] = useContainerWidth(fixedWidth);
  // Date shortcuts resolve against the company's today (#222); without a company time zone, the browser's.
  const today = companyToday(timeZone);

  // The view's draft command (docs/specs/sales-invoice-drafts.md, Web): only with its metadata, which the page gives when
  // the session permits the command. Without it the form ignores `draft` before checking the view, as it ignores a query
  // preview without the catalog's queries (production-web.md mechanism 5), so the designed form is still used.
  const draftMeta = view?.draft !== undefined && draftCommand?.name === view.draft ? draftCommand : undefined;
  const viewIssues = useMemo(() => {
    if (!view) return [];
    const checked: ViewDefinition = { ...view, ...(queries ? {} : { queryPreview: undefined }), ...(draftMeta ? {} : { draft: undefined }) };
    return validateView(checked, { version: '', commands: draftMeta ? [contractCommand, draftMeta] : [contractCommand], queries: queries ? [...queries] : [] });
  }, [view, contractCommand, queries, draftMeta]);
  const usableView = view && viewIssues.length === 0 ? view : undefined;
  /** The command *Save draft* runs, when the form has the button. */
  const saveDraftCommand = usableView ? draftMeta : undefined;
  /**
   * The draft the form was opened from (its prefilled `draftId`): an empty currency is not filled in, and amounts show no
   * currency code (spec sales-invoice-drafts, Web, DR83).
   */
  const openedDraft = draftIdOf(given);
  // A line-number picker's options per scope (entity, company, filters), fetched once and shared by every row of the
  // form (production-web.md mechanism 6, PW116); a failed fetch is forgotten so the next row asks again.
  const exactOptions = useRef(new Map<string, Promise<LookupOption[]>>());
  const [exactOptionsEpoch, setExactOptionsEpoch] = useState(0);
  const clearExactOptions = () => {
    if (exactOptions.current.size === 0) return;
    exactOptions.current.clear();
    setExactOptionsEpoch((n) => n + 1);
  };
  // The command as the designed view shows it (lookups and money the generated metadata does not say yet).
  const command = useMemo(() => applyFieldHints(contractCommand, usableView), [contractCommand, usableView]);
  // A command that needs a reason (spec provenance-and-activity-log PV51-PV54): its own reason member is required on the
  // form (asked once, sent in the member); otherwise the form asks for a Reason that travels as provenance.reason. The
  // reason never holds the preview back: a simulation without one only warns (open question 8).
  const reasonMember = command.requiresReason ? command.reasonField : undefined;
  const asksReason = command.requiresReason === true && reasonMember === undefined;
  // The command's hint (company-archive CA59): only when the form has no field to fill in (the Reason box aside), in
  // the person's language and never the other one. Hints on commands with fields are written for API callers.
  const commandHint = command.fields.some(isVisibleField) ? undefined : command.hint?.[locale]?.trim() || undefined;
  const formCommand = useMemo(
    () => (reasonMember ? { ...command, fields: command.fields.map((f) => (f.name === reasonMember ? { ...f, required: true } : f)) } : command),
    [command, reasonMember],
  );
  const layout = useMemo(() => layoutForm(formCommand, { width, view: usableView }), [formCommand, width, usableView]);
  /** A warning's field label in the UI language (spec command-warnings decision 14): the preview and the result page. */
  const warningLabel = (warning: TypedError) => {
    const label = warningFieldLabel(formCommand.fields, warning.field);
    return label ? text(label) : undefined;
  };
  // Lines whose signed amount the view enters as Debit and Credit (spec general-journal-ui §3).
  const debitCredit = useMemo(
    () =>
      command.fields.flatMap((field) => {
        const child = debitCreditChild(field, usableView);
        return child ? [{ lines: field.name, amount: child.name }] : [];
      }),
    [command, usableView],
  );
  /** Why Post is off for these values: a row with both a debit and a credit, or a difference that is not 0.00 (GJU34, GJU36). */
  const postBlock = (values: FormValues) =>
    debitCredit.map((d) => debitCreditBlock(Array.isArray(values[d.lines]) ? (values[d.lines] as FormValues[]) : [], d.amount)).find((b) => b !== null) ?? null;
  // A flow that opens prefilled to be simulated (a credit memo) always has the preview.
  const previewEnabled = command.simulate && (simulateOnOpen || usableView?.preview !== undefined || command.fields.some((f) => f.type === 'lines'));
  // A command that posts nothing (a quote) previews its totals only: no journal table.
  const journalPreview = usableView?.preview !== 'totals';
  const { layoutRef, previewRef, stacked } = usePreviewStacked(previewEnabled, containerRef);
  // Source documents (spec file-upload FU35-FU41): uploaded as chosen, linked right after the posting commits.
  const takesFiles = usableView?.kind === 'form' && usableView.attachments === true && canUpload(documents);
  const uploads = useFileUploads({ documents, companyId, dedupe: true });
  /** A committed posting whose files could not all be linked (FU39): never posted again, only linked again. */
  const [unlinked, setUnlinked] = useState<Unlinked | null>(null);
  /** Post waits while a file uploads, while a failed or refused file is listed (FU43), and after a commit whose files are not linked (FU39). */
  const filesHold = takesFiles && (uploads.busy || uploads.blocked || unlinked !== null);

  const startValues = () => withViewDefaults(command, usableView, withCurrencyDefault(command, initialValues(command, given), openedDraft ? undefined : currency, given), given, today);
  const [values, setValues] = useState<FormValues>(startValues);
  // What the form opened with (defaults and prefills included): a `nullClears` field is sent only when it
  // differs (review B1 of #255), and a form whose values differ from it is dirty (#237).
  const opened = useRef(values);
  // The same without the lists the caller did not give: an optional list the form opened without is sent only once it has
  // a line (#360, #391). A record's lines as prefilled: a cell still holding the record's value counts as filled (#360).
  const opening = useLazyRef(() => openingValues(command, values, given));
  const prefilledRows = useLazyRef(() => (prefilledFromRecord ? givenRows(command, opening.current) : undefined));
  const valuesRef = useRef(values);
  // The posting's ids (#812, review of #871 A; commandIds.ts): bound to the payload an execute went out with, so Preview
  // and Post use them for exactly that payload and new ones for any other; kept after a refusal for its correction.
  const postIds = useBoundIds(() => idsFor(command));
  const blankIds = useMemo(() => Object.fromEntries(command.fields.filter((f) => f.type === 'id').map((f) => [f.name, ''])), [command]);
  // Save draft's own ids (DR74): never the posting's, bound to the content a save went out with, as the posting's are
  // (commandIds.ts): the same content again (after a lost answer, or while it waits for approval) goes under the same ids,
  // which the server answers once; other content takes new ones. Drawn by name when a save needs them, so a draft command
  // that comes after the form (the person's commands of a company just switched to) has them too, and a retried save
  // never makes a second draft (review of #876).
  const draftIds = useBoundIds(namedIds);
  /**
   * The fields the view's `$today` filled when the form opened, and the fields the person has entered something in since
   * (typed, picked or a date shortcut, also the same value). A draft is saved without a `$today` default nobody entered
   * (spec sales-invoice-drafts, Web, DR70, DR73a): what counts is the entry, not whether the value differs.
   */
  const todayDefaulted = useLazyRef(() => todayDefaultsOf(command, usableView, given));
  const entered = useRef(new Set<string>());
  /**
   * A `$today` default the person has entered, also as the same date, on a form that saves drafts: the draft now keeps
   * the date, so the form has a change (Save draft is on, leaving asks first; review of #876).
   */
  const [todayEntered, setTodayEntered] = useState(false);
  const markEntered = (path: string) => {
    entered.current.add(path);
    if (saveDraftCommand && todayDefaulted.current.has(path)) setTodayEntered(true);
  };
  /**
   * The last *Save draft* whose answer was lost (review of #876): its command id, its content (`key`, what its ids are
   * bound to), the form's values then, and whether it was of a new draft (whose id is the save's command id, so it can be
   * looked up: `settleLostSave`). A retry with the same content goes under the same id, which the server answers once;
   * other content never goes under it.
   */
  const lostSave = useRef<{ id: string; key: string; values: FormValues; isNew: boolean } | null>(null);

  const [errors, setErrors] = useState<readonly TypedError[]>([]);
  const [reason, setReason] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [committed, setCommitted] = useState<CommandResult | null>(null);
  /** What the committed result adds (`CommitNote`). */
  const [commitNotes, setCommitNotes] = useState<readonly CommitNote[]>([]);
  /** Earlier sends found committed when other content was to go out: told on the form, nothing else sent. */
  const [found, setFound] = useState<FoundEarlier | null>(null);
  const [held, setHeld] = useState<Held | null>(null);
  // Where a commit goes instead of its result page (U50): the record it made or changed.
  const [landing, setLanding] = useState<CommitLanding | null>(null);
  const [preview, setPreview] = useState<PreviewState>({ running: false, result: null });
  const [moreOpen, setMoreOpen] = useState(false);
  /** Lines grids whose "More line fields" toggle is open (#478), by lines field name. */
  const [lineFieldsOpen, setLineFieldsOpen] = useState<Readonly<Record<string, boolean>>>({});
  /** Tertiary line cells shown because a line had a value or an error in them, by lines field name: they stay columns. */
  const revealedLineFields = useRef(new Map<string, Set<string>>());
  /** On a phone each line is a card (spec form-usability section 7, #950). By the line's key: the cards whose own "More line fields" is open, and the cells that have been in view. */
  const phone = usePhone();
  const [openCards, setOpenCards] = useState<Readonly<Record<string, boolean>>>({});
  const seenInCards = useRef(new Map<string, Set<string>>());
  /** When the phone is turned: the line cell with the cursor. The other layout has it in view too, so what is typed there stays (F43). */
  const laidOutOn = useRef(phone);
  const turnedIn = laidOutOn.current === phone ? null : focusedCell(containerRef.current);
  laidOutOn.current = phone;
  const simulateSeq = useRef(0);
  const simulateTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const simulateAbort = useRef<AbortController | null>(null);
  /** The payload of the last simulation sent (its JSON), so Post can tell whether the preview is of what it sends. */
  const lastSimulated = useRef<string | null>(null);
  /** Paths whose input does not parse ("Enter a number"): Post is refused until they are fixed. */
  const invalidInputs = useRef(new Set<string>());
  /** Pickers whose typed text is still being looked up (#236): Post waits for them. */
  const resolving = useRef(new Set<Promise<void>>());
  const submittingRef = useRef(false);
  const formRef = useRef<HTMLFormElement>(null);
  /** Where the cursor goes after the next render: the first field (the page's main form only), or the first cell of a line. */
  const pendingFocus = useRef<{ lines: string; index: number } | 'first' | null>(autoFocus ? 'first' : null);

  // Keyboard first (F24, F27, F29): the cursor starts in the first editable field and follows added lines.
  // A layout effect (#901): it runs in the commit that draws the new line. A passive one left over from an earlier render ran
  // after the key had asked for the line and before the line was there, took the request and left the cursor where it was.
  useLayoutEffect(() => {
    const request = pendingFocus.current;
    const form = formRef.current;
    if (request === null || !form) return;
    pendingFocus.current = null;
    const scope = request === 'first' ? form : form.querySelector(`tr[data-lines="${request.lines}"][data-index="${request.index}"]`);
    if (scope) scope.querySelector<HTMLElement>(EDITABLE)?.focus();
    else if (request !== 'first') document.getElementById(domId(command.name, `${request.lines}-add-line`))?.focus();
  });

  /** Drops any pending or running simulate so its result cannot land on a later state. */
  const cancelSimulate = () => {
    clearTimeout(simulateTimer.current);
    simulateSeq.current++;
    simulateAbort.current?.abort();
    simulateAbort.current = null;
  };

  useEffect(
    () => () => {
      clearTimeout(simulateTimer.current);
      simulateAbort.current?.abort();
    },
    [],
  );

  // A flow that opens prefilled (a credit memo from its invoice) shows its preview at once.
  // On mount only. No once-guard: React's development double mount cancels the first call on unmount,
  // and the second mount must then simulate again (runSimulate drops any earlier call).
  useEffect(() => {
    if (!simulateOnOpen || !previewEnabled) return;
    runSimulate();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const update = (next: FormValues) => {
    valuesRef.current = next;
    setValues(next);
  };
  const setField = (name: string, value: unknown) => {
    const before = valuesRef.current[name];
    let next: FormValues = { ...valuesRef.current, [name]: value };
    // A picker scoped by this field (spec ui-polish U37) loses what it picked for the previous value: an invoice of the
    // previous customer is not one of the new customer's open items.
    if (identity(before) !== identity(value)) next = withoutPicksScopedBy(name, next);
    update(next);
  };
  /** The values with every pick cleared whose lookupFilter takes `$name`. */
  const withoutPicksScopedBy = (name: string, values: FormValues): FormValues => {
    let next = values;
    for (const [hintPath, hint] of Object.entries(usableView?.fieldHints ?? {})) {
      if (!Object.values(hint.lookupFilter ?? {}).includes(`$${name}`)) continue;
      const m = /^([^.[\]]+)(?:\[\]\.([^.[\]]+))?$/.exec(hintPath);
      if (!m) continue;
      const top = m[1]!;
      const child = m[2];
      if (!child) {
        if (next[top] !== undefined && next[top] !== null) next = { ...next, [top]: null };
      } else if (Array.isArray(next[top])) {
        const rows = next[top] as FormValues[];
        if (rows.some((row) => row[child] !== undefined && row[child] !== null && row[child] !== '')) {
          next = { ...next, [top]: rows.map((row) => ({ ...row, [child]: null })) };
        }
      }
    }
    return next;
  };
  const lines = (name: string) => (Array.isArray(valuesRef.current[name]) ? (valuesRef.current[name] as FormValues[]) : []);
  const setLineField = (name: string, index: number, child: string, value: unknown) =>
    setField(
      name,
      lines(name).map((line, i) => (i === index ? { ...line, [child]: value } : line)),
    );

  /**
   * What simulate and Post send for these values (one helper, so the preview is the post): the client ids,
   * `nullClears` fields only when changed (#255), optional lists the form opened without only once they have a line
   * (#360, #391), and no blank lines: a line with nothing typed in it is ignored, as in Business Central (#239).
   */
  const payloadOf = (values: FormValues, why = reason.trim()) => buildPayload(command, withoutBlankLines(command, values), postIds.for(postKey(values, why)), opening.current);
  /** Whether what `held` names still waits, as far as the form knows: a rejection, or ids used otherwise, frees it. */
  const stillHeld = (h: Held) => (h.kind === 'draft' ? draftIds.isHeld(h.key) : postIds.isHeld(h.key));
  /** What tells payloads apart for their ids: the payload without its ids, and the reason (a new reason is a new payload). */
  const postKey = (values: FormValues, why: string) => JSON.stringify([buildPayload(command, withoutBlankLines(command, values), blankIds, opening.current), why]);

  const runSimulate = () => {
    // A half-filled form would only be refused (ADR 0009 item 8): wait until every required field has a value.
    if (!requiredFilled(command, valuesRef.current, prefilledRows.current)) {
      cancelSimulate();
      setPreview({ running: false, result: null });
      return;
    }
    const seq = ++simulateSeq.current;
    simulateAbort.current?.abort();
    const controller = typeof AbortController !== 'undefined' ? new AbortController() : null;
    simulateAbort.current = controller;
    setPreview((p) => ({ ...p, running: true }));
    const key = postKey(valuesRef.current, reason.trim());
    const payload = payloadOf(valuesRef.current);
    // Sent, this payload has a simulation (RJ54: Post does not simulate it again, nor wait for one still running); a
    // simulation that fails does not count.
    const json = JSON.stringify(payload);
    lastSimulated.current = json;
    client.simulate(command.name, payload, companyId, controller?.signal).then(
      (result) => {
        clearExactOptions();
        // A rejected approval, or ids the server holds for another payload: the next send takes new ids, and a rejected
        // approval no longer waits.
        if (result.status === 'refused' && spendsIds(result.errors)) {
          postIds.spend(key);
          setHeld((before) => (before && !stillHeld(before) ? null : before));
        }
        if (seq === simulateSeq.current) setPreview({ running: false, result });
      },
      () => {
        if (seq !== simulateSeq.current) return;
        if (lastSimulated.current === json) lastSimulated.current = null;
        setPreview((p) => ({ ...p, running: false }));
      },
    );
  };

  /** A field was left after a change: re-simulate (design doc: on leaving a field, not per keystroke). */
  const onCommit = () => {
    if (!previewEnabled) return;
    clearTimeout(simulateTimer.current);
    simulateTimer.current = setTimeout(runSimulate, simulateDelay);
  };

  /**
   * The focus left a field whose values were never simulated (a form opened filled in, e.g. from a bank entry): the
   * preview simulates them, as after a change (spec command-warnings CW70). Values already simulated are not sent again.
   */
  const onFieldLeft = () => {
    if (submittingRef.current || !previewEnabled || committed || !requiredFilled(command, valuesRef.current, prefilledRows.current)) return;
    if (lastSimulated.current === JSON.stringify(payloadOf(valuesRef.current))) return;
    onCommit();
  };

  /**
   * Lets a focused number or date field finish parsing what was typed, and every picker take its typed code (a code typed
   * faster than its search answered is taken, or marked, first: never send the old value). Then, when some input does not
   * parse ("Enter a number": the form still holds the previous value), puts the cursor there and returns false: nothing
   * is sent silently.
   */
  const inputSettled = async (): Promise<boolean> => {
    const active = document.activeElement;
    if (active instanceof HTMLElement && containerRef.current?.contains(active)) active.blur();
    while (resolving.current.size > 0) await Promise.all([...resolving.current]);
    const firstInvalid = [...invalidInputs.current][0];
    if (firstInvalid === undefined) return true;
    // After the click has finished moving focus to the button.
    setTimeout(() => {
      // Safety net: an invalid line cell that is not rendered (behind the toggle, or the button of its card) is shown first.
      const id = domId(command.name, firstInvalid);
      const [, grid, index] = /^([^[.]+)\[(\d+)\]\./.exec(firstInvalid) ?? [];
      if (!document.getElementById(id) && grid) {
        flushSync(() => {
          setLineFieldsOpen((o) => ({ ...o, [grid]: true }));
          setOpenCards((o) => ({ ...o, [lineKey(lines(grid)[Number(index)] ?? {}, Number(index))]: true }));
        });
      }
      document.getElementById(id)?.focus();
    }, 0);
    return false;
  };

  const submit = async (event?: FormEvent) => {
    event?.preventDefault();
    if (submittingRef.current || filesHold) return;
    submittingRef.current = true;
    setSubmitting(true);
    try {
      if (!(await inputSettled())) return;
      // A new draft whose save lost its answer may exist: found, this posting closes it (review of #876).
      if (saveDraftCommand && !(await settleLostSave(saveDraftCommand))) return;
      // An unbalanced journal, or a line with both a debit and a credit, is never sent from the form (Ctrl+Enter
      // included); the server still refuses an unbalanced one (month-end G5).
      if (postBlock(valuesRef.current) !== null) return;
      cancelSimulate();
      const sent = valuesRef.current;
      // Every empty required field is marked at once (F30); the command is still sent and the server's
      // errors are added: the server stays the judge (amends web ADR 0004 item 4).
      const given = reason.trim();
      const missing = [
        ...missingRequired(formCommand, sent, t('form.valueRequired'), prefilledRows.current),
        ...(asksReason && given === '' ? [{ code: 'client.required', message: t('form.valueRequired'), field: REASON_FIELD, rule: 'required' }] : []),
      ];
      if (missing.length > 0) setErrors(missing);
      // A command that needs a reason is not sent without one (PV51, PV52): the reason is the person's to give.
      if (command.requiresReason && (asksReason ? given === '' : reasonMember !== undefined && !filled(sent[reasonMember]))) return;
      try {
        // Posting again exactly what was sent (held for approval, or not answered) sends its ids again, so the server
        // answers as it did (the same approval, PE30); anything else is a new intent, with new ids (commandIds.ts).
        const key = postKey(sent, given);
        const payload = payloadOf(sent, given);
        // Other content than a post that got no answer (reviews 2 and 3 of #871): that post may have been committed, and this
        // one would then be a second document. Every such post is looked up first, under its own ids (commandIds.ts), and
        // before the fresh simulation, which would refuse a change of a record such a post changed (its version moved on):
        // one found committed is told on the form, with what is on it kept, and nothing is sent; otherwise this goes, and
        // the form says the others may still wait for approval. A lookup that fails sends nothing (the catch below), nor
        // does one the server refused before the kernel, whose refusal says why.
        const lookup = await lookUpUnanswered(postIds, key, (earlier) => client.simulate(command.name, earlier as Record<string, unknown>, companyId));
        if ('refused' in lookup) {
          setErrors(withMissing(toFormLines(command, sent, lookup.refused.errors), missing));
          return;
        }
        if (lookup.found.length > 0) {
          await foundEarlier(lookup.found, lookup.mayWait);
          if (missing.length > 0) setErrors(missing);
          return;
        }
        // Post runs on a fresh simulation of exactly what it sends (design rule 3; spec recurring-journal-ui RJ54): when
        // the last simulation is not of this payload (a field changed since, the delay has not fired, or none ran), it is
        // simulated now and awaited. A refusal shows on its fields and nothing is executed; else this payload is.
        const json = JSON.stringify(payload);
        if (previewEnabled && requiredFilled(command, sent, prefilledRows.current) && lastSimulated.current !== json) {
          const seq = ++simulateSeq.current;
          setPreview((p) => ({ ...p, running: true }));
          // A failed request ends the preview's spinner; the catch below says the request failed and nothing is executed.
          const fresh = await client.simulate(command.name, payload, companyId).catch((error: unknown) => {
            if (seq === simulateSeq.current) setPreview((p) => ({ ...p, running: false }));
            throw error;
          });
          lastSimulated.current = json;
          clearExactOptions();
          if (seq === simulateSeq.current) setPreview({ running: false, result: fresh });
          if (fresh.status === 'refused') {
            if (spendsIds(fresh.errors)) {
              postIds.spend(key);
              setHeld((before) => (before && !stillHeld(before) ? null : before));
            }
            setErrors(withMissing(toFormLines(command, sent, fresh.errors), missing));
            return;
          }
        }
        const body = asksReason ? { ...payload, provenance: { reason: given } } : payload;
        postIds.send(key, body);
        const result = await client.execute(command.name, body, companyId);
        postIds.settle(key, outcomeOf(result), result.approvalId);
        const mayWait = lookup.mayWait.length > 0;
        // Told with this answer: the earlier ones are not looked up again.
        if (result.status === 'committed' || result.status === 'pending-approval') for (const told of lookup.mayWait) postIds.check(told);
        if (result.status === 'committed') {
          await committedPost(result, notesOf(mayWait));
        } else if (result.status === 'pending-approval') {
          // Held for approval (#812): not done. No result page, no landing on a record that does not exist, no onDone;
          // the form keeps its values and says where the approval waits, and whether an earlier post or draft save of
          // the form still waits too.
          clearExactOptions();
          setErrors([]);
          setHeld((before) => ({
            kind: 'post',
            result,
            key,
            values: snapshot(sent),
            reason: given,
            earlier: postIds.waitingBesides(key).length + draftIds.waitingBesides().length,
            lostMayWait: mayWait,
            shown: (before?.shown ?? 0) + 1,
          }));
        } else {
          // A rejected approval no longer waits; any other earlier one still does, and its notice stays.
          setHeld((before) => (before && !stillHeld(before) ? null : before));
          // The server numbers the lines it got (blank ones left out); the form shows every line.
          setErrors(withMissing(toFormLines(command, sent, result.errors), missing));
        }
      } catch {
        setErrors([...missing, { code: 'client.request-failed', message: t('form.requestFailed') }]);
      }
    } finally {
      submittingRef.current = false;
      setSubmitting(false);
    }
  };

  /**
   * A committed posting, as its execute answered it or as the lookup after a lost answer found it with nothing changed
   * since (reviews 2 and 3 of #871): its files are linked (FU37, FU38, each with its own command id), then the form
   * finishes, with `notes`.
   */
  const committedPost = async (result: CommandResult, notes: readonly CommitNote[] = []) => {
    clearExactOptions();
    const stored = takesFiles ? uploads.stored : [];
    const failures = stored.length > 0 ? await linkFiles(result, stored) : [];
    if (failures.length > 0) {
      setErrors([]);
      setUnlinked({ result, number: postedNumber(result), failures, notes });
    } else {
      finishCommit(result, null, notes);
    }
  };

  /**
   * What a posting's result adds (reviews 2 to 4 of #871): that an earlier post whose answer was lost may still wait, or
   * may have been saved (`mayWait`), and that a *Save draft* of the form still waits for approval.
   */
  const notesOf = (mayWait: boolean): CommitNote[] => [
    ...(mayWait ? (['earlierMayWait'] as const) : []),
    ...(draftIds.waitingBesides().length > 0 ? (['draftSaveWaits'] as const) : []),
  ];

  /**
   * Earlier posts of the form whose answer was lost turned out committed when other content was to go out (review 3 of
   * #871): nothing else is sent. The form stays with what is on it and says what was done and that the changes since were
   * not (`FoundNotice`); it is not clean, so leaving asks. When they changed the record the form was opened on (no number
   * drawn, and the record action fills `versionFields`), the form takes that record's new version, so the next press
   * sends what is on the form as a change of the record as it is now, but only when nobody else changed the record
   * meanwhile (review 4 of #871): its version is then the form's moved on by the events the found commits appended to its
   * stream. Otherwise, or when the record cannot be read, the version stays, the notice does not say to send it again,
   * and the server's version check refuses the next press and says to reload. The posts that may still wait for approval
   * (or may have been saved) are told with it.
   */
  const foundEarlier = async (finds: readonly FoundSend[], mayWait: readonly string[], via: FoundEarlier['via'] = 'post') => {
    const results = finds.map((f) => f.result);
    let versionUpdated = false;
    if (landingOrigin && versionFields.length > 0 && results.every((r) => !r.numbers.some((n) => !n.preview))) {
      try {
        const now = await client.getRecord(landingOrigin.entity, landingOrigin.id, companyId);
        const own = results.flatMap((r) => r.events).filter((e) => e.stream === now?.stream).length;
        if (now && versionFields.every((name) => Number(valuesRef.current[name]) + own === now.version)) {
          update({ ...valuesRef.current, ...Object.fromEntries(versionFields.map((name) => [name, now.version])) });
          versionUpdated = true;
        }
      } catch {
        // The version stays; the server's version check says to reload.
      }
    }
    for (const told of mayWait) postIds.check(told);
    clearExactOptions();
    setErrors([]);
    setHeld((before) => (before && !stillHeld(before) ? null : before));
    setFound((before) => ({ results, mayWait: mayWait.length > 0, versionUpdated, via, shown: (before?.shown ?? 0) + 1 }));
    // The preview is of the version before: its conflict ("reload it") would stand beside "send it again" (#1111).
    // It goes at once, as the new simulation may get no answer either.
    if (versionUpdated && previewEnabled) {
      setPreview({ running: false, result: null });
      runSimulate();
    }
  };

  /**
   * What *Save draft* sends (spec sales-invoice-drafts, Web): each field of the draft command takes the form's value of the
   * same name (`valuesFor`), blank lines and unchanged empty `nullClears` fields (its partial custom field slot) are left
   * out as when posting, and a `$today` default nobody entered is not sent. Under the draft command's own ids.
   */
  const draftPayloadOf = (draft: CommandMeta, own: FormValues, ids: NamedIds) => {
    const entries = [...todayDefaulted.current].filter((name) => !entered.current.has(name)).map((name) => [name, ''] as const);
    const idValues = Object.fromEntries(draft.fields.filter((f) => f.type === 'id').map((f) => [f.name, ids(f.name)]));
    return buildPayload(draft, withoutBlankLines(draft, { ...own, ...Object.fromEntries(entries) }), idValues, opening.current);
  };
  /** What a save's ids are bound to (commandIds.ts): its payload without them. */
  const draftKeyOf = (draft: CommandMeta, own: FormValues) => JSON.stringify(draftPayloadOf(draft, own, () => ''));

  /**
   * After a lost answer to the save of a new draft (review of #876): the draft is looked up by that save's command id, a new
   * draft's id. Found, the form continues as opened from it: its id and version go into the values (a save then changes
   * it, a posting closes it), what that save sent counts as what the form opened with (an emptied custom field is cleared),
   * and the next save takes new ids. Not found, nothing changes. When the lookup fails, the error is shown and false
   * returned: nothing is sent while it is not known whether the draft exists.
   */
  const settleLostSave = async (draft: CommandMeta): Promise<boolean> => {
    const lost = lostSave.current;
    const entity = draft.fields.find((f) => f.name === DRAFT_ID)?.reference?.entity;
    if (!lost?.isNew || !entity) return true;
    let stored: RecordData | null;
    try {
      stored = await client.getRecord(entity, lost.id, companyId);
    } catch {
      setErrors([{ code: 'client.request-failed', message: t('form.requestFailed') }]);
      return false;
    }
    if (!stored || lostSave.current !== lost) return true;
    lostSave.current = null;
    opening.current = openingValues(command, lost.values, given);
    // That save made the draft (also one held for approval and approved since): its ids are spent, the next save takes
    // new ones, and its notice goes.
    draftIds.settle(lost.key, 'committed');
    setHeld((before) => (before && !stillHeld(before) ? null : before));
    update({ ...valuesRef.current, [DRAFT_ID]: { id: stored.id, label: stored.id }, [DRAFT_VERSION]: stored.version });
    return true;
  };

  /** A save whose draft may exist without the form knowing (no answer, or held for approval): what `settleLostSave` looks up. */
  const lostSaveOf = (draft: CommandMeta, payload: Record<string, unknown>, key: string, values: FormValues) => {
    const idField = draft.fields.find((f) => f.type === 'id')?.name;
    const id = idField ? payload[idField] : undefined;
    return typeof id === 'string' ? { id, key, values, isNew: draftIdOf(values) === undefined } : null;
  };

  /**
   * *Save draft* (spec sales-invoice-drafts, Web, DR70-DR77): input that does not parse stops it as it stops a posting;
   * only the draft command's own required fields are marked, and while one is empty nothing is sent. A commit lands on the
   * draft's record; one without events (nothing differed from what is stored, DR74a) on the draft the form holds. After a
   * lost answer, the same content is sent again under the same ids and other content under new ones (review of #876).
   * Held for a person's approval (#812), the form keeps its values and says so; saving the same content again asks about
   * the same approval, other content is another save. A post of the form whose answer was lost is looked up first (review
   * 3 of #871), as before a post of other content: found committed, no draft is saved. The same content as that post is
   * then the post's retry, answered as such (*Already posted as SI-1*); other content stays on the form with the notice
   * (`foundEarlier`). Not found, the draft is saved, and the form says that the post may still wait for approval.
   */
  const saveDraft = async () => {
    const draft = saveDraftCommand;
    if (!draft || submittingRef.current || filesHold) return;
    submittingRef.current = true;
    setSubmitting(true);
    try {
      if (!(await inputSettled())) return;
      let posts: Awaited<ReturnType<typeof lookUpUnanswered>>;
      try {
        posts = await lookUpUnanswered(postIds, undefined, (earlier) => client.simulate(command.name, earlier as Record<string, unknown>, companyId));
      } catch {
        setErrors([{ code: 'client.request-failed', message: t('form.requestFailed') }]);
        return;
      }
      if ('refused' in posts) {
        setErrors(toFormLines(command, valuesRef.current, posts.refused.errors));
        return;
      }
      if (posts.found.length > 0) {
        const [only] = posts.found;
        if (posts.found.length === 1 && only && only.key === postKey(valuesRef.current, reason.trim())) {
          for (const told of posts.mayWait) postIds.check(told);
          await committedPost(only.result, notesOf(posts.mayWait.length > 0));
        } else {
          await foundEarlier(posts.found, posts.mayWait, 'draft');
        }
        return;
      }
      const postsMayWait = posts.mayWait;
      if (!(await settleLostSave(draft))) return;
      const own = valuesFor(draft, command, valuesRef.current);
      const missing = missingRequired(draft, own, t('form.valueRequired'), prefilledRows.current);
      if (missing.length > 0) {
        setErrors(missing);
        return;
      }
      // Other content than a save whose answer was lost is another save: new ids, and the lost one is not looked up again.
      const key = draftKeyOf(draft, own);
      if (lostSave.current && lostSave.current.key !== key) lostSave.current = null;
      const payload = draftPayloadOf(draft, own, draftIds.for(key));
      const values = valuesRef.current;
      draftIds.send(key);
      try {
        const result = await client.execute(draft.name, payload, companyId);
        lostSave.current = null;
        draftIds.settle(key, outcomeOf(result), result.approvalId);
        // Told with this answer: the posts that may still wait are not looked up again.
        if (result.status === 'committed' || result.status === 'pending-approval') for (const told of postsMayWait) postIds.check(told);
        if (result.status === 'committed') {
          clearExactOptions();
          const entity = draft.fields.find((f) => f.name === DRAFT_ID)?.reference?.entity;
          const opened = draftIdOf(values);
          finishCommit(result, entity && opened ? savedLanding(entity, opened) : null, postsMayWait.length > 0 ? ['earlierMayWait'] : []);
        } else if (result.status === 'pending-approval') {
          // Held for approval (#812): nothing is saved yet. No landing; the form keeps its values and says where it waits.
          clearExactOptions();
          setErrors([]);
          // A new draft's id is the save's command id: a post or save from the form while it waits looks it up first, so
          // a draft approved meanwhile is the one the posting closes (review 2 of #871), as after a lost answer.
          lostSave.current = lostSaveOf(draft, payload, key, values);
          setHeld((before) => ({
            kind: 'draft',
            result,
            key,
            values: snapshot(values),
            reason: reason.trim(),
            earlier: draftIds.waitingBesides(key).length + postIds.waitingBesides().length,
            lostMayWait: postsMayWait.length > 0,
            shown: (before?.shown ?? 0) + 1,
          }));
        } else {
          // A rejected approval no longer waits; any other one still does, and its notice stays.
          setHeld((before) => (before && !stillHeld(before) ? null : before));
          setErrors(toFormLines(draft, own, result.errors));
        }
      } catch {
        lostSave.current = lostSaveOf(draft, payload, key, values);
        setErrors([{ code: 'client.request-failed', message: t('form.requestFailed') }]);
      }
    } finally {
      submittingRef.current = false;
      setSubmitting(false);
    }
  };

  /** The posted record's number for the alert of FU39: the number drawn, else the record's id. */
  const postedNumber = (result: CommandResult) => result.numbers.find((n) => !n.preview)?.number ?? landingAfterCommit(result, records ?? [], companyId)?.id ?? '';

  /**
   * Links stored files to the record the posting made (FU37): the stream of the result's first event whose record type
   * has attachments. Each file keeps its command id, so linking again never links twice. Returns the files that failed.
   */
  const linkFiles = async (result: CommandResult, stored: readonly StoredUpload[]): Promise<Unlinked['failures']> => {
    const stream = result.events
      .map((e) => e.stream)
      .find((s): s is string => typeof s === 'string' && (records ?? []).some((r) => r.attachments === true && s.startsWith(`${r.stream}/`)));
    const failures: Unlinked['failures'] = [];
    for (const item of stored) {
      if (!stream) {
        failures.push({ item, reason: t('upload.noRecord') });
        continue;
      }
      try {
        const linked = await client.execute(
          ATTACHMENT_ADD,
          {
            commandId: item.commandId,
            record: stream,
            sha256: item.content.sha256,
            length: item.content.length,
            fileName: item.content.fileName,
            mediaType: item.content.mediaType,
            source: 'upload',
          },
          companyId,
        );
        // Held for a person's approval (#812): not linked yet; the alert says where it waits.
        if (linked.status === 'pending-approval') failures.push({ item, reason: '', waiting: linked.approvalId ?? '' });
        // The record has this file already (a retry after a lost answer, FU42): it is linked, as wanted.
        else if (linked.status !== 'committed' && !linked.errors.some((e) => e.code === 'attachment.duplicate')) {
          const refusal = linked.errors[0];
          failures.push({ item, reason: refusal ? localizeError(refusal, serverText, locale, commandLabel ? { commandLabel } : undefined).message : t('form.requestFailed') });
        }
      } catch {
        failures.push({ item, reason: t('form.requestFailed') });
      }
    }
    return failures;
  };

  /**
   * The end of a commit: the result page, or the landing on the record (U50). `otherwise`: where a commit none of whose
   * events names a record lands (a draft saved unchanged lands on the draft, DR74a).
   */
  const finishCommit = (result: CommandResult, otherwise: CommitLanding | null = null, notes: readonly CommitNote[] = []) => {
    setErrors([]);
    setFound(null);
    const target = onLanding ? (landingAfterCommit(result, records ?? [], companyId, landingOrigin) ?? otherwise) : null;
    const mayWait = target && notes.includes('earlierMayWait') ? withEarlierMayWait(target) : target;
    const landed = mayWait && notes.includes('draftSaveWaits') ? withDraftSaveWaits(mayWait) : mayWait;
    setCommitNotes(notes);
    // The landing carries the warnings and the labels of the fields they name (spec command-warnings decision 14).
    setLanding(landed && result.warnings.length > 0 ? { ...landed, warnings: result.warnings, fieldLabels: warningFieldLabels(formCommand.fields, result.warnings) } : landed);
    setCommitted(result);
    // The next entry is a new intent: the committed payload's ids were unbound (commandIds.ts), any other gets new ones.
    uploads.clear();
    onDone?.(result);
  };

  /** "Try again" after FU39: the same files with the same command ids; the posting is never sent again. */
  const linkAgain = async () => {
    if (!unlinked || submittingRef.current) return;
    submittingRef.current = true;
    setSubmitting(true);
    try {
      const failures = await linkFiles(unlinked.result, unlinked.failures.map((f) => f.item));
      if (failures.length > 0) {
        setUnlinked({ ...unlinked, failures });
      } else {
        setUnlinked(null);
        finishCommit(unlinked.result, null, unlinked.notes);
      }
    } finally {
      submittingRef.current = false;
      setSubmitting(false);
    }
  };

  const addLine = (name: string, field: FieldMeta) => {
    const next = [...lines(name), emptyLine(field)];
    setField(name, next);
    pendingFocus.current = { lines: name, index: next.length - 1 };
  };

  const removeLine = (name: string, index: number) => {
    const next = lines(name).filter((_, i) => i !== index);
    setField(name, next);
    // Row paths shift after a removal: the removed line's input problems go, later lines' move up one.
    invalidInputs.current = new Set([...invalidInputs.current].flatMap((path) => shiftLinePath(path, name, index)));
    onCommit();
    // The cursor goes to the line that takes its place, or the last one, or Add line when none is left (F27).
    pendingFocus.current = { lines: name, index: Math.max(0, Math.min(index, next.length - 1)) };
  };

  /**
   * In a line (F26, F27), as in Business Central: Enter moves to the next cell, and from the last cell of the
   * last line adds a line; Ctrl+Delete removes the line. When Enter is pressed in an optional cell and only optional,
   * empty cells follow (a sales invoice line's shipment and supply date cells after Tax category, orders O2, #194),
   * the line ends there. From a required cell Enter still moves on, so the first optional cell is reached.
   */
  const onLineKeyDown = (event: KeyboardEvent<HTMLFormElement>, input: HTMLInputElement | HTMLTextAreaElement): boolean => {
    const row = input.closest<HTMLTableRowElement>('tr[data-lines]');
    const name = row?.dataset.lines;
    const index = Number(row?.dataset.index);
    const field = command.fields.find((f) => f.name === name && f.type === 'lines');
    if (!row || !name || !field || !Number.isInteger(index)) return false;
    if (event.key === 'Delete' && (event.ctrlKey || event.metaKey)) {
      event.preventDefault();
      removeLine(name, index);
      return true;
    }
    if (event.key !== 'Enter' || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return false;
    event.preventDefault();
    const cells = [...row.querySelectorAll<HTMLElement>(EDITABLE)];
    const rest = cells.slice(cells.indexOf(input) + 1);
    const line = lines(name)[index] ?? {};
    const childOf = (cell: HTMLElement) => (field.fields ?? []).find((f) => f.name === cell.closest<HTMLElement>('td[data-field]')?.dataset.field);
    const optional = (cell: HTMLElement) => {
      const child = childOf(cell);
      return child !== undefined && !child.required && !cellRequired(child, line);
    };
    const optionalAndEmpty = (cell: HTMLElement) => optional(cell) && !filled(line[childOf(cell)!.name]);
    const next = optional(input) && rest.every(optionalAndEmpty) ? undefined : rest[0];
    if (next) {
      next.focus();
      if (next instanceof HTMLInputElement || next instanceof HTMLTextAreaElement) next.select();
    } else if (index === lines(name).length - 1) {
      // A blank last line is where the next line goes: Enter in it adds no other.
      if (!isBlankLine(field, lines(name)[index] ?? {})) addLine(name, field);
    } else {
      row.parentElement?.querySelector(`tr[data-index="${index + 1}"]`)?.querySelector<HTMLElement>(EDITABLE)?.focus();
    }
    return true;
  };

  const onKeyDown = (event: KeyboardEvent<HTMLFormElement>) => {
    const field = event.target instanceof HTMLInputElement || event.target instanceof HTMLTextAreaElement ? event.target : null;
    if (field && onLineKeyDown(event, field)) return;
    if (event.key !== 'Enter') return;
    if (event.ctrlKey || event.metaKey) {
      event.preventDefault();
      void submit();
    } else if (field) {
      // Enter in a field does not post a document; Ctrl+Enter or the button does.
      event.preventDefault();
    }
  };

  const startNew = () => {
    cancelSimulate();
    invalidInputs.current.clear();
    revealedLineFields.current.clear();
    seenInCards.current.clear();
    const fresh = startValues();
    opened.current = fresh;
    opening.current = openingValues(command, fresh, given);
    prefilledRows.current = prefilledFromRecord ? givenRows(command, opening.current) : undefined;
    pendingFocus.current = 'first';
    entered.current.clear();
    setTodayEntered(false);
    lostSave.current = null;
    update(fresh);
    setReason('');
    setCommitted(null);
    setCommitNotes([]);
    setFound(null);
    setHeld(null);
    setLanding(null);
    setErrors([]);
    setPreview({ running: false, result: null });
    setUnlinked(null);
    uploads.clear();
  };

  // After the committed form has rendered clean (the page's leave guard lets it go), the page goes to the record.
  useEffect(() => {
    if (committed && landing) onLanding?.(landing);
  }, [committed, landing, onLanding]);

  // Clean when committed or unchanged; the page asks before leaving a dirty form (F12–F16). What waits for approval is
  // not lost (#812): only a change since it was sent makes the form dirty again, or files that are not attached yet
  // (they are linked only to a committed posting, so they are attached only by posting again after the approval).
  const valuesChangedSinceHold = held !== null && snapshot(values) !== held.values;
  const changedSinceHold = held !== null && (valuesChangedSinceHold || reason.trim() !== held.reason);
  const filesNotAttached = held !== null && takesFiles ? uploads.stored.map((item) => item.content.fileName) : [];
  // What an earlier send left was told on the form (review 3 of #871): what is on it was not sent, so leaving asks.
  const dirty =
    committed === null &&
    (found !== null ||
      (held !== null ? changedSinceHold || filesNotAttached.length > 0 : snapshot(values) !== snapshot(opened.current) || reason !== '' || todayEntered));
  useEffect(() => {
    onDirtyChange?.(dirty);
  }, [dirty, onDirtyChange]);

  const incomplete = !requiredFilled(command, values, prefilledRows.current);
  const previewResult = incomplete ? null : preview.result;
  /** The simulated result's first event: dates and line amounts the server would use (F22, F25). */
  const simulatedEvent = previewResult && previewResult.status !== 'refused' ? previewResult.events[0] : undefined;
  /** The currency the totals are in: the command's currency field, else the company's. */
  const previewCurrency = () => {
    const name = currencyFieldOf(command);
    const value = name ? values[name] : undefined;
    return typeof value === 'string' && value !== '' ? value : name && openedDraft !== undefined ? undefined : currency;
  };
  /** An empty date field shows the same-named date of the simulated event as its placeholder (F22). */
  const simulatedDate = (name: string): string | undefined => {
    const raw = simulatedEvent?.data[name];
    return typeof raw === 'string' && ISO_DATE.test(raw) ? raw : undefined;
  };
  /** Document lines (quantity × unit price) of a form with a preview show the simulated line amount (F25). */
  const showsLineAmount = (field: FieldMeta) => {
    const names = new Set((field.fields ?? []).map((f) => f.name));
    return previewEnabled && names.has('quantity') && names.has('unitPrice') && !names.has('amount');
  };
  const simulatedLineAmounts = (name: string): string[] => {
    const event = previewResult && previewResult.status !== 'refused' ? previewResult.events.find((e) => Array.isArray(e.data[name])) : undefined;
    const simulated = (event?.data[name] as unknown[] | undefined) ?? [];
    const field = command.fields.find((f) => f.name === name);
    const rows = Array.isArray(values[name]) ? (values[name] as FormValues[]) : [];
    // By the event's lineNo: the k-th line sent (blank lines are not sent) is lineNo k + 1.
    const byLineNo = new Map<number, unknown>();
    for (const line of simulated) {
      const no = line && typeof line === 'object' ? Number((line as Record<string, unknown>)['lineNo']) : NaN;
      if (Number.isInteger(no)) byLineNo.set(no, (line as Record<string, unknown>)['amount']);
    }
    let k = 0;
    return rows.map((row) => {
      if (field && isBlankLine(field, row)) return '';
      const raw = byLineNo.get(++k);
      const value = typeof raw === 'number' ? String(raw) : typeof raw === 'string' ? raw : '';
      // As the server rounded it, never rounded here; padded to two decimals like the preview totals (the
      // browser does not know currency precisions yet, and the wire drops trailing zeros).
      return isCanonicalDecimal(value) ? formatDecimal(value, locale, Math.max(2, decimalsOf(value))) : '';
    });
  };

  /**
   * A member of each row's simulated line, from the first simulated event with the lines, or '' for a blank row or a line
   * without it. Read only, never computed here. On a create the k-th line sent is lineNo k + 1. On a change (`ownLineNo`)
   * a row is matched by its own lineNo, and a new row (no lineNo yet: the server numbers it) gets ''.
   */
  const simulatedLineMember = (name: string, member: string, ownLineNo = false): string[] => {
    const event = previewResult && previewResult.status !== 'refused' ? previewResult.events.find((e) => Array.isArray(e.data[name])) : undefined;
    const simulated = (event?.data[name] as unknown[] | undefined) ?? [];
    const field = command.fields.find((f) => f.name === name);
    const rows = Array.isArray(values[name]) ? (values[name] as FormValues[]) : [];
    const byLineNo = new Map<number, unknown>();
    for (const line of simulated) {
      const no = line && typeof line === 'object' ? Number((line as Record<string, unknown>)['lineNo']) : NaN;
      if (Number.isInteger(no)) byLineNo.set(no, (line as Record<string, unknown>)[member]);
    }
    let k = 0;
    return rows.map((row) => {
      if (field && isBlankLine(field, row)) return '';
      k++;
      const own = row['lineNo'] === '' || row['lineNo'] === null || row['lineNo'] === undefined ? NaN : Number(row['lineNo']);
      if (ownLineNo && !Number.isInteger(own)) return '';
      const raw = byLineNo.get(ownLineNo ? own : k);
      return typeof raw === 'number' ? String(raw) : typeof raw === 'string' ? raw : '';
    });
  };
  /**
   * Lines with a hidden `priceRule` (sales and purchase order lines, spec price-rules PR55): for each row left without a
   * unit price, the price the simulation's line got and the rule that set it; null for the other rows and fields.
   */
  const simulatedRulePrices = (field: FieldMeta): ({ price: string; rule: string } | null)[] | null => {
    if (!previewEnabled || !(field.fields ?? []).some((f) => f.name === 'priceRule') || !(field.fields ?? []).some((f) => f.name === 'unitPrice')) return null;
    // A command that changes a stored record (it carries `expectedVersion`, e.g. sales.change-order) keeps its lines'
    // numbers: rows are matched by their own lineNo, and new rows show nothing until saved (review m1).
    const change = command.fields.some((f) => f.name === 'expectedVersion');
    const prices = simulatedLineMember(field.name, 'unitPrice', change);
    const rules = simulatedLineMember(field.name, 'priceRule', change);
    const rows = Array.isArray(values[field.name]) ? (values[field.name] as FormValues[]) : [];
    return rows.map((row, i) => {
      const typed = row['unitPrice'];
      if (typed !== undefined && typed !== null && typed !== '') return null;
      const price = prices[i] ?? '';
      return isCanonicalDecimal(price) ? { price: formatDecimal(price, locale, Math.max(2, decimalsOf(price))), rule: rules[i] ?? '' } : null;
    });
  };

  /**
   * A line field with a `defaultFrom` hint (spec vat-from-item T31): for each row, the value the live simulation chose
   * for it, read from the hinted event's lines (by lineNo, else by position of the lines sent), or '' when none.
   * The browser computes nothing; it shows what the server will default. Null when the field has no such hint.
   */
  const simulatedLineDefaults = (linesName: string, childName: string): string[] | null => {
    const from = usableView?.fieldHints?.[`${linesName}[].${childName}`]?.defaultFrom;
    const target = from ? /^([^.[\]]+)\[\]\.([^.[\]]+)$/.exec(from.field) : null;
    if (!from || !target) return null;
    const event = previewResult && previewResult.status !== 'refused' ? previewResult.events.find((e) => e.type === from.event) : undefined;
    const simulated = Array.isArray(event?.data[target[1]!]) ? (event!.data[target[1]!] as unknown[]) : [];
    const records = simulated.map((line) => (line && typeof line === 'object' ? (line as Record<string, unknown>) : {}));
    const field = command.fields.find((f) => f.name === linesName);
    const rows = Array.isArray(values[linesName]) ? (values[linesName] as FormValues[]) : [];
    const byLineNo = records.some((r) => Number.isInteger(Number(r['lineNo'])) && r['lineNo'] !== undefined);
    let k = 0;
    return rows.map((row) => {
      if (field && isBlankLine(field, row)) return '';
      const index = k++;
      const record = byLineNo ? records.find((r) => Number(r['lineNo']) === index + 1) : records[index];
      const raw = record?.[target[2]!];
      return typeof raw === 'string' ? raw : '';
    });
  };

  // A value the server says is missing reads "Required." in the UI language (ADR 0009 item 7).
  const shownErrors = useMemo(
    () => errors.map((e) => (e.code === 'contract.invalid-payload' && e.rule === 'required' && e.field ? { ...e, message: t('form.valueRequired') } : e)),
    [errors, t],
  );
  // The refusal of a missing reason (kernel.reason-required, field provenance.reason) shows at the Reason field (PV54).
  const reasonErrors = useMemo(
    () => (asksReason ? shownErrors.filter((e) => typeof e.field === 'string' && normalizeFieldPath(e.field) === REASON_FIELD) : []),
    [shownErrors, asksReason],
  );
  const errorMap = useMemo(() => mapErrorsToFields(shownErrors.filter((e) => !reasonErrors.includes(e)), layout), [shownErrors, reasonErrors, layout]);

  // Keyboard first: after a refusal, focus moves to the first field in error, else the summary.
  useEffect(() => {
    if (errors.length === 0) return;
    const form = formRef.current;
    const target = form?.querySelector<HTMLElement>('[aria-invalid="true"]') ?? form?.querySelector<HTMLElement>('[role="alert"]');
    target?.focus();
  }, [errors]);
  const suggestion = (s: SuggestedCommand) => onSuggestion?.(s);

  const currencyFor = (field: FieldMeta, line?: FormValues): string | undefined => {
    if (field.type !== 'money') return undefined;
    const name = field.currencyField;
    const fromLine = name && line ? line[name] : undefined;
    const fromCommand = name ? valuesRef.current[name] : undefined;
    const value = [fromLine, fromCommand].find((v) => typeof v === 'string' && v !== '');
    if (typeof value === 'string') return value;
    // An empty currency field the form does not fill in (a change command's optional currency: empty keeps the stored
    // one; a draft's that has none, DR83) is not the company's currency: the amount shows no currency (spec ui-hints UH28).
    return name && (name !== requiredCurrencyFieldOf(command) || openedDraft !== undefined) ? undefined : currency;
  };

  const enumSearch = (field: FieldMeta) => (query: string) => {
    const options =
      field.type === 'boolean'
        ? [
            { id: 'true', label: t('widget.yes') },
            { id: 'false', label: t('widget.no') },
          ]
        : (field.options ?? []).map((o) => ({ id: o.value, label: text(o.label) }));
    const q = foldText(query.trim());
    return Promise.resolve(q ? options.filter((o) => foldText(o.label).includes(q) || foldText(o.id).includes(q)) : options);
  };

  const enumValue = (field: FieldMeta, value: unknown): LookupOption | null => {
    if (value === '' || value === null || value === undefined) return null;
    if (field.type === 'boolean') return { id: String(value), label: String(value) === 'true' ? t('widget.yes') : t('widget.no') };
    const option = field.options?.find((o) => o.value === value);
    return option ? { id: option.value, label: text(option.label) } : { id: String(value), label: String(value) };
  };

  /** One field widget. `path` is the payload path; `cell` is set inside a lines grid: its line, and that line's number. */
  const renderField = (
    field: FieldMeta,
    widget: LayoutItem['widget'],
    label: string,
    path: string,
    value: unknown,
    onChange: (value: unknown) => void,
    cell?: { line: FormValues; no: number; placeholder?: string; errors?: readonly TypedError[] },
  ) => {
    /** In a line the name says of which: "Quantity, Line 1". On its card the line's own part of it is not visible. */
    const ofLine = cell ? `, ${t('form.line', { n: cell.no })}` : '';
    const common = {
      id: domId(command.name, path),
      label: label + ofLine,
      required: cell ? cellRequired(field, cell.line) : fieldRequired(field, valuesRef.current),
      errors: cell?.errors ?? errorMap.byPath[path],
      onSuggestion: suggestion,
      commandLabel,
      onCommit: () => {
        markEntered(path);
        onCommit();
      },
      labelHidden: cell && phone ? ofLine : cell !== undefined,
      help: cell ? undefined : field.help ? text(field.help) : undefined,
      onInputValidity: (valid: boolean) => {
        if (valid) invalidInputs.current.delete(path);
        else invalidInputs.current.add(path);
      },
      onResolving: (settled: Promise<void>) => {
        resolving.current.add(settled);
        void settled.finally(() => resolving.current.delete(settled));
      },
    };
    const str = typeof value === 'string' ? value : value === null || value === undefined ? '' : field.json ? JSON.stringify(value) : String(value);
    if (!cell && lockedFields?.includes(path)) {
      // The record's own reference (or the version a restore sets back) is shown, never offered for change:
      // an Edit of one record can never be saved onto another (spec slice-1-hardening H15, H17).
      if (value && typeof value === 'object') {
        // A reference shows its name as text, as the record does.
        const option = value as LookupOption;
        return (
          <FieldShell id={common.id} label={label} required={field.required} errors={common.errors} onSuggestion={suggestion} commandLabel={commandLabel}>
            {(aria) => (
              <output {...aria} className="input input-static">
                {option.label || option.id}
              </output>
            )}
          </FieldShell>
        );
      }
      return <TextWidget {...common} value={str} onChange={() => undefined} readOnly />;
    }
    // Lists (production-web.md mechanism 1): a text list is one input of values separated by commas, spaces or line
    // breaks; a date list adds each picked day as a chip; an enum list is a group of check boxes.
    if (field.type === 'text-list') {
      const typed = Array.isArray(value) ? value.join(', ') : str;
      return <TextWidget {...common} value={typed} onChange={onChange} wrap />;
    }
    if (field.type === 'date-list') {
      const days = Array.isArray(value) ? (value as unknown[]).filter((d): d is string => typeof d === 'string' && d !== '') : [];
      return <DateListWidget {...common} value={days} onChange={onChange} today={today} />;
    }
    if (field.type === 'enum' && field.multiple) {
      const ticked = Array.isArray(value) ? (value as unknown[]).map(String) : str !== '' ? [str] : [];
      return <CheckboxGroupWidget {...common} value={ticked} onChange={onChange} options={(field.options ?? []).map((o) => ({ value: o.value, label: text(o.label) }))} />;
    }
    // The text widget may be chosen for numbers and dates (catalog), but their values must still be
    // parsed exactly: numbers and dates always get their own input.
    const effective =
      widget === 'text' && (field.type === 'integer' || field.type === 'decimal')
        ? 'number'
        : widget === 'text' && field.type === 'money'
          ? 'money'
          : widget === 'text' && field.type === 'date'
            ? 'date'
            : widget;
    switch (effective) {
      case 'number':
        // A decimal's scale is its precision, not a display width: a quantity shows 3, not 3.000.
        return <NumberWidget {...common} value={str} onChange={onChange} integer={field.type === 'integer'} scale={field.type === 'money' ? field.scale : undefined} />;
      case 'money':
        return <MoneyWidget {...common} value={str} onChange={onChange} scale={field.scale} currency={cell && !phone ? undefined : currencyFor(field, cell?.line)} />;
      case 'date':
        return <DateWidget {...common} value={str} onChange={onChange} today={today} placeholderDate={cell || str !== '' ? undefined : simulatedDate(field.name)} />;
      case 'lookup':
        if (field.type === 'reference') {
          const entity = field.reference?.entity ?? field.name;
          // A picker narrowed by what the form already says (spec ui-polish U37, U38), e.g. the payment's customer.
          const filter = resolveLookupFilter(usableView?.fieldHints?.[path.replace(/\[\d+\]/g, '[]')]?.lookupFilter, values);
          const missing = 'missing' in filter ? command.fields.find((f) => f.name === filter.missing) : undefined;
          const search = (q: string) => ('filters' in filter && filter.filters ? client.lookup(entity, q, companyId, filter.filters) : client.lookup(entity, q, companyId));
          if (field.multiple) {
            // Several records (e.g. a count's counters): picked ones as tags, the picker adds one more.
            const picked = Array.isArray(value) ? (value as (LookupOption | string)[]).filter((v) => v !== '' && v !== null && v !== undefined) : [];
            return (
              <MultiLookupWidget
                {...common}
                value={picked}
                onChange={onChange}
                {...('missing' in filter ? { blocked: t('lookup.fillFirst', { field: missing ? text(missing.label) : filter.missing }) } : {})}
                searchKey={JSON.stringify(filter)}
                search={search}
              />
            );
          }
          if (field.reference?.codesOf) {
            return <CodeLookup {...common} value={value} onChange={onChange} codesOf={field.reference.codesOf} load={() => client.lookup(entity, '', companyId)} placeholder={cell?.placeholder} />;
          }
          if (field.lookupInteger) {
            // A line-number picker (production-web.md mechanism 6, PW116): a prefilled number shows as the option whose
            // id equals it, asked with the lookup's filters only (never q=1, which would match 10 and 11 too).
            // Ruling PW-E7: an option whose id is no whole number is a view problem. It is reported as invalid views
            // are (the console) and never offered, so the picker cannot put a non-number into an integer field.
            const hint = `fieldHints.${path.replace(/\[\d+\]/g, '[]')}`;
            const wholeNumbers = (options: LookupOption[]) =>
              options.filter((option) => {
                if (/^-?\d+$/.test(option.id)) return true;
                console.warn(`View ${usableView?.id ?? command.name}: view.invalid-shape at ${hint}: lookup option "${option.id}" is not a whole number.`);
                return false;
              });
            const scope = `${entity}|${companyId}|${JSON.stringify(filter)}`;
            const allOptions = () => {
              let pending = exactOptions.current.get(scope);
              if (!pending) {
                const filters = 'filters' in filter ? filter.filters : undefined;
                pending = client.lookup(entity, '', companyId, filters, EXACT_LOOKUP_LIMIT).then(wholeNumbers);
                pending.catch(() => exactOptions.current.delete(scope));
                exactOptions.current.set(scope, pending);
              }
              return pending;
            };
            return (
              <ExactLookup
                {...common}
                value={value}
                onChange={onChange}
                {...('missing' in filter ? { blocked: t('lookup.fillFirst', { field: missing ? text(missing.label) : filter.missing }) } : {})}
                searchKey={JSON.stringify(filter)}
                search={(q) => search(q).then(wholeNumbers)}
                options={allOptions}
                optionsEpoch={exactOptionsEpoch}
                placeholder={value ? undefined : cell?.placeholder}
              />
            );
          }
          return (
            <LookupWidget
              {...common}
              value={value && typeof value === 'object' ? (value as LookupOption) : null}
              onChange={onChange}
              {...('missing' in filter ? { blocked: t('lookup.fillFirst', { field: missing ? text(missing.label) : filter.missing }) } : {})}
              searchKey={JSON.stringify(filter)}
              search={search}
              placeholder={value ? undefined : cell?.placeholder}
            />
          );
        }
        return (
          <LookupWidget {...common} value={enumValue(field, value)} onChange={(option) => onChange(option ? option.id : '')} search={enumSearch(field)} />
        );
      default:
        // A line's free text wraps and grows rather than scrolling sideways (#239, F28).
        return <TextWidget {...common} value={str} onChange={onChange} maxLength={field.maxLength} wrap={cell !== undefined && field.type === 'text'} />;
    }
  };

  const renderLines = (item: LayoutItem) => {
    const field = item.field;
    const rows = Array.isArray(values[field.name]) ? (values[field.name] as FormValues[]) : [];
    // Tertiary cells (a sales line's shipment and supply date, #478) are columns only behind the toggle, or when a line
    // has a value or an error in them; the table stays narrow for a line typed by hand.
    const open = lineFieldsOpen[field.name] === true;
    if (!revealedLineFields.current.has(field.name)) revealedLineFields.current.set(field.name, new Set());
    // Text that does not parse reveals its cell like an error does: it can never be hidden with the toggle (#479 review).
    const problemPaths = [...Object.keys(errorMap.byPath), ...invalidInputs.current, ...(turnedIn ? [turnedIn] : [])];
    const columns = lineColumns(field.name, field.fields ?? [], rows, problemPaths, open, revealedLineFields.current.get(field.name)!);
    const addLineId = domId(command.name, `${field.name}-add-line`);
    const children = columns.shown;
    const gridId = domId(command.name, `${field.name}-grid`);
    const label = text(item.label);
    /** Line fields use the same catalog rules as top-level fields. */
    const cellWidget = (child: FieldMeta) => (child.type === 'lines' ? 'text' : widgetFor(child));
    /** Free text takes the free width of the table. On a card a number, an amount and a date take half a row. */
    const cellClass = (child: FieldMeta) => {
      const widget = cellWidget(child);
      if (widget === 'text') return child.type === 'text' ? 'lines-cell-wide' : undefined;
      return widget === 'number' || widget === 'money' || widget === 'date' ? 'line-card-short' : undefined;
    };
    // On a phone each line has its own cells and its own button for the rest.
    const cards = phone
      ? rows.map((row, i) => {
          const key = lineKey(row, i);
          if (!seenInCards.current.has(key)) seenInCards.current.set(key, new Set());
          return lineCard(field.name, i, field.fields ?? [], row, problemPaths, (child) => cellRequired(child, row), openCards[key] === true, seenInCards.current.get(key)!);
        })
      : null;
    // Cards have no column headers, which tell two lists of one form apart: there each list has its name above its cards,
    // unless its section has it already.
    const section = layout.sections.find(({ items }) => items.includes(item));
    const named = phone && layout.sections.flatMap(({ items }) => items).filter((i) => i.widget === 'grid').length > 1 && !(section?.title && text(section.title) === label);
    const CardTitle = named ? 'h3' : 'h2';
    const cellsOf = (index: number) => cards?.[index]?.shown ?? children;
    const known = new Set(rows.flatMap((_, i) => cellsOf(i).map((c) => `${field.name}[${i}].${c.name}`)));
    // The signed amount entered as Debit and Credit (spec general-journal-ui §3): two cells in its place, the totals and
    // the running difference under the grid.
    const amount = debitCreditChild(field, usableView)?.name;
    const setDebitCredit = (index: number, side: 'debit' | 'credit', value: unknown) =>
      setField(
        field.name,
        lines(field.name).map((line, i) => {
          if (i !== index || !amount) return line;
          const cells = debitCreditOf(line, amount);
          const typed = typeof value === 'string' ? value : value === null || value === undefined ? '' : String(value);
          return withDebitCredit(line, amount, side === 'debit' ? typed : cells.debit, side === 'credit' ? typed : cells.credit);
        }),
      );
    // The line amount the simulation computed (F25): read only, never computed here (no rounding rule in the browser).
    const amounts = showsLineAmount(field) ? simulatedLineAmounts(field.name) : null;
    // What the server defaults for empty hinted cells, e.g. a line's tax category (spec vat-from-item T31).
    const defaults = new Map((field.fields ?? []).map((c) => [c.name, simulatedLineDefaults(field.name, c.name)] as const));
    // The price a bound price rule gave a line left without one, and the rule's title (spec price-rules PR55).
    const rulePrices = simulatedRulePrices(field);
    // Errors on the lines as a whole, or on lines and fields the grid does not show.
    const gridErrors = Object.entries(errorMap.byPath)
      .filter(([path]) => path === field.name || (path.startsWith(`${field.name}[`) && !known.has(path)))
      .flatMap(([, list]) => list);

    const removeButton = (index: number) => (
      // Out of the Tab order: Tab goes from cell to cell; Ctrl+Delete removes the line (F27).
      <button
        type="button"
        className={phone ? 'button button-quiet' : 'button button-small button-quiet'}
        tabIndex={-1}
        aria-label={t('form.removeLine', { n: index + 1 })}
        title={`${t('form.removeLine', { n: index + 1 })} (Ctrl+Delete)`}
        aria-keyshortcuts="Control+Delete"
        onClick={() => removeLine(field.name, index)}
      >
        {/* An icon keeps the lines table narrow enough to sit beside the Simulation panel (#222). */}
        <IconTrash size={16} stroke={1.75} aria-hidden="true" />
      </button>
    );
    /** The foot of a line's card: the button for its other cells, and the amount once it is known. */
    const cardFoot = (row: FormValues, index: number) => {
      const key = lineKey(row, index);
      const isOpen = openCards[key] === true;
      // An open card keeps its button, also when a value has left nothing to hide: the cursor may be on its way there.
      const hasButton = isOpen || (cards?.[index]?.rest.length ?? 0) > 0;
      const total = amounts?.[index];
      if (!hasButton && !total) return null;
      return (
        <td className="line-card-foot">
          {hasButton && (
            <button
              type="button"
              className="button button-small button-quiet"
              aria-expanded={isOpen}
              aria-controls={`${gridId}-${index}`}
              aria-label={`${isOpen ? t('form.fewerLineFields') : t('form.moreLineFields')}, ${t('form.line', { n: index + 1 })}`}
              onClick={(event) => {
                const button = event.currentTarget;
                // Safari leaves the cursor in a field when a button is pressed: what is typed there is taken first.
                button.focus();
                flushSync(() => setOpenCards((o) => ({ ...o, [key]: !isOpen })));
                // With nothing to hide the button goes: the focus goes to the card's title, not to the page.
                if (!button.isConnected) document.getElementById(`${gridId}-${index}-title`)?.focus({ preventScroll: true });
              }}
            >
              {isOpen ? <IconChevronUp size={14} stroke={1.75} aria-hidden="true" /> : <IconChevronDown size={14} stroke={1.75} aria-hidden="true" />}
              {isOpen ? t('form.fewerLineFields') : t('form.moreLineFields')}
            </button>
          )}
          {total && (
            <span className="line-card-amount">
              <span className="field-label">{t('form.amount')}</span> <span className="numeric">{total}</span>
            </span>
          )}
        </td>
      );
    };

    // The same rows are laid out as cards on a phone, so that turning it loses nothing that is typed, nor the cursor. A table
    // that is wider than its place scrolls in the box (#1072). Cards need none; it stays, without its style, for the same reason.
    return (
      <div className="lines-editor" role="group" aria-label={label}>
        {named && <h2 className="lines-title">{label}</h2>}
        <ScrollBox className={phone ? '' : 'table-scroll'}>
          <table id={gridId} className={phone ? 'line-cards' : 'grid lines-grid'} role={phone ? 'presentation' : undefined}>
            {!phone && <caption className="visually-hidden">{label}</caption>}
            {!phone && (
              <thead>
                <tr>
                  <th scope="col" className="lines-index">
                    #
                  </th>
                  {children.map((child) => {
                    const kind = child.type === 'money' ? 'money' : child.type === 'integer' || child.type === 'decimal' ? 'number' : 'text';
                    if (child.name === amount) {
                      return [t('form.debit'), t('form.credit')].map((side) => (
                        <th key={`${child.name}-${side}`} scope="col" data-align="right">
                          {columnHeader({ key: child.name, label: side, kind, currency: currencyFor(child) })}
                        </th>
                      ));
                    }
                    return (
                      <th key={child.name} scope="col" data-align={kind === 'text' ? 'left' : 'right'}>
                        {columnHeader({ key: child.name, label: text(child.label), kind, currency: currencyFor(child) })}
                        {/* Required on every line, or (a conditional rule, #468) on any line shown now. */}
                        {(cellRequired(child) || rows.some((line) => cellRequired(child, line))) && (
                          <span className="field-required" aria-hidden="true">
                            {' '}
                            *
                          </span>
                        )}
                      </th>
                    );
                  })}
                  {amounts && (
                    <th scope="col" data-align="right" className="lines-amount">
                      {/* No "(EUR)" here: the unit price header already names the currency once (FormRenderer.realContracts test). */}
                      {t('form.amount')}
                    </th>
                  )}
                  <th scope="col">
                    <span className="visually-hidden">{t('form.remove')}</span>
                  </th>
                </tr>
              </thead>
            )}
            <tbody>
              {rows.length === 0 && (
                <tr>
                  <td colSpan={children.length + (amounts ? 3 : 2) + (amount ? 1 : 0)} className="grid-empty">
                    {t('form.noLines')}
                  </td>
                </tr>
              )}
              {rows.map((row, index) => (
                <tr
                  key={lineKey(row, index)}
                  data-lines={field.name}
                  data-index={index}
                  {...(phone ? { id: `${gridId}-${index}`, role: 'group', 'aria-labelledby': `${gridId}-${index}-title` } : {})}
                >
                  {phone ? (
                    <td className="line-card-head">
                      <CardTitle id={`${gridId}-${index}-title`} className="line-card-title" tabIndex={-1}>
                        {t('form.line', { n: index + 1 })}
                      </CardTitle>
                      {removeButton(index)}
                    </td>
                  ) : (
                    <td className="lines-index">{index + 1}</td>
                  )}
                  {cellsOf(index).map((child) => {
                    if (child.name === amount) {
                      const path = `${field.name}[${index}].${child.name}`;
                      const cells = debitCreditOf(row, amount);
                      // The server's error on the amount shows on the filled cell, Debit when both are empty (GJU39); a row
                      // with both is invalid on its Debit cell (GJU36).
                      const onCredit = cells.credit !== '' && cells.debit === '';
                      const server = errorMap.byPath[path] ?? [];
                      const both: TypedError[] = hasBoth(row, amount) ? [{ code: 'client.debit-and-credit', message: t('form.debitAndCredit'), field: path }] : [];
                      const cell = { ...child, required: false };
                      return [
                        <td key={`${child.name}-debit`} className="line-card-short">
                          {renderField(cell, cellWidget(child), t('form.debit'), path, cells.debit, (v) => setDebitCredit(index, 'debit', v), {
                            line: row,
                            no: index + 1,
                            errors: [...both, ...(onCredit ? [] : server)],
                          })}
                        </td>,
                        <td key={`${child.name}-credit`} className="line-card-short">
                          {renderField(cell, cellWidget(child), t('form.credit'), `${path}#credit`, cells.credit, (v) => setDebitCredit(index, 'credit', v), {
                            line: row,
                            no: index + 1,
                            errors: onCredit ? server : [],
                          })}
                        </td>,
                      ];
                    }
                    return (
                    <td key={child.name} data-field={child.name} className={cellClass(child)}>
                      {renderField(
                        child,
                        cellWidget(child),
                        text(child.label),
                        `${field.name}[${index}].${child.name}`,
                        row[child.name],
                        (value) => setLineField(field.name, index, child.name, value),
                        { line: row, no: index + 1, placeholder: defaults.get(child.name)?.[index] ? t('form.defaultValue', { value: defaults.get(child.name)![index]! }) : undefined },
                      )}
                      {child.name === 'unitPrice' && rulePrices?.[index] && (
                        <div className="line-simulated">
                          <span className="numeric">{rulePrices[index]!.price}</span>
                          {rulePrices[index]!.rule && <PriceRuleMarker rule={rulePrices[index]!.rule} />}
                        </div>
                      )}
                    </td>
                    );
                  })}
                  {amounts && !phone && (
                    <td className="lines-amount numeric">
                      {amounts[index] ?? ''}
                    </td>
                  )}
                  {!phone && <td>{removeButton(index)}</td>}
                  {phone && cardFoot(row, index)}
                </tr>
              ))}
            </tbody>
          </table>
        </ScrollBox>
        <div className="lines-actions">
          <button id={addLineId} type="button" className="button button-small" onClick={() => addLine(field.name, field)}>
            <IconPlus size={14} stroke={1.75} aria-hidden="true" />
            {t('form.addLine')}
          </button>
          {!phone && columns.hasTertiary && (open || columns.hidden.length > 0) && (
            <button
              type="button"
              className="button button-small button-quiet"
              aria-expanded={open}
              aria-controls={gridId}
              title={open ? undefined : columns.hidden.map((c) => text(c.label)).join(', ')}
              onClick={(event) => {
                const button = event.currentTarget;
                flushSync(() => setLineFieldsOpen((o) => ({ ...o, [field.name]: !open })));
                // "Fewer line fields" with every tertiary cell revealed removes the toggle: focus goes to Add line, not the body.
                if (!button.isConnected) document.getElementById(addLineId)?.focus();
              }}
            >
              {open ? <IconChevronUp size={14} stroke={1.75} aria-hidden="true" /> : <IconChevronDown size={14} stroke={1.75} aria-hidden="true" />}
              {open ? t('form.fewerLineFields') : t('form.moreLineFields')}
            </button>
          )}
        </div>
        {/* A cell's help once under the grid, named by its column. */}
        {/* Scoped to order lines with a price rule (spec price-rules "Forms"): their optional unit price's hint. */}
        {(field.fields ?? []).some((f) => f.name === 'priceRule') && children.some((c) => c.help) && (
          <div className="lines-help">
            {children
              .filter((c) => c.help)
              .map((c) => (
                <div key={c.name} className="field-help">
                  {`${text(c.label)}: ${text(c.help)}`}
                </div>
              ))}
          </div>
        )}
        {amount && <DebitCreditTotals totals={debitCreditTotals(rows, amount)} idPrefix={domId(command.name, `${field.name}-totals`)} />}
        {gridErrors.length > 0 && <ErrorDisplay errors={gridErrors} variant="inline" onSuggestion={suggestion} commandLabel={commandLabel} />}
      </div>
    );
  };

  const renderItem = (item: LayoutItem) => (
    <div key={item.path} className="form-item" style={{ gridColumn: `span ${item.span}` }}>
      {item.widget === 'grid'
        ? renderLines(item)
        : renderField(item.field, item.widget, text(item.label), item.path, values[item.path], (value) => {
            markEntered(item.path);
            setField(item.path, value);
          })}
    </div>
  );

  // A collapsed section opens when an error lands in it, so no refusal is hidden.
  const hasErrors = (section: (typeof layout.sections)[number]) =>
    section.items.some((i) => Object.keys(errorMap.byPath).some((p) => p === i.path || p.startsWith(`${i.path}[`)));

  const title = usableView ? text(usableView.title) : text(command.label);
  const sections = layout.sections.map((section) => {
    const body = (
      <FormSection key={section.id} title={section.title ? text(section.title) : undefined} columns={section.columns}>
        {section.items.map(renderItem)}
      </FormSection>
    );
    if (!section.collapsed) return body;
    return (
      <details key={section.id} className="form-more" open={moreOpen || hasErrors(section)}>
        <summary
          onClick={(e) => {
            e.preventDefault(); // state drives `open`, so it behaves the same in every browser
            setMoreOpen((o) => !o);
          }}
        >
          {t('form.moreFields')}
        </summary>
        <FormSection columns={section.columns}>{section.items.map(renderItem)}</FormSection>
      </details>
    );
  });

  return (
    <div ref={layoutRef} className={previewEnabled ? `form-layout form-layout-preview${stacked ? ' form-layout-stacked' : ''}` : 'form-layout'}>
      {/* Measured for the layout: the width the fields really get, without the preview column. */}
      <div ref={containerRef} className="form-main">
        <h1 className="page-title">{title}</h1>
        {/* The command's own hint, only on a form with nothing to fill in (the Reason box aside) and only in the person's
            language, never the other one: e.g. that it acts on the company the person is in (spec company-archive CA59). */}
        {commandHint && !committed && <p className="muted">{commandHint}</p>}
        {viewIssues.length > 0 && <p className="notice notice-warning">{t('form.invalidView')}</p>}
        {browserZoneNote && !committed && hasDateField(command.fields) && (
          <p className="notice" role="note">
            {t('form.timeZoneFallback', { zone: browserTimeZone() })}
          </p>
        )}
        {committed && landing ? (
          <p className="muted">{t('app.loading')}</p>
        ) : committed ? (
          <CommittedResult result={committed} notes={commitNotes} onNew={startNew} records={records ?? []} onOpenRecord={onOpenRecord} warningLabel={warningLabel} commandLabel={commandLabel} />
        ) : (
          <form ref={formRef} className="form" noValidate onSubmit={submit} onKeyDown={onKeyDown} onBlur={onFieldLeft} aria-label={title}>
            {held && (
              <ApprovalNotice
                approvalId={held.result.approvalId}
                message={changedSinceHold ? t('approval.earlierWaiting') : undefined}
                details={[
                  ...(held.earlier > 0 && !changedSinceHold ? [t('approval.earlierToo')] : []),
                  ...(held.lostMayWait && !changedSinceHold ? [t('approval.lostMayWait')] : []),
                  ...(held.kind === 'post' && filesNotAttached.length > 0 ? [t('approval.filesNotAttached', { names: filesNotAttached.join(', ') })] : []),
                ]}
                focusKey={held.shown}
              />
            )}
            {found && (
              <FoundNotice
                results={found.results}
                mayWait={found.mayWait}
                versionUpdated={found.versionUpdated}
                noDraft={found.via === 'draft'}
                files={takesFiles ? uploads.stored.map((item) => item.content.fileName) : []}
                shown={found.shown}
                records={records ?? []}
                companyId={companyId}
                onOpenRecord={onOpenRecord}
              />
            )}
            {errorMap.unplaced.length > 0 && <ErrorDisplay errors={errorMap.unplaced} onSuggestion={suggestion} commandLabel={commandLabel} />}
            {errors.length > 0 && errorMap.unplaced.length === 0 && (
              <p className="visually-hidden" role="alert">
                {t('form.refused')}
              </p>
            )}
            {sections}
            {usableView?.queryPreview && (
              <QueryPreviewPanel
                preview={usableView.queryPreview}
                fields={command.fields}
                values={values}
                client={client}
                companyId={companyId}
                query={queries?.find((q) => q.name === usableView.queryPreview?.query)}
                currency={currency}
                delay={simulateDelay}
              />
            )}
            {takesFiles && (
              <SourceDocuments
                uploads={uploads}
                unlinked={unlinked}
                busy={submitting}
                onTryAgain={() => void linkAgain()}
                onOpenPosted={() => {
                  // A lasting refusal (FU44): go to the posted record, where the file can be added on its Attachments tab.
                  if (!unlinked) return;
                  const { result, notes } = unlinked;
                  setUnlinked(null);
                  finishCommit(result, null, notes);
                }}
              />
            )}
            {asksReason && (
              <ReasonField
                id={domId(command.name, REASON_FIELD)}
                value={reason}
                onChange={setReason}
                errors={reasonErrors}
                onSuggestion={suggestion}
                commandLabel={commandLabel}
              />
            )}
            <div className="form-actions">
              <button
                type="submit"
                className="button button-primary"
                disabled={submitting || filesHold || postBlock(values) !== null}
                aria-keyshortcuts="Control+Enter"
                {...(takesFiles && uploads.blocked ? { 'aria-describedby': domId(command.name, 'files-blocked') } : {})}
              >
                {text(command.label)}
              </button>
              <span className="form-shortcut" aria-hidden="true">
                {t('form.shortcut')}
              </span>
              {saveDraftCommand && (
                // Keeps what is typed without posting it (spec sales-invoice-drafts, Web); on a form that holds a draft
                // (opened from it, or found after a lost answer) off until something changes (DR74).
                <button
                  type="button"
                  className="button"
                  disabled={submitting || filesHold || (draftIdOf(values) !== undefined && !dirty) || (held?.kind === 'post' && !valuesChangedSinceHold)}
                  onClick={() => void saveDraft()}
                >
                  {t('form.saveDraft')}
                </button>
              )}
              {submitting && <span className="form-status">{t('form.saving')}</span>}
              {takesFiles && uploads.blocked && (
                <span id={domId(command.name, 'files-blocked')} className="form-status">
                  {t('upload.formBlocked')}
                </span>
              )}
            </div>
          </form>
        )}
      </div>
      {previewEnabled && !committed && (
        <aside ref={previewRef} className="preview" aria-labelledby={`${domId(command.name, 'preview')}-title`} aria-busy={preview.running}>
          <h2 id={`${domId(command.name, 'preview')}-title`} className="section-title">
            {t('preview.title')}
          </h2>
          <p className="muted">{t('preview.help')}</p>
          {preview.running && !incomplete && <p className="muted">{t('preview.running')}</p>}
          {!previewResult && (incomplete || !preview.running) && <p className="muted">{t(incomplete ? 'preview.incomplete' : 'preview.empty')}</p>}
          {previewResult && previewResult.status === 'refused' && (
            <div className="preview-refused">
              <p className="preview-refused-title">{t('preview.refused')}</p>
              <ErrorDisplay errors={previewResult.errors} variant="inline" onSuggestion={suggestion} commandLabel={commandLabel} />
            </div>
          )}
          {previewResult && previewResult.status !== 'refused' && (
            <>
              {/* Above the number and the lines: what the command would be accepted despite (spec command-warnings CW70). */}
              <WarningList warnings={previewResult.warnings} label={warningLabel} commandLabel={commandLabel} />
              {previewResult.numbers.map((n) => (
                <p key={`${n.series}-${n.number}`} className="preview-number">
                  {t('preview.number')}: <strong>{n.number}</strong> {n.preview && <span className="muted">({t('preview.notDrawn')})</span>}
                </p>
              ))}
              <PreviewTotals totals={usableView?.totals ?? []} result={previewResult} currency={previewCurrency()} />
              {(usableView?.previewLists ?? []).map((list) => (
                <PreviewList key={`${list.event}.${list.field}`} list={list} result={previewResult} />
              ))}
              {journalPreview && <JournalLinesTable caption={t('preview.journalLines')} lines={previewResult.journalLines} />}
            </>
          )}
        </aside>
      )}
    </div>
  );
}


/** Where a command's reason travels when it has no member of its own (spec provenance-and-activity-log section 1). */
const REASON_FIELD = 'provenance.reason';

/** The most characters of a reason. */
const REASON_MAX_LENGTH = 1000;

/**
 * The required Reason / Põhjus of a command that needs one (spec provenance-and-activity-log PV51): multi-line text, at
 * most 1000 characters, placed after the form's sections; it is kept in the activity log.
 */
function ReasonField({
  id,
  value,
  onChange,
  errors,
  onSuggestion,
  commandLabel,
}: {
  id: string;
  value: string;
  onChange: (value: string) => void;
  errors: readonly TypedError[];
  onSuggestion: (suggestion: SuggestedCommand) => void;
  commandLabel: ((command: string) => string) | undefined;
}) {
  const { t } = useI18n();
  return (
    <FormSection columns={1}>
      <div className="form-item">
        <FieldShell
          id={id}
          label={t('form.reason')}
          required
          help={t('form.reasonHint')}
          errors={errors.length > 0 ? errors : undefined}
          onSuggestion={onSuggestion}
          commandLabel={commandLabel}
        >
          {(aria) => (
            <textarea {...aria} {...NO_AUTOFILL} className="input" rows={3} maxLength={REASON_MAX_LENGTH} value={value} onChange={(e) => onChange(e.target.value)} />
          )}
        </FieldShell>
      </div>
    </FormSection>
  );
}

/** Focusable inputs a person types into, in form order. */
const EDITABLE = 'input:not([readonly]):not([disabled]):not([type="hidden"]), textarea:not([readonly]):not([disabled]), select:not([disabled])';
const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;
const decimalsOf = (v: string) => (v.includes('.') ? v.length - v.indexOf('.') - 1 : 0);

/** New ids for a command's `id` fields (its command id). */
function idsFor(command: CommandMeta): Record<string, string> {
  return Object.fromEntries(command.fields.filter((f) => f.type === 'id').map((f) => [f.name, newId()]));
}

/** The id of the draft a form was opened from: its prefilled `draftId` (an id, or a reference `{ id, label }`), else undefined. */
function draftIdOf(given: FormValues | undefined): string | undefined {
  const value = given?.[DRAFT_ID];
  const id = value && typeof value === 'object' ? (value as { id?: unknown }).id : value;
  return typeof id === 'string' && id !== '' ? id : undefined;
}

/**
 * The form's values as `target`'s, the command a view saves its drafts with (spec sales-invoice-drafts, Web): each of its
 * fields takes the value of the same name; of a line, the cells `target`'s lines have and the lists a record's line
 * carries (a line's dimensions), not the cells only `form`'s lines have (a sales line's person text).
 */
function valuesFor(target: CommandMeta, form: CommandMeta, values: FormValues): FormValues {
  const out: FormValues = {};
  for (const field of target.fields) {
    if (!(field.name in values)) continue;
    const value = values[field.name];
    if (field.type !== 'lines' || !Array.isArray(value)) {
      out[field.name] = value;
      continue;
    }
    const own = new Set((field.fields ?? []).map((f) => f.name));
    const formOnly = new Set((form.fields.find((f) => f.name === field.name)?.fields ?? []).map((f) => f.name).filter((name) => !own.has(name)));
    out[field.name] = (value as FormValues[]).map((line) => Object.fromEntries(Object.entries(line).filter(([key]) => !formOnly.has(key))));
  }
  return out;
}

/** The top-level fields a view's `$today` default fills when the form opens: those the caller did not give (`withViewDefaults`). */
function todayDefaultsOf(command: CommandMeta, view: ViewDefinition | undefined, given: FormValues | undefined): ReadonlySet<string> {
  return new Set(
    Object.entries(view?.defaults ?? {})
      .filter(([name, value]) => value === '$today' && !(given && name in given) && command.fields.some((f) => f.name === name && f.type !== 'lines'))
      .map(([name]) => name),
  );
}

/** Form values compared for "dirty": UI-only row keys left out. */
const snapshot = (values: FormValues) => JSON.stringify(values, (key, value: unknown) => (key === ROW_KEY ? undefined : value));

/**
 * A designed form view's starting values (#238, F18–F20): `$today` is the form's today (the company's zone
 * when known); anything else is a literal. Values given by the caller (a record action's prefill) win.
 */
function withViewDefaults(command: CommandMeta, view: ViewDefinition | undefined, values: FormValues, given: FormValues | undefined, today: string): FormValues {
  let next = values;
  // A journal has at least a debit and a credit line: a Debit/Credit grid opened without lines starts with two blank
  // ones (spec recurring-journal-ui RJ42, RJ80). A blank line is never sent (form-usability decision 9).
  for (const field of command.fields) {
    if (field.type !== 'lines' || (given && field.name in given) || !debitCreditChild(field, view)) continue;
    const rows = Array.isArray(next[field.name]) ? (next[field.name] as FormValues[]) : [];
    if (rows.length < 2) next = { ...next, [field.name]: [...rows, ...Array.from({ length: 2 - rows.length }, () => emptyLine(field))] };
  }
  const defaults = Object.entries(view?.defaults ?? {}).filter(([name]) => !(given && name in given) && command.fields.some((f) => f.name === name && f.type !== 'lines'));
  if (defaults.length === 0) return next;
  return { ...next, ...Object.fromEntries(defaults.map(([name, value]) => [name, value === '$today' ? today : value])) };
}

/**
 * Every empty required field as a "Required." error (F30): top-level fields and every cell of every line; a
 * required lines field without lines is marked on the field. Ids are filled by the client. A line cell that still holds
 * the record's value (`cellFilled`) is not marked.
 */
function missingRequired(command: CommandMeta, values: FormValues, message: string, prefilled?: PrefilledRows): TypedError[] {
  const missing = (field: string): TypedError => ({ code: 'client.required', message, field, rule: 'required' });
  return command.fields.flatMap((field) => {
    if (field.type === 'id') return [];
    const value = values[field.name];
    if (field.type === 'lines') {
      const rows = Array.isArray(value) ? (value as FormValues[]) : [];
      if (field.required && rows.length === 0) return [missing(field.name)];
      // A blank line is not sent and not marked; when every line is blank, the first is the one to fill.
      const anyFilled = rows.some((line) => !isBlankLine(field, line));
      return rows.flatMap((line, i) =>
        (anyFilled ? !isBlankLine(field, line) : i === 0)
          ? (field.fields ?? [])
              .filter((child) => cellRequired(child, line) && child.type !== 'id' && !cellFilled(prefilled, field.name, line, child))
              .map((child) => missing(`${field.name}[${i}].${child.name}`))
          : [],
      );
    }
    return fieldRequired(field, values) && !fieldFilled(field, value) ? [missing(field.name)] : [];
  });
}

/** The server's errors plus the required marks on fields it said nothing about (merged, not replaced). */
function withMissing(server: readonly TypedError[], missing: readonly TypedError[]): TypedError[] {
  const said = new Set(server.map((e) => (e.field ? normalizeFieldPath(e.field) : '')));
  return [...server, ...missing.filter((e) => !said.has(e.field ?? ''))];
}

/** A line with nothing in it yet (a typed Debit or Credit counts, even while the line has no amount). */
const isBlankLine = (field: FieldMeta, line: FormValues) =>
  (field.fields ?? []).every((child) => child.type === 'id' || !filled(line[child.name])) && !filled(line[DEBIT_KEY]) && !filled(line[CREDIT_KEY]);

/** The values without blank lines: what simulate and Post send (Business Central ignores a blank line). */
function withoutBlankLines(command: CommandMeta, values: FormValues): FormValues {
  const out = { ...values };
  for (const field of command.fields) {
    if (field.type === 'lines' && Array.isArray(values[field.name])) out[field.name] = (values[field.name] as FormValues[]).filter((line) => !isBlankLine(field, line));
  }
  return out;
}

/**
 * The server's errors on the lines it got, renumbered to the form's lines: blank lines were not sent, so
 * the server's `lines[1]` is the form's second non-blank line.
 */
function toFormLines(command: CommandMeta, values: FormValues, errors: readonly TypedError[]): TypedError[] {
  const sentIndex = new Map<string, number[]>();
  for (const field of command.fields) {
    if (field.type !== 'lines' || !Array.isArray(values[field.name])) continue;
    sentIndex.set(field.name, (values[field.name] as FormValues[]).flatMap((line, i) => (isBlankLine(field, line) ? [] : [i])));
  }
  return errors.map((error) => {
    if (!error.field) return error;
    const path = normalizeFieldPath(error.field);
    const m = /^([^.[]+)\[(\d+)\](.*)$/.exec(path);
    const formIndex = m ? sentIndex.get(m[1]!)?.[Number(m[2])] : undefined;
    return m && formIndex !== undefined ? { ...error, field: `${m[1]}[${formIndex}]${m[3]}` } : error;
  });
}

/** A path of an input problem after line `removed` of `lines` is removed: gone, moved up one, or unchanged. */
function shiftLinePath(path: string, lines: string, removed: number): string[] {
  const m = /^([^.[]+)\[(\d+)\](.*)$/.exec(path);
  if (!m || m[1] !== lines) return [path];
  const index = Number(m[2]);
  if (index === removed) return [];
  return [index > removed ? `${lines}[${index - 1}]${m[3]}` : path];
}

/**
 * Whether a line cell must be filled: required and not nullable. A required, nullable member (a budget line's optional
 * resource, #352) must be sent but may be null: left blank it is sent as null, so it neither blocks the simulation nor
 * is marked "Required.". Given its line, also a cell required unless a sibling has a value (`requiredUnless`, #468).
 */
const cellRequired = (child: FieldMeta, line?: FormValues) => (child.required && !child.nullable) || (line !== undefined && requiredForLackOf(child, line));

/** Whether a top-level field must be filled: required, or required unless another field has a value (#468). */
const fieldRequired = (field: FieldMeta, values: FormValues) => field.required || requiredForLackOf(field, values);

/**
 * True for a member the contract takes absent but that must be filled while none of the members its rule names has a
 * value in the same record (`requiredUnless`, from `[RequiredUnless]`): a purchase line's account unless the line names a
 * receipt, a return or a charge (#468).
 */
const requiredForLackOf = (field: FieldMeta, record: FormValues) => field.requiredUnless !== undefined && !field.requiredUnless.some((name) => filled(record[name]));

/** True when a value counts as filled: not empty text, null or undefined. */
const filled = (value: unknown) => value !== '' && value !== null && value !== undefined;

/** True when a field's value counts as filled; a multi-picker with nothing picked does not (#474). */
const fieldFilled = (field: FieldMeta, value: unknown) => filled(value) && !(field.multiple && field.type === 'reference' && Array.isArray(value) && value.length === 0);

/** The rows of the lists a form prefilled from a record opened with, by list and row key (`givenRows`). */
type PrefilledRows = ReturnType<typeof givenRows>;

/** A lazy ref's "not computed yet" (undefined is a value such a ref may hold). */
const UNSET = Symbol('unset');

/**
 * A ref whose start value is computed once, on the first render: `useRef(start())` would compute it on every render and
 * throw it away. Its value is changed as any ref's (`ref.current = ...`).
 */
function useLazyRef<T>(start: () => T): RefObject<T> {
  const ref = useRef<T | typeof UNSET>(UNSET);
  if (ref.current === UNSET) ref.current = start();
  return ref as RefObject<T>;
}

/**
 * Whether a line's cell counts as filled: it holds a value (`fieldFilled`), or (a form prefilled from a record,
 * `prefilledFromRecord`) it still holds the record's value, also empty text (#360 item 3): a project's budget line stored
 * with an empty description is the record's, not a half-typed line, so it neither holds back the simulation nor is
 * marked "Required."; the server judges it.
 */
function cellFilled(prefilled: PrefilledRows | undefined, lines: string, line: FormValues, cell: FieldMeta): boolean {
  if (fieldFilled(cell, line[cell.name])) return true;
  const row = prefilled?.get(lines)?.get(line[ROW_KEY]);
  return row !== undefined && cell.name in row && row[cell.name] === line[cell.name];
}

/**
 * Whether every required field has a value: top-level fields and every field of every line of a
 * lines field; a required lines field needs at least one line. Ids are filled by the client. A line cell that still
 * holds the record's value counts (`cellFilled`).
 */
function requiredFilled(command: CommandMeta, values: FormValues, prefilled?: PrefilledRows): boolean {
  return command.fields.every((field) => {
    if (field.type === 'id') return true;
    const value = values[field.name];
    if (field.type === 'lines') {
      const lines = (Array.isArray(value) ? (value as FormValues[]) : []).filter((line) => !isBlankLine(field, line));
      if (field.required && lines.length === 0) return false;
      return lines.every((line) => (field.fields ?? []).every((child) => !cellRequired(child, line) || child.type === 'id' || cellFilled(prefilled, field.name, line, child)));
    }
    return !fieldRequired(field, values) || fieldFilled(field, value);
  });
}

/** The name of the field holding the currency of the command's money fields (top level or in lines), if any. */
function currencyFieldOf(command: CommandMeta): string | undefined {
  const money = command.fields.flatMap((f) => (f.type === 'lines' ? (f.fields ?? []) : [f])).filter((f) => f.type === 'money' && f.currencyField);
  return money.map((f) => f.currencyField).find((name) => command.fields.some((f) => f.name === name));
}

/**
 * The currency field of the money the command must be sent with: a required money field, or a required money field of
 * required lines. A command that creates or posts something states its amounts; a command that changes a record
 * leaves out what it does not change (spec ui-hints open question 3), so it has none.
 */
function requiredCurrencyFieldOf(command: CommandMeta): string | undefined {
  const money = command.fields
    .filter((f) => f.required)
    .flatMap((f) => (f.type === 'lines' ? (f.fields ?? []).filter((c) => c.required) : [f]))
    .filter((f) => f.type === 'money' && f.currencyField);
  return money.map((f) => f.currencyField).find((name) => command.fields.some((f) => f.name === name));
}

/**
 * Starts the currency field of the command's money fields with the company's base currency, so the
 * person sees (and sends) the currency the amounts are in. Values given by the caller win. Only on a command that
 * creates something (its amounts are required): a change command (crm.update-opportunity, sales.update-quote) keeps
 * the currency it does not change, so nothing is filled in there (spec ui-hints open question 3).
 */
function withCurrencyDefault(command: CommandMeta, values: FormValues, currency: string | undefined, given: FormValues | undefined): FormValues {
  const name = requiredCurrencyFieldOf(command);
  if (!name || !currency || (given && name in given) || (values[name] !== '' && values[name] !== undefined)) return values;
  return { ...values, [name]: currency };
}

/**
 * Total debit, total credit and the difference under a Debit / Credit lines grid (spec general-journal-ui GJU34): exact
 * decimals padded to two places in the UI language, each a status element named by its label. Display only; the server
 * checks the balance.
 */
function DebitCreditTotals({ totals, idPrefix }: { totals: { debit: string; credit: string; difference: string }; idPrefix: string }) {
  const { t, locale } = useI18n();
  const shown = [
    { key: 'debit', label: t('form.totalDebit'), value: totals.debit },
    { key: 'credit', label: t('form.totalCredit'), value: totals.credit },
    { key: 'difference', label: t('form.difference'), value: totals.difference },
  ];
  return (
    <div className="lines-totals">
      {shown.map(({ key, label, value }) => (
        <div key={key} className={key === 'difference' ? 'lines-total lines-total-difference' : 'lines-total'}>
          <span id={`${idPrefix}-${key}`} className="lines-total-label">
            {label}
          </span>
          <output role="status" aria-labelledby={`${idPrefix}-${key}`} className="lines-total-value numeric">
            {formatDecimal(value, locale, Math.max(2, decimalsOf(value)))}
          </output>
        </div>
      ))}
    </div>
  );
}

/** Amounts of the designed view's totals, read from the simulate result's events; nothing is computed here. */
function PreviewTotals({ totals, result, currency }: { totals: readonly ViewTotal[]; result: CommandResult; currency: string | undefined }) {
  const { t, text, locale } = useI18n();
  const shown = totals
    .map((total) => {
      const raw = result.events.find((e) => e.type === total.event)?.data[total.field];
      const value = typeof raw === 'number' ? String(raw) : typeof raw === 'string' ? raw : '';
      return { total, value };
    })
    .filter((x) => isCanonicalDecimal(x.value));
  if (shown.length === 0) return null;
  const decimals = (v: string) => (v.includes('.') ? v.length - v.indexOf('.') - 1 : 0);
  return (
    <section className="preview-totals-section" aria-label={t('preview.totals')}>
      <h3 className="preview-subtitle">{t('preview.totals')}</h3>
      <dl className="preview-totals">
      {shown.map(({ total, value }) => (
        <div key={`${total.event}.${total.field}`} className="preview-total">
          <dt>{currency ? `${text(total.label)} (${currency})` : text(total.label)}</dt>
          <dd className="numeric">{formatDecimal(value, locale, Math.max(2, decimals(value)))}</dd>
        </div>
      ))}
      </dl>
    </section>
  );
}

/** One of a form view's preview lists (`previewLists`): the rows of an event's list member, as the simulation returned them. */
function PreviewList({ list, result }: { list: ViewPreviewList; result: CommandResult }) {
  const { text } = useI18n();
  const raw = result.events.find((e) => e.type === list.event)?.data[list.field];
  const rows = Array.isArray(raw) ? raw.filter((r): r is Record<string, unknown> => typeof r === 'object' && r !== null && !Array.isArray(r)) : [];
  if (rows.length === 0) return null;
  const label = text(list.label);
  const cell = (value: unknown) => (typeof value === 'string' || typeof value === 'number' ? String(value) : typeof value === 'boolean' ? String(value) : '—');
  return (
    <section className="preview-list">
      <h3 className="preview-subtitle">{label}</h3>
      <ScrollBox label={label}>
        <table className="grid">
          <thead>
            <tr>
              {list.columns.map((c) => (
                <th key={c.field} scope="col">
                  {text(c.label)}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((row, i) => (
              <tr key={i}>
                {list.columns.map((c) => (
                  <td key={c.field}>{cell(row[c.field])}</td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      </ScrollBox>
    </section>
  );
}

/** A value's identity for change detection: a picked option by its id, anything else as itself. */
/** The labels of the fields the warnings name, by path (decision 14): what the landing shows them with. */
function warningFieldLabels(fields: readonly FieldMeta[], warnings: readonly TypedError[]): Record<string, LocalizedText> {
  const labels: Record<string, LocalizedText> = {};
  for (const warning of warnings) {
    const label = warningFieldLabel(fields, warning.field);
    if (warning.field && label) labels[warning.field] = label;
  }
  return labels;
}

function identity(value: unknown): unknown {
  return value && typeof value === 'object' && 'id' in value ? (value as { id: unknown }).id : value;
}

function CommittedResult({
  result,
  notes = [],
  onNew,
  records,
  onOpenRecord,
  warningLabel,
  commandLabel,
}: {
  result: CommandResult;
  /** What the result adds (`CommitNote`, reviews 2 and 3 of #871). */
  notes?: readonly CommitNote[];
  onNew: () => void;
  records: readonly RecordMeta[];
  onOpenRecord: ((entity: string, id: string) => void) | undefined;
  /** The label of the field a warning names (decision 14). */
  warningLabel: (warning: TypedError) => string | undefined;
  commandLabel: ((command: string) => string) | undefined;
}) {
  const { t, text } = useI18n();
  const eventLabels = useContext(EventLabelsContext);
  // The record the command created or changed: the first event on a stream of a record type.
  const opened = onOpenRecord
    ? result.events
        .map((event) => {
          const target = event.stream ? recordForStreams([event.stream], records) : null;
          const meta = target ? records.find((r) => r.entity === target.entity) : undefined;
          return target && meta ? { target, meta, event } : null;
        })
        .find((x) => x !== null)
    : undefined;
  const nameOf = (value: unknown) => (typeof value === 'string' || typeof value === 'number' ? String(value) : '');
  const openName = opened
    ? [text(opened.meta.label), nameOf(opened.event.data[opened.meta.numberField ?? '']) || nameOf(opened.event.data[opened.meta.titleField])]
        .filter(Boolean)
        .join(' ')
    : '';
  const newButton = useRef<HTMLButtonElement>(null);
  useEffect(() => newButton.current?.focus(), []);
  return (
    <section className="result" aria-live="polite">
      <p className="result-status">
        <Tag tone="success">{t('form.committed')}</Tag>
        {result.numbers.map((n) => (
          <strong key={`${n.series}-${n.number}`} className="result-number">
            {n.number}
          </strong>
        ))}
      </p>
      {/* An answer from what the server keeps (a retry of what was committed before): nothing new was done. */}
      {result.duplicate === true && <p className="muted">{t('result.duplicate')}</p>}
      {notes.includes('earlierMayWait') && <p className="notice notice-warning">{t('form.earlierMayWait')}</p>}
      {notes.includes('draftSaveWaits') && <p className="notice notice-warning">{t('form.draftSaveWaits')}</p>}
      {/* What the commit was accepted despite, every step's in order (spec command-warnings CW79-CW81). */}
      <WarningList warnings={result.warnings} label={warningLabel} {...(commandLabel ? { commandLabel } : {})} />
      {result.events.some((e) => e.type !== 'record.saved') && (
        <p className="muted">
          {t('result.events')}:{' '}
          {result.events
            .filter((e) => e.type !== 'record.saved')
            // By the event's label in the UI language (explain-palette-et E21), else its contract name.
            .map((e) => {
              const label = eventLabels.find((m) => m.name === e.type)?.label;
              return label ? text(label) : e.type;
            })
            .join(', ')}
        </p>
      )}
      {result.journalLines.length > 0 && <JournalLinesTable caption={t('preview.journalLines')} lines={result.journalLines} />}
      <div className="form-actions">
        {opened && onOpenRecord && (
          <a
            className="button button-primary"
            href={`/records/${encodeURIComponent(opened.target.entity)}/${encodeURIComponent(opened.target.id)}`}
            onClick={(e) => {
              e.preventDefault();
              onOpenRecord(opened.target.entity, opened.target.id);
            }}
          >
            {t('result.open', { name: openName })}
          </a>
        )}
        <button ref={newButton} type="button" className="button" onClick={onNew}>
          {t('form.newEntry')}
        </button>
      </div>
    </section>
  );
}

/** True when the form has a date field, at the top or in its lines (where "today" matters, spec company-time-zone W5). */
function hasDateField(fields: readonly FieldMeta[]): boolean {
  return fields.some((f) => f.type === 'date' || (f.fields !== undefined && hasDateField(f.fields)));
}

/**
 * The "Source documents" section of a form that takes files (spec file-upload FU35-FU40): "Add files" and the drop zone,
 * each file's progress, the stored files with "Remove …" (no call: the bytes stay unlinked), failed or refused files
 * with "Remove …" (FU43), and after a committed posting whose files could not be linked, the alert with "Try again"
 * and "Open {number}" (FU39, FU44).
 */
function SourceDocuments({
  uploads,
  unlinked,
  busy,
  onTryAgain,
  onOpenPosted,
}: {
  uploads: ReturnType<typeof useFileUploads>;
  unlinked: Unlinked | null;
  busy: boolean;
  onTryAgain: () => void;
  onOpenPosted: () => void;
}) {
  const { t } = useI18n();
  const titleId = useId();
  return (
    <section className="form-section source-documents" aria-labelledby={titleId}>
      <h2 id={titleId} className="section-title">
        {t('upload.formSection')}
      </h2>
      {unlinked?.failures.map(({ item, waiting }) =>
        waiting === undefined ? null : (
          <ApprovalNotice key={item.key} approvalId={waiting || undefined} message={t('upload.formAttachWaiting', { number: unlinked.number, name: item.content.fileName })} />
        ),
      )}
      {unlinked && (
        <div {...(unlinked.failures.some((f) => f.waiting === undefined) ? { className: 'notice notice-danger', role: 'alert' } : {})}>
          {unlinked.failures.map(({ item, reason, waiting }) =>
            waiting === undefined ? <p key={item.key}>{t('upload.formAttachFailed', { number: unlinked.number, name: item.content.fileName, reason })}</p> : null,
          )}
          <div className="button-row">
            <button type="button" className="button" disabled={busy} onClick={onTryAgain}>
              {t('upload.tryAgain')}
            </button>
            <button type="button" className="button" disabled={busy} onClick={onOpenPosted}>
              {t('upload.openPosted', { number: unlinked.number })}
            </button>
          </div>
        </div>
      )}
      {!unlinked && <FileDropZone onFiles={uploads.add} />}
      <UploadList items={uploads.items} onRetry={uploads.retry} onRemove={unlinked ? undefined : uploads.remove} />
      {uploads.stored.length > 0 && (
        <ul className="source-documents-list">
          {uploads.stored.map((item) => (
            <li key={item.key}>
              <span>{item.content.fileName}</span>
              {!unlinked && (
                <>
                  {' '}
                  <button
                    type="button"
                    className="button-link"
                    aria-label={t('upload.remove', { name: item.content.fileName })}
                    onClick={() => uploads.remove(item.key)}
                  >
                    {t('upload.confirmRemove')}
                  </button>
                </>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
