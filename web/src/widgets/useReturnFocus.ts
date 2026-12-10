import { useRef } from 'react';

/**
 * Gives the focus back to where it was before a dialog opened (#240, spec form-usability F31, F32). Radix
 * returns it to a `Dialog.Trigger` only; the palette (Ctrl+K) and the explain panel have none, so the focus
 * fell to the page body. Pass the result as the dialog content's `onCloseAutoFocus`.
 *
 * The element is noted while rendering the opening, before the dialog's autofocus moves the focus. It gets
 * the focus back only when it is still on the page and nothing else has taken the focus meanwhile (an action
 * that opened another page focuses that page's first field).
 */
export function useReturnFocus(open: boolean): (event: Event) => void {
  const opener = useRef<HTMLElement | null>(null);
  const wasOpen = useRef(false);
  if (open && !wasOpen.current && typeof document !== 'undefined') {
    opener.current = document.activeElement instanceof HTMLElement && document.activeElement !== document.body ? document.activeElement : null;
  }
  wasOpen.current = open;
  return (event: Event) => {
    event.preventDefault();
    const target = opener.current;
    opener.current = null;
    const free = document.activeElement === null || document.activeElement === document.body;
    if (target?.isConnected && free) target.focus();
  };
}
