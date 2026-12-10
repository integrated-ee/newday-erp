import * as Dialog from '@radix-ui/react-dialog';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useBlocker, useNavigate } from 'react-router';
import type { CommitLanding } from './landing';
import { useI18n } from '../i18n';
import { FormRenderer } from '../views/FormRenderer';
import type { FormRendererProps } from '../views/rendererTypes';

/**
 * Asks before an unposted form is thrown away (#237, spec form-usability F12–F17): a link, Back or a Next
 * step button shows an in-app "Leave without posting?" with Stay focused; reload or closing the tab cancels
 * `beforeunload`, so the browser asks (the only browser prompt). Never `window.confirm`. Needs a data
 * router (`createBrowserRouter`), for `useBlocker`.
 */
export function LeaveGuard({ dirty }: { dirty: boolean }) {
  const { t } = useI18n();
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && currentLocation.pathname !== nextLocation.pathname);
  const blocked = blocker.state === 'blocked';
  const stay = useRef<HTMLButtonElement>(null);
  /** The field the person was editing: Stay puts the cursor back there (not on the link that was clicked). */
  const editing = useRef<HTMLElement | null>(null);

  useEffect(() => {
    const onFocusIn = (event: FocusEvent) => {
      if (event.target instanceof HTMLElement && event.target.closest('form')) editing.current = event.target;
    };
    document.addEventListener('focusin', onFocusIn);
    return () => document.removeEventListener('focusin', onFocusIn);
  }, []);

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

  return (
    <Dialog.Root open={blocked} onOpenChange={(open) => !open && blocker.reset?.()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content
          className="dialog dialog-sm"
          role="alertdialog"
          onOpenAutoFocus={(event) => {
            event.preventDefault();
            stay.current?.focus();
          }}
          onCloseAutoFocus={(event) => {
            event.preventDefault();
            const field = editing.current;
            if (field?.isConnected) field.focus();
          }}
        >
          <Dialog.Title className="dialog-title">{t('leave.title')}</Dialog.Title>
          <Dialog.Description className="dialog-text">{t('leave.message')}</Dialog.Description>
          <div className="dialog-actions">
            <button ref={stay} type="button" className="button button-primary" onClick={() => blocker.reset?.()}>
              {t('leave.stay')}
            </button>
            <button type="button" className="button" onClick={() => blocker.proceed?.()}>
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
