import { IconChevronDown } from '@tabler/icons-react';
import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useI18n } from '../i18n';
import { FieldShell } from './FieldShell';
import { foldTyped, nameWithCode } from './foldTyped';
import { NO_AUTOFILL } from './noAutofill';
import type { LookupOption, LookupWidgetProps } from './types';

const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

/**
 * The option a typed text stands for (#236, spec form-usability F6–F11): an option whose label or id equals
 * the text (any case); otherwise the only option whose label starts with it. Several options starting with
 * it is no match (open question 5: "ambiguous"). Accents and the kind of apostrophe do not matter, but an exact match
 * wins; the text a picked code shows, `name (code)`, stands for it too (#1014).
 */
export function matchTyped(text: string, options: readonly LookupOption[]): LookupOption | 'ambiguous' | null {
  const typed = text.trim();
  if (typed === '') return null;
  const exact = options.find((o) => same(o.label, typed) || same(o.id, typed) || same(nameWithCode(o.label, o.id), typed));
  if (exact) return exact;
  const folded = foldTyped(typed);
  const alike = options.filter((o) => foldTyped(o.label) === folded || foldTyped(nameWithCode(o.label, o.id)) === folded);
  if (alike.length > 0) return alike.length === 1 ? alike[0]! : 'ambiguous';
  const prefixed = options.filter((o) => foldTyped(o.label).startsWith(folded));
  if (prefixed.length === 1) return prefixed[0]!;
  return prefixed.length > 1 ? 'ambiguous' : null;
}

/** The least space between an open list and the window's edge, in pixels. */
const EDGE = 8;

/**
 * Puts an open list at the left edge of its field, or as far left of it as it needs to stay in the window (#218). It is
 * measured, because in a lines table the styles cannot place it: there the list stands outside the box that scrolls (#1072).
 * When the field is scrolled out of that box to the left, the list stays at the edge of the box.
 */
function placeList(field: HTMLElement | null, list: HTMLElement | null) {
  if (!field || !list) return;
  const at = field.getBoundingClientRect();
  const from = Math.max(at.left, field.closest('.table-scroll')?.getBoundingClientRect().left ?? 0);
  list.style.minWidth = `${at.width}px`;
  list.style.marginLeft = '0';
  const { left, width } = list.getBoundingClientRect();
  const most = document.documentElement.clientWidth - EDGE - width;
  list.style.marginLeft = `${Math.max(EDGE, Math.min(from, most)) - left}px`;
}

type Problem = { kind: 'none' | 'ambiguous'; text: string };
/** What leaving or Enter did with the typed text. */
type Resolution = 'picked' | 'unmatched' | 'pending' | 'nothing';

/**
 * Pick a record or value by typing (ARIA combobox with a listbox). A typed code or the beginning of a name is
 * taken on Tab, Enter or leaving the field, as in Business Central; text that matches nothing stays and is
 * marked, and the form refuses to post it.
 */
