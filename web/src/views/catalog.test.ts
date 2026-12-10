import type { FieldType, WidgetType } from '../contracts/types';
import { WIDGET_CATALOG, defaultWidgetFor, isWidgetCompatible, isWidgetType, widgetFor } from './catalog';

// Spec #114: views are data from a FIXED widget catalog. Adding a widget is an architecture
// decision (design doc, "UI and UX"), so the Slice 1 set is pinned here: a widget that appears
// without a decision fails this test.

describe('WIDGET_CATALOG', () => {
  it('contains exactly the 11 Slice 1 widgets', () => {
    expect(Object.keys(WIDGET_CATALOG).sort()).toEqual(
      [
        'text',
        'number',
        'money',
        'date',
        'lookup',
        'grid',
        'journal-lines',
        'form-section',
        'error-display',
        'record-header',
        'tag',
      ].sort(),
    );
  });

  it('each entry is keyed by its own type', () => {
    for (const [key, spec] of Object.entries(WIDGET_CATALOG)) expect(spec.type).toBe(key);
  });

  it('layout and display widgets accept no field types', () => {
    // A tag or a section header must never be offered as an editor for data.
    for (const w of ['journal-lines', 'form-section', 'error-display', 'record-header', 'tag'] as const) {
      expect(WIDGET_CATALOG[w].accepts).toEqual([]);
    }
  });
});

describe('isWidgetType', () => {
  it.each(['text', 'grid', 'journal-lines', 'tag'])('%s is a widget', (w) => {
    expect(isWidgetType(w)).toBe(true);
  });

  it.each([['html'], ['iframe'], ['chart'], ['toString'], ['__proto__'], [''], [null], [undefined], [3], [{}]])(
    '%s is not a widget',
    (value) => {
      // toString/__proto__: an Object.prototype lookup must not let a hostile name through.
      expect(isWidgetType(value)).toBe(false);
    },
  );
});

describe('defaultWidgetFor and widgetFor', () => {
  it.each<[FieldType, WidgetType]>([
    ['text', 'text'],
    ['integer', 'number'],
    ['decimal', 'number'],
    ['money', 'money'],
    ['date', 'date'],
    ['reference', 'lookup'],
    ['enum', 'lookup'],
    ['boolean', 'lookup'],
    ['lines', 'grid'],
    ['id', 'text'],
  ])('default for %s is %s', (type, widget) => {
    expect(defaultWidgetFor({ type })).toBe(widget);
    expect(isWidgetCompatible(widget, { type }) || type === 'id').toBe(true);
  });

  it('prefers the explicit widget, then the hint, when compatible', () => {
    expect(widgetFor({ type: 'decimal', hints: { widget: 'money' } })).toBe('money');
    expect(widgetFor({ type: 'decimal', hints: { widget: 'money' } }, 'text')).toBe('text');
    expect(widgetFor({ type: 'decimal', hints: { widget: 'money' } }, 'date')).toBe('money');
    expect(widgetFor({ type: 'text', hints: { widget: 'date' } })).toBe('text');
    expect(widgetFor({ type: 'text' }, 'grid')).toBe('text');
  });

  it('money is never edited with the plain number widget', () => {
    // A money field needs its currency shown; the number widget has none.
    expect(isWidgetCompatible('number', { type: 'money' })).toBe(false);
  });
});
