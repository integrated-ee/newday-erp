import { useEffect } from 'react';
import { documentTitle } from './documentTitle';

/** Sets the browser tab title of the page (spec ui-polish U53): the parts, then the product name. */
export function useDocumentTitle(...parts: (string | null | undefined)[]): void {
  const title = documentTitle(...parts);
  useEffect(() => {
    document.title = title;
  }, [title]);
}
