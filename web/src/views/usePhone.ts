import { useSyncExternalStore } from 'react';

/** A phone's width, as the last block of styles/app.css has it: a screen below 768 px, not a printed page. */
const PHONE = 'screen and (max-width: 767px)';

/** Null where the width cannot be asked for (tests). */
const phone = () => (typeof window.matchMedia === 'function' ? window.matchMedia(PHONE) : null);

function subscribe(changed: () => void) {
  const media = phone();
  media?.addEventListener('change', changed);
  return () => media?.removeEventListener('change', changed);
}

/** Whether the app has its phone layout now; it changes when the phone is turned or the window is resized. */
export const usePhone = (): boolean => useSyncExternalStore(subscribe, () => phone()?.matches ?? false);
