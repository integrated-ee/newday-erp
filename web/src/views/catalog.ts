import type { FieldMeta, FieldType, WidgetType } from '../contracts/types';

/** What a widget is for. */
export type WidgetKind = 'field' | 'collection' | 'layout' | 'display';

export interface WidgetSpec {
  type: WidgetType;
  kind: WidgetKind;
  /** Field types a `field` or `collection` widget can edit or show; empty for layout and display widgets. */
  accepts: readonly FieldType[];
}

/**
 * The fixed widget catalog. View definitions may only use these; `validateView` refuses anything else.
 * Slice 1 subset of the ~30 widgets in the design doc.
 */
export const WIDGET_CATALOG: Readonly<Record<WidgetType, WidgetSpec>> = {
  text: { type: 'text', kind: 'field', accepts: ['text', 'integer', 'decimal', 'money', 'date', 'enum', 'reference', 'boolean', 'text-list', 'date-list'] },
  number: { type: 'number', kind: 'field', accepts: ['integer', 'decimal'] },
  money: { type: 'money', kind: 'field', accepts: ['money', 'decimal'] },
  date: { type: 'date', kind: 'field', accepts: ['date', 'date-list'] },
  lookup: { type: 'lookup', kind: 'field', accepts: ['reference', 'enum', 'boolean'] },
  grid: { type: 'grid', kind: 'collection', accepts: ['lines'] },
  'journal-lines': { type: 'journal-lines', kind: 'display', accepts: [] },
  'form-section': { type: 'form-section', kind: 'layout', accepts: [] },
  'error-display': { type: 'error-display', kind: 'display', accepts: [] },
  'record-header': { type: 'record-header', kind: 'display', accepts: [] },
  tag: { type: 'tag', kind: 'display', accepts: [] },
};

/** True when `value` names a widget in the catalog. */
export function isWidgetType(value: unknown): value is WidgetType {
  return typeof value === 'string' && Object.prototype.hasOwnProperty.call(WIDGET_CATALOG, value);
}

/** True when `widget` can edit or show a field of this type. */
export function isWidgetCompatible(widget: WidgetType, field: Pick<FieldMeta, 'type'>): boolean {
  return WIDGET_CATALOG[widget].accepts.includes(field.type);
}

/**
 * The default widget per field type:
 * text → text, integer → number, decimal → number, money → money, date → date, reference → lookup,
 * enum → lookup, boolean → lookup, lines → grid, id → text (ids are normally hidden), text-list → text,
 * date-list → date (production-web.md mechanism 1), object → text (records only, #748). `custom` is never shown
 * (docs/specs/sales-invoice-drafts.md); its text is a stand-in.
 */
export function defaultWidgetFor(field: Pick<FieldMeta, 'type'>): WidgetType {
  switch (field.type) {
    case 'integer':
    case 'decimal':
      return 'number';
    case 'money':
      return 'money';
    case 'date':
    case 'date-list':
      return 'date';
    case 'reference':
    case 'enum':
    case 'boolean':
      return 'lookup';
    case 'lines':
      return 'grid';
    case 'text':
    case 'text-list':
    case 'id':
    // A record inside a read record (#748) is never in a command form; as text if it ever reaches one.
    case 'object':
    case 'custom':
      return 'text';
  }
}

/** The hinted widget when it is compatible with the field, otherwise the default for its type. */
export function widgetFor(field: Pick<FieldMeta, 'type' | 'hints'>, preferred?: WidgetType): WidgetType {
  for (const candidate of [preferred, field.hints?.widget]) {
    if (candidate && isWidgetType(candidate) && isWidgetCompatible(candidate, field)) {
      return candidate;
    }
  }
  return defaultWidgetFor(field);
}