export function LookupWidget({ id, label, value, onChange, search, blocked, searchKey, required, readOnly, errors, onSuggestion, commandLabel, onCommit, onInputValidity, onResolving, help, labelHidden, placeholder }: LookupWidgetProps) {
  const { t } = useI18n();
  const [text, setTextState] = useState<string | null>(null); // null: show the value's label
  const [open, setOpen] = useState(false);
  const [options, setOptions] = useState<LookupOption[]>([]);
  const [active, setActive] = useState(-1);
  const [loading, setLoading] = useState(false);
  const [problem, setProblem] = useState<Problem | null>(null);
  const request = useRef(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  // Refs, not state: keyboard and blur handlers run before React re-renders.
  const typed = useRef<string | null>(null);
  const answered = useRef<{ query: string; options: LookupOption[] } | null>(null);
  const inFlight = useRef<{ query: string; promise: Promise<LookupOption[]> } | null>(null);
  const awaiting = useRef<string | null>(null);
  const valueRef = useRef(value);
  valueRef.current = value;
  const listId = `${id}-listbox`;
  const activeRef = useRef<HTMLLIElement>(null);

  // An open list goes along with its picker: after every render, since an answer of the simulation may move the columns, and
  // when the page or the box around the lines scrolls, or the window changes.
  useLayoutEffect(() => placeList(inputRef.current, listRef.current));
  useEffect(() => {
    if (!open) return;
    const place = () => placeList(inputRef.current, listRef.current);
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    return () => {
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
    };
  }, [open]);

  // A long list scrolls: the option the arrow keys are on stays in view (#1014).
  useEffect(() => {
    if (open && active >= 0) activeRef.current?.scrollIntoView?.({ block: 'nearest' });
  }, [open, active]);

  // The search's scope changed (another party): forget the previous searches and their options.
  const scope = useRef(searchKey);
  useEffect(() => {
    if (scope.current === searchKey) return;
    scope.current = searchKey;
    request.current++;
    answered.current = null;
    inFlight.current = null;
    awaiting.current = null;
    setOptions([]);
    setOpen(false);
    setLoading(false);
    setActive(-1);
  }, [searchKey]);

  const setText = (next: string | null) => {
    typed.current = next;
    setTextState(next);
  };

  const query = (q: string) => {
    // A blocked picker asks nothing (U38): it has no options until the field it depends on is filled in.
    const promise = blocked !== undefined ? Promise.resolve<LookupOption[]>([]) : search(q);
    inFlight.current = { query: q, promise };
    promise.then(
      (found) => {
        answered.current = { query: q, options: found };
      },
      () => {},
    );
    return promise;
  };

  const runSearch = (q: string) => {
    const ticket = ++request.current;
    setLoading(true);
    setOpen(true);
    query(q).then(
      (found) => {
        if (ticket !== request.current) return; // a newer search is running
        setOptions(found);
        setActive(-1); // typing does not highlight; ArrowDown moves to the first option
        setLoading(false);
      },
      () => {
        if (ticket !== request.current) return;
        setOptions([]);
        setActive(-1);
        setLoading(false);
      },
    );
  };

  const close = () => {
    request.current++;
    setOpen(false);
    setLoading(false);
    setActive(-1);
  };

  const clearProblem = () => {
    setProblem(null);
    onInputValidity?.(true);
  };

  const pick = (option: LookupOption) => {
    close();
    setText(null);
    awaiting.current = null;
    clearProblem();
    if (option.id !== valueRef.current?.id) onChange(option);
    onCommit?.();
  };

  /** Takes the typed text: the matching option, or a "No match" mark that keeps the text. */
  const decide = (q: string, found: readonly LookupOption[]): Resolution => {
    const match = matchTyped(q, found);
    if (match !== null && match !== 'ambiguous') {
      pick(match);
      return 'picked';
    }
    close();
    awaiting.current = null;
    setProblem({ kind: match === 'ambiguous' ? 'ambiguous' : 'none', text: q.trim() });
    onInputValidity?.(false);
    return 'unmatched';
  };

  const resolveTyped = (): Resolution => {
    const q = typed.current;
    if (q === null) return 'nothing';
    if (q.trim() === '') {
      close();
      setText(null);
      awaiting.current = null;
      clearProblem();
      if (valueRef.current !== null) {
        onChange(null);
        onCommit?.();
      }
      return 'picked';
    }
    if (answered.current?.query === q) return decide(q, answered.current.options);
    if (awaiting.current === q) return 'pending';
    // Typed faster than the search answered: take the match once it arrives, unless the text changed. Until
    // then the field is not valid (the form may not post the previous value), and the form can wait for it.
    awaiting.current = q;
    onInputValidity?.(false);
    const pending = inFlight.current?.query === q ? inFlight.current.promise : query(q);
    const settled = pending.then(
      (found) => {
        if (typed.current === q && awaiting.current === q) decide(q, found);
      },
      () => {
        if (typed.current === q && awaiting.current === q) decide(q, []);
      },
    );
    onResolving?.(settled);
    return 'pending';
  };

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (readOnly) return;
    switch (e.key) {
      case 'ArrowDown':
        e.preventDefault();
        if (!open) runSearch(text ?? '');
        else setActive((i) => Math.min(i + 1, options.length - 1));
        break;
      case 'ArrowUp':
        e.preventDefault();
        if (open) setActive((i) => Math.max(i - 1, 0));
        break;
      case 'Enter': {
        if (e.ctrlKey || e.metaKey) {
          resolveTyped(); // Ctrl+Enter posts the form: take what was typed first
          break;
        }
        e.preventDefault();
        const option = open && active >= 0 ? options[active] : undefined;
        if (option) {
          pick(option);
          break;
        }
        // Text that matches nothing keeps the cursor here; otherwise a lines grid moves on.
        if (resolveTyped() === 'unmatched') e.stopPropagation();
        else if (open) close();
        break;
      }
      case 'Escape':
        if (open || typed.current !== null) {
          e.preventDefault();
          e.stopPropagation();
          close();
          setText(null);
          awaiting.current = null;
          clearProblem();
        }
        break;
    }
  };

  const activeOption = open && active >= 0 ? options[active] : undefined;
  const localError = problem ? t(problem.kind === 'ambiguous' ? 'widget.ambiguous' : 'widget.noMatch', { text: problem.text }) : undefined;

  return (
    <FieldShell
      id={id}
      label={label}
      labelHidden={labelHidden}
      required={required}
      help={help}
      errors={errors}
      localError={localError}
      onSuggestion={onSuggestion}
      commandLabel={commandLabel}
    >
      {(aria) => (
        <div className="lookup">
          <input
            {...aria}
            ref={inputRef}
            className="input lookup-input"
            type="text"
            role="combobox"
            {...NO_AUTOFILL}
            aria-autocomplete="list"
            aria-expanded={open}
            aria-controls={listId}
            aria-activedescendant={activeOption ? `${listId}-${active}` : undefined}
            readOnly={readOnly}
            placeholder={placeholder}
            value={text ?? value?.label ?? ''}
            onChange={(e) => {
              const next = e.target.value;
              setText(next);
              awaiting.current = null;
              runSearch(next);
            }}
            onKeyDown={onKeyDown}
            onBlur={() => {
              // Tab or a click elsewhere takes the typed text like Enter (F6); the list closes either way.
              resolveTyped();
              close();
            }}
          />
          {!readOnly && (
            // A picker, not free text: the button lists every option. Pointer only; ArrowDown does the same from the keyboard.
            <button
              type="button"
              className="lookup-toggle"
              tabIndex={-1}
              aria-label={t('widget.showOptions')}
              aria-controls={listId}
              aria-expanded={open}
              onMouseDown={(e) => e.preventDefault()}
              onClick={() => {
                if (open) {
                  close();
                  return;
                }
                inputRef.current?.focus();
                runSearch('');
              }}
            >
              <IconChevronDown size={14} stroke={1.75} aria-hidden="true" />
            </button>
          )}
          {open && (
            <ul ref={listRef} id={listId} role="listbox" className="lookup-list" aria-label={label}>
              {blocked !== undefined && <li className="lookup-status">{blocked}</li>}
              {blocked === undefined && loading && options.length === 0 && <li className="lookup-status">{t('widget.searching')}</li>}
              {blocked === undefined && !loading && options.length === 0 && <li className="lookup-status">{t('widget.noOptions')}</li>}
              {options.map((option, index) => (
                <li
                  key={option.id}
                  ref={index === active ? activeRef : undefined}
                  id={`${listId}-${index}`}
                  role="option"
                  aria-selected={index === active}
                  className="lookup-option"
                  onMouseDown={(e) => e.preventDefault()}
                  onClick={() => pick(option)}
                >
                  <span className="lookup-option-label">{option.label}</span>
                  {option.detail && <span className="lookup-option-detail">{option.detail}</span>}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
    </FieldShell>
  );
}
