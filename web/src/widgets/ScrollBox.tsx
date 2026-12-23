import { useCallback, useLayoutEffect, useRef, useState, type ReactNode } from 'react';

/** What can take the focus by itself; such a control inside the box is enough to scroll the box with the keyboard. */
const CONTROLS = 'a[href], button, input:not([type=hidden]), select, textarea, summary, [tabindex]';

type Name = { label?: string; labelledBy?: string };

const hasControl = (box: HTMLElement) => [...box.querySelectorAll<HTMLElement>(CONTROLS)].some((e) => e.tabIndex >= 0 && !e.matches(':disabled'));

/** Whether the box itself scrolls now, in either direction. */
function scrolls(box: HTMLElement): boolean {
  const { overflowX, overflowY } = getComputedStyle(box);
  return (/auto|scroll/.test(overflowX) && box.scrollWidth > box.clientWidth) || (/auto|scroll/.test(overflowY) && box.scrollHeight > box.clientHeight);
}

/** The name of the table in the box: its own label, else its caption. */
function tableName(box: HTMLElement): Name {
  const table = box.querySelector('table');
  const labelledBy = table?.getAttribute('aria-labelledby');
  if (labelledBy) return { labelledBy };
  const label = table?.getAttribute('aria-label') ?? table?.caption?.textContent?.trim();
  return label ? { label } : {};
}

/**
 * The box around a wide or long table, which scrolls instead of the page (`.grid-scroll` with a frame, `.table-scroll`
 * without one). Safari's keyboard cannot reach a box that scrolls by itself (#955): while it scrolls and has no control
 * inside, it is a Tab stop, a region with a name. A box that does not scroll, or has a control, is none, so it adds no
 * stop. The name is the table's own; `label` is for a table without one. While the person is on the box it stays a stop,
 * whatever changes: taking it away would throw the focus to the page's start.
 */
export function ScrollBox({ className = 'grid-scroll', label, children }: { className?: string; label?: string; children: ReactNode }) {
  const box = useRef<HTMLDivElement>(null);
  const [region, setRegion] = useState<Name | null>(null);

  const measure = useCallback(() => {
    const element = box.current;
    if (element === null) return;
    // The controls first: a table of links or inputs is then never measured.
    const next = !hasControl(element) && scrolls(element) ? (label !== undefined ? { label } : tableName(element)) : null;
    const focused = document.activeElement === element;
    setRegion((now) => (next === null && focused ? now : now?.label === next?.label && now?.labelledBy === next?.labelledBy && (now === null) === (next === null) ? now : next));
  }, [label]);

  // The content may have changed with any render; what changes without one (a component inside, the window) is observed.
  useLayoutEffect(measure);

  useLayoutEffect(() => {
    const element = box.current;
    if (element === null) return;
    const sizes = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => measure());
    const observeSizes = () => [element, ...element.children].forEach((e) => sizes?.observe(e));
    observeSizes();
    const content = new MutationObserver(() => {
      observeSizes();
      measure();
    });
    content.observe(element, { subtree: true, childList: true, attributes: true, attributeFilter: ['disabled', 'tabindex', 'href'] });
    return () => {
      sizes?.disconnect();
      content.disconnect();
    };
  }, [measure]);

  return (
    <div ref={box} className={className} onBlur={(event) => event.target === event.currentTarget && measure()} {...(region !== null ? { role: 'region', tabIndex: 0, 'aria-label': region.label, 'aria-labelledby': region.labelledBy } : {})}>
      {children}
    </div>
  );
}
