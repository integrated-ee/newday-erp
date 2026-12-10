import type { CommandMeta, FieldMeta, Importance, QueryMeta } from '../contracts/types';
import { widgetFor } from './catalog';
import {
  MAIN_SECTION_ID,
  MORE_SECTION_ID,
  MORE_SECTION_TITLE,
  OTHER_SECTION_ID,
  OTHER_SECTION_TITLE,
  type FormLayout,
  type GridLayout,
  type LayoutItem,
  type LayoutOptions,
  type LayoutSection,
} from './layout';
import type { ViewDefinition } from './viewDefinition';

const TIER: Record<Importance, number> = { primary: 0, secondary: 1, tertiary: 2 };

/** Fields a person sees: not client-generated ids, not hidden by a hint. */
export function isVisibleField(field: FieldMeta): boolean {
  return field.type !== 'id' && !field.hints?.hidden;
}

function isWide(field: FieldMeta): boolean {
  return Boolean(field.hints?.wide) || field.type === 'lines' || (field.type === 'text' && (field.maxLength ?? 0) > 200);
}

/** Effective column count for a width: below 640 px one column; below 1024 px at most two; otherwise at most three. */
export function columnsForWidth(width: number, requested = 2): number {
  const wanted = Math.max(1, Math.floor(requested));
  if (width < 640) return 1;
  if (width < 1024) return Math.min(2, wanted);
  return Math.min(3, wanted);
}

function item(field: FieldMeta, columns: number, overrides: { widget?: LayoutItem['widget']; label?: LayoutItem['label']; wide?: boolean } = {}): LayoutItem {
  return {
    field,
    path: field.name,
    widget: widgetFor(field, overrides.widget),
    label: overrides.label ?? field.label,
    span: overrides.wide || isWide(field) ? columns : 1,
  };
}

/** Sorts by importance tier, then by hint order (fields with an order first), keeping declaration order on ties. */
function sortFields(fields: readonly FieldMeta[]): FieldMeta[] {
  return fields
    .map((field, index) => ({ field, index }))
    .sort((a, b) => {
      const tier = TIER[a.field.hints?.importance ?? 'secondary'] - TIER[b.field.hints?.importance ?? 'secondary'];
      if (tier !== 0) return tier;
      const ao = a.field.hints?.order;
      const bo = b.field.hints?.order;
      if (ao !== undefined && bo !== undefined && ao !== bo) return ao - bo;
      if (ao !== undefined && bo === undefined) return -1;
      if (ao === undefined && bo !== undefined) return 1;
      return a.index - b.index;
    })
    .map((entry) => entry.field);
}

function generatedLayout(command: CommandMeta, width: number): LayoutSection[] {
  const columns = columnsForWidth(width);
  const visible = command.fields.filter(isVisibleField);
  const tertiary = visible.filter((f) => f.hints?.importance === 'tertiary');
  const placed = visible.filter((f) => f.hints?.importance !== 'tertiary');

  // Section order: main, declared groups, then undeclared groups by first appearance.
  const order: string[] = [MAIN_SECTION_ID];
  for (const group of command.groups ?? []) if (!order.includes(group.id)) order.push(group.id);
  for (const field of visible) {
    const group = field.hints?.group;
    if (group && !order.includes(group)) order.push(group);
  }

  const sections: LayoutSection[] = [];
  for (const id of order) {
    const fields = placed.filter((f) => (f.hints?.group ?? MAIN_SECTION_ID) === id);
    if (fields.length === 0) continue;
    const declared = command.groups?.find((g) => g.id === id);
    sections.push({
      id,
      ...(id !== MAIN_SECTION_ID && declared ? { title: declared.label } : {}),
      columns,
      collapsed: false,
      items: sortFields(fields).map((f) => item(f, columns)),
    });
  }

  if (tertiary.length > 0) {
    // Keep group order among tertiary fields, then the usual sort inside.
    const byGroup = order.flatMap((id) => sortFields(tertiary.filter((f) => (f.hints?.group ?? MAIN_SECTION_ID) === id)));
    sections.push({ id: MORE_SECTION_ID, title: MORE_SECTION_TITLE, columns, collapsed: true, items: byGroup.map((f) => item(f, columns)) });
  }
  return sections;
}

function designedLayout(command: CommandMeta, view: ViewDefinition, width: number): LayoutSection[] {
  const byName = new Map(command.fields.filter(isVisibleField).map((f) => [f.name, f]));
  const used = new Set<string>();
  const sections: LayoutSection[] = [];

  for (const section of view.sections ?? []) {
    const columns = columnsForWidth(width, section.columns ?? 2);
    const items: LayoutItem[] = [];
    for (const placement of section.fields) {
      const field = byName.get(placement.field);
      if (!field || used.has(field.name)) continue;
      used.add(field.name);
      items.push(item(field, columns, { widget: placement.widget, label: placement.label, wide: placement.wide }));
    }
    if (items.length === 0) continue;
    sections.push({ id: section.id, ...(section.title ? { title: section.title } : {}), columns, collapsed: false, items });
  }

  const missing = command.fields.filter((f) => isVisibleField(f) && f.required && !used.has(f.name));
  if (missing.length > 0) {
    const columns = columnsForWidth(width);
    sections.push({ id: OTHER_SECTION_ID, title: OTHER_SECTION_TITLE, columns, collapsed: false, items: missing.map((f) => item(f, columns)) });
  }
  // A company's custom fields the designed view does not place still show, behind "More fields" (spec slice-4/custom-fields).
  const custom = command.fields.filter((f) => isVisibleField(f) && f.custom && !f.required && !used.has(f.name));
  if (custom.length > 0) {
    // Into the view's own `more` section when it has one (CF65: never two sections with one id).
    const own = sections.find((s) => s.id === MORE_SECTION_ID);
    if (own) {
      own.items.push(...custom.map((f) => item(f, own.columns)));
    } else {
      const columns = columnsForWidth(width);
      sections.push({ id: MORE_SECTION_ID, title: MORE_SECTION_TITLE, columns, collapsed: true, items: custom.map((f) => item(f, columns)) });
    }
  }
  return sections;
}

/** Turns a command's metadata (and an optional designed view) into form sections. */
export function layoutForm(command: CommandMeta, options: LayoutOptions): FormLayout {
  const view = options.view;
  const designed = view && view.kind === 'form' && view.command === command.name && view.sections && view.sections.length > 0;
  return {
    command,
    sections: designed ? designedLayout(command, view, options.width) : generatedLayout(command, options.width),
  };
}

/** Turns a query's metadata (and an optional grid view) into grid columns. */
export function layoutGrid(query: QueryMeta, options: { view?: ViewDefinition } = {}): GridLayout {
  const visible = query.columns.filter(isVisibleField);
  const view = options.view;
  const align = (f: FieldMeta) => (f.type === 'integer' || f.type === 'decimal' || f.type === 'money' ? 'right' : 'left') as 'left' | 'right';

  if (view && view.kind === 'grid' && view.query === query.name && view.columns && view.columns.length > 0) {
    const byName = new Map(visible.map((f) => [f.name, f]));
    const seen = new Set<string>();
    const columns = view.columns.flatMap((c) => {
      const field = byName.get(c.field);
      if (!field || seen.has(field.name)) return [];
      seen.add(field.name);
      return [{ field, widget: widgetFor(field, c.widget), label: c.label ?? field.label, align: align(field) }];
    });
    return { query, columns };
  }

  return { query, columns: visible.map((field) => ({ field, widget: widgetFor(field), label: field.label, align: align(field) })) };
}
