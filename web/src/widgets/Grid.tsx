import { cloneElement, isValidElement, useRef, useState, type KeyboardEvent, type MouseEvent, type ReactElement } from 'react';
import { formatDate } from '../format/date';
import { formatDecimal, isCanonicalDecimal, trimDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import type { Locale } from '../contracts/types';
import { ScrollBox } from './ScrollBox';
import { Tag } from './Tag';
import type { GridColumn, GridProps } from './types';

export function cellText(raw: unknown, column: GridColumn, locale: Locale): string {
  if (raw === null || raw === undefined || raw === '') return '';
  switch (column.kind) {
    case 'number': {
      // Quantities show the decimals they have: 3, not 3.000.
      const text = String(raw);
      return isCanonicalDecimal(text) ? formatDecimal(trimDecimal(text), locale) : text;
    }
    case 'money': {
      const text = String(raw);
      if (!isCanonicalDecimal(text)) return text;
      const decimals = text.includes('.') ? text.length - text.indexOf('.') - 1 : 0;
      // Pad to the scale, never round: the screen shows the exact amount.
      return formatDecimal(text, locale, Math.max(column.scale ?? 2, decimals));
    }
    case 'date':
      return /^\d{4}-\d{2}-\d{2}$/.test(String(raw)) ? formatDate(String(raw), locale) : String(raw);
    default:
      return String(raw);
  }
}

/** Column header text: money columns show the currency once, e.g. "Amount (EUR)". */
export function columnHeader(column: GridColumn): string {
  return column.kind === 'money' && column.currency ? `${column.label} (${column.currency})` : column.label;
}

/** True for a click the browser should open in a new tab or window: Ctrl, ⌘ or Shift held. */
const opensElsewhere = (e: MouseEvent) => e.ctrlKey || e.metaKey || e.shiftKey;

/**
 * A dense, read-only table with a sticky header. With `onRowActivate` or `rowHref` it is an ARIA grid whose rows are one
 * Tab stop (a roving tabindex kept in React state by row key: ↓ ↑ Home End move, Enter opens); with `rowHref` the first
 * cell is a real link, so Ctrl+click and the middle button open the record in a new tab (spec list-usability LU56, LU57,
 * LU66, LU67). Controls inside a row are not Tab stops of their own (open question 6).
 */
export function Grid({ caption, columns, rows, rowKey, onRowActivate, emptyText, rowHref, labelledBy, boxLabel, sort, onSort, rowData }: GridProps) {
  const { locale, t } = useI18n();
  const right = (column: GridColumn) => column.kind === 'number' || column.kind === 'money';
  const interactive = Boolean(onRowActivate || rowHref);
  const body = useRef<HTMLTableSectionElement>(null);
  // The row that is the Tab stop, by key: the first, later the last one focused; new or re-ordered rows keep it (LU66).
  const [activeKey, setActiveKey] = useState<string | null>(null);
  const keys = rows.map((row) => rowKey(row));
  const found = activeKey === null ? -1 : keys.indexOf(activeKey);
  const current = rows.length === 0 ? -1 : found >= 0 ? found : 0;

  const focusRow = (index: number) => {
    const target = body.current?.rows[index];
    if (!target || keys[index] === undefined) return;
    setActiveKey(keys[index]);
    target.focus();
  };

  const openInNewTab = (row: Record<string, unknown>) => {
    const href = rowHref?.(row);
    if (href) window.open(href, '_blank', 'noopener');
  };

  const onRowKeyDown = (e: KeyboardEvent<HTMLTableRowElement>, row: Record<string, unknown>, index: number) => {
    // Only keys pressed on the row itself; a control inside it keeps its own keys.
    if (e.target !== e.currentTarget) return;
    switch (e.key) {
      case 'ArrowDown':
        e.preventDefault();
        focusRow(Math.min(index + 1, rows.length - 1));
        break;
      case 'ArrowUp':
        e.preventDefault();
        focusRow(Math.max(index - 1, 0));
        break;
      case 'Home':
        e.preventDefault();
        focusRow(0);
        break;
      case 'End':
        e.preventDefault();
        focusRow(rows.length - 1);
        break;
      case 'Enter':
        e.preventDefault();
        if (onRowActivate) {
          onRowActivate(row);
        } else {
          // A row with an address but no open handler (a related list) follows its link, as a click on it would (LU67).
          e.currentTarget.querySelector<HTMLAnchorElement>('a.grid-link')?.click();
        }
        break;
      default:
        break;
    }
  };

  const onRowClick = (e: MouseEvent<HTMLTableRowElement>, row: Record<string, unknown>) => {
    // Ctrl/⌘+click elsewhere on the row opens the record's address in a new tab, as the link would (LU56).
    if ((e.ctrlKey || e.metaKey) && rowHref?.(row)) {
      openInNewTab(row);
      return;
    }

    onRowActivate?.(row);
  };

  const onRowAuxClick = (e: MouseEvent<HTMLTableRowElement>, row: Record<string, unknown>) => {
    if (e.button === 1 && rowHref?.(row)) {
      e.preventDefault();
      openInNewTab(row);
    }
  };

  const onLinkClick = (e: MouseEvent<HTMLAnchorElement>, row: Record<string, unknown>) => {
    // The row never also handles a click on its link.
    e.stopPropagation();
    if (e.button !== 0 || opensElsewhere(e)) return; // The browser's: a new tab or window from the href.
    if (onRowActivate) {
      e.preventDefault();
      onRowActivate(row);
    }
  };

  const ariaSort = (column: GridColumn) => (sort && sort.key === column.key ? sort.direction : undefined);

  return (
    <ScrollBox label={boxLabel}>
      <table className="grid" {...(interactive ? { role: 'grid' } : {})} {...(labelledBy ? { 'aria-labelledby': labelledBy } : {})}>
        {!labelledBy && <caption className="grid-caption">{caption}</caption>}
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.key} scope="col" data-align={right(column) ? 'right' : 'left'} aria-sort={ariaSort(column)}>
                {column.sortable && onSort ? (
                  <button type="button" className="grid-sort" data-sorted={ariaSort(column)} onClick={() => onSort(column.key)}>
                    {columnHeader(column)}
                    <span className="grid-sort-mark" aria-hidden="true">
                      {ariaSort(column) === 'ascending' ? '▲' : ariaSort(column) === 'descending' ? '▼' : ''}
                    </span>
                  </button>
                ) : (
                  columnHeader(column)
                )}
              </th>
            ))}
          </tr>
        </thead>
        <tbody ref={body}>
          {rows.length === 0 ? (
            <tr>
              <td className="grid-empty" colSpan={Math.max(1, columns.length)} {...(interactive ? { role: 'gridcell' } : {})}>
                {emptyText ?? t('grid.empty')}
              </td>
            </tr>
          ) : (
            rows.map((row, index) => {
              const href = rowHref?.(row);
              return (
                <tr
                  key={rowKey(row)}
                  {...rowData?.(row)}
                  className={interactive ? 'grid-row-action' : undefined}
                  tabIndex={interactive ? (index === current ? 0 : -1) : undefined}
                  onFocus={interactive ? (e) => e.target === e.currentTarget && setActiveKey(keys[index] ?? null) : undefined}
                  onClick={interactive ? (e) => onRowClick(e, row) : undefined}
                  onAuxClick={interactive ? (e) => onRowAuxClick(e, row) : undefined}
                  onKeyDown={interactive ? (e) => onRowKeyDown(e, row, index) : undefined}
                >
                  {columns.map((column, c) => {
                    const rendered = column.render?.(row);
                    // A control a column renders (an explainable amount) is not a Tab stop of its own in a grid (LU57).
                    const content = column.render ? (
                      interactive && isValidElement(rendered) ? cloneElement(rendered as ReactElement<{ tabIndex?: number }>, { tabIndex: -1 }) : rendered
                    ) : column.kind === 'tag' && row[column.key] ? (
                      <Tag>{String(row[column.key])}</Tag>
                    ) : (
                      cellText(row[column.key], column, locale)
                    );
                    return (
                      <td
                        key={column.key}
                        data-align={right(column) ? 'right' : 'left'}
                        {...(interactive ? { role: 'gridcell' } : {})}
                        // Custom content (e.g. an explain button) acts on its own, never also opening the row.
                        onClick={column.render && !column.ownClicks ? (e) => e.stopPropagation() : undefined}
                        onKeyDown={column.render && !column.ownClicks ? (e) => e.stopPropagation() : undefined}
                      >
                        {c === 0 && href && !column.render ? (
                          <a className="grid-link" href={href} tabIndex={-1} onClick={(e) => onLinkClick(e, row)} onAuxClick={(e) => e.stopPropagation()}>
                            {content}
                          </a>
                        ) : (
                          content
                        )}
                        {/* Without one currency for the column, each amount carries its own. */}
                        {column.kind === 'money' && !column.currency && typeof row.currency === 'string' && row[column.key] !== '' && row[column.key] != null ? ` ${row.currency}` : ''}
                      </td>
                    );
                  })}
                </tr>
              );
            })
          )}
        </tbody>
      </table>
    </ScrollBox>
  );
}
