import * as Dialog from '@radix-ui/react-dialog';
import { createContext, useCallback, useContext, useEffect, useRef, useState, type RefObject } from 'react';
import { useBlocker, useNavigate } from 'react-router';
import type { CommitLanding } from './landing';
import { useI18n } from '../i18n';
import { FormRenderer } from '../views/FormRenderer';
import type { FormRendererProps } from '../views/rendererTypes';

/** Asks the page's question and runs `go` when the person chooses Leave. */
type AskFirst = (go: () => void) => void;

/**
 * Where the page with unsaved work says so to the app frame (#1009): a company switch is no navigation, so no blocker sees it,
 * and it takes the page down. The frame gives the place (`useAskFirst`); a guard with unsaved work fills it.
 */
export const AskFirstContext = createContext<RefObject<AskFirst | null> | null>(null);

/** For the app frame: the place for `AskFirstContext`, and a function that runs `go` at once, or after the page's question. */
export function useAskFirst(): [RefObject<AskFirst | null>, AskFirst] {
  const place = useRef<AskFirst | null>(null);
  const askFirst = useCallback<AskFirst>((go) => (place.current ? place.current(go) : go()), []);
  return [place, askFirst];
}

/**
 * Asks before an unposted form is thrown away (#237, spec form-usability F12–F17): a link, Back or a Next
 * step button, or another company (#1009), shows an in-app "Leave without posting?" with Stay focused; reload or closing the tab cancels
 * `beforeunload`, so the browser asks (the only browser prompt). Never `window.confirm`. Needs a data
 * router (`createBrowserRouter`), for `useBlocker`.
 */
export function LeaveGuard({ dirty, ...question }: { dirty: boolean } & LeaveQuestion) {
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && currentLocation.pathname !== nextLocation.pathname);
  const blocked = blocker.state === 'blocked';

  useEffect(() => {
    if (!dirty) return;
    const onBeforeUnload = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      // Older browsers ask only when returnValue is set.
      event.returnValue = '';
    };
    window.addEventListener('beforeunload', onBeforeUnload);
    return () => window.removeEventListener('beforeunload', onBeforeUnload);
  }, [dirty]);

  // A form that became clean while the question was open (it was posted) lets the navigation go.
  useEffect(() => {
    if (blocked && !dirty) blocker.proceed?.();
  }, [blocked, dirty, blocker]);

  // Another company waits for the answer. When the work is saved meanwhile the question goes, and the page stays with what the
  // save says: unlike a link, the switch would take that away, or open the new record in a company that does not have it.
  const [waiting, setWaiting] = useState<{ go: () => void } | null>(null);
  const place = useContext(AskFirstContext);
  // One question at a time: the last choice is the one that Leave carries out.
  const dropLink = useRef<() => void>(() => undefined);
  useEffect(() => {
    dropLink.current = () => blocked && blocker.reset?.();
  }, [blocked, blocker]);
  useEffect(() => {
    if (!dirty || !place) return;
    const ask: AskFirst = (go) => {
      dropLink.current();
      setWaiting({ go });
    };
    place.current = ask;
    return () => {
      if (place.current === ask) place.current = null;
      setWaiting(null);
    };
  }, [dirty, place]);

  return (
    <LeaveDialog
      open={blocked || waiting !== null}
      onStay={() => {
        setWaiting(null);
        if (blocked) blocker.reset?.();
      }}
      onLeave={() => {
        setWaiting(null);
        if (blocked) blocker.proceed?.();
        else waiting?.go();
      }}
      leavesPage
      {...question}
    />
  );
}

/** What the question says, for a page that does not post a form, and where its fields are. */
interface LeaveQuestion {
  title?: string;
  message?: string;
  /** Selects what holds the fields that Stay goes back to. */
  area?: string;
}

interface LeaveDialogProps extends LeaveQuestion {
  open: boolean;
  onStay: () => void;
  onLeave: () => void;
  /** Leave goes to another page: the cursor does not go back to a field of this one. */
  leavesPage?: boolean;
}

/** The question itself, also for a choice on the page that would throw the work away (#988). */
export function LeaveDialog({ open, onStay, onLeave, title, message, area = 'form', leavesPage = false }: LeaveDialogProps) {
  const { t } = useI18n();
  const stay = useRef<HTMLButtonElement>(null);
  /** The field the person was editing: Stay puts the cursor back there (not on the link that was clicked). */
  const editing = useRef<HTMLElement | null>(null);
  /** The person left the page: the field goes with it, so the cursor goes to the page that comes. */
  const left = useRef(false);

  useEffect(() => {
    const note = (target: EventTarget | null) => {
      if (target instanceof HTMLElement && target.closest(area)) editing.current = target;
    };
    const onFocusIn = (event: FocusEvent) => note(event.target);
    // A form puts the cursor in its first field before this listens.
    note(document.activeElement);
    document.addEventListener('focusin', onFocusIn);
    return () => document.removeEventListener('focusin', onFocusIn);
  }, [area]);

  return (
    <Dialog.Root open={open} onOpenChange={(next) => !next && onStay()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content
          className="dialog dialog-sm"
          role="alertdialog"
          onOpenAutoFocus={(event) => {
            event.preventDefault();
            left.current = false;
            stay.current?.focus();
          }}
          onCloseAutoFocus={(event) => {
            event.preventDefault();
            const field = editing.current;
            if (!left.current && field?.isConnected) field.focus();
            // Not when the next page has put the cursor somewhere itself.
            else if (document.activeElement === null || document.activeElement === document.body) document.getElementById('main')?.focus();
          }}
        >
          <Dialog.Title className="dialog-title">{title ?? t('leave.title')}</Dialog.Title>
          <Dialog.Description className="dialog-text">{message ?? t('leave.message')}</Dialog.Description>
          <div className="dialog-actions">
            <button ref={stay} type="button" className="button button-primary" onClick={onStay}>
              {t('leave.stay')}
            </button>
            <button type="button" className="button" onClick={() => {
                left.current = leavesPage;
                onLeave();
              }}
            >
              {t('leave.leave')}
            </button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** A command form whose page asks before its unposted values are lost. */
export function GuardedFormRenderer(props: FormRendererProps) {
  const [dirty, setDirty] = useState(false);
  const onDirtyChange = useCallback((value: boolean) => setDirty(value), []);
  // A commit lands on its record (spec ui-polish U50-U52) with a short notice, once the form is clean: the leave
  // guard (a child, so its blocker is updated first) never asks about a posted form.
  const [landing, setLanding] = useState<CommitLanding | null>(null);
  const navigate = useNavigate();
  useEffect(() => {
    // The posted form is not a page to come back to: the record replaces it in the history.
    if (landing && !dirty)
      void navigate(landing.path, {
        replace: true,
        state: { notice: landing.notice, ...(landing.warnings ? { warnings: landing.warnings, fieldLabels: landing.fieldLabels ?? {} } : {}) },
      });
  }, [landing, dirty, navigate]);
  return (
    <>
      <FormRenderer {...props} onDirtyChange={onDirtyChange} onLanding={setLanding} />
      <LeaveGuard dirty={dirty} />
    </>
  );
}
