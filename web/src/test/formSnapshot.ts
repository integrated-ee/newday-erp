// What a person sees of a generated form, reduced to what the UI hints decide (spec docs/specs/slice-4/ui-hints.md
// UH30): per command its sections, each placed field with its widget, type, currency field, reference and line
// fields, the client-generated (hidden) ids and the palette words. Used to compare the forms generated from
// contracts/ui-metadata.json before and after the web adapter stopped guessing (#199).

import type { CommandMeta, ContractCatalog, FieldMeta } from '../contracts/types';
import { layoutForm } from '../views/layout';
import { foldText } from '../shell/paletteSearch';

export interface ChildSnapshot {
  name: string;
  type: string;
  currencyField?: string;
  reference?: string;
  scale?: number;
}

export interface ItemSnapshot {
  path: string;
  widget: string;
  type: string;
  span: number;
  currencyField?: string;
  reference?: string;
  scale?: number;
  fields?: ChildSnapshot[];
}

export interface SectionSnapshot {
  id: string;
  collapsed: boolean;
  items: ItemSnapshot[];
}

export interface FormSnapshot {
  name: string;
  /** Top-level fields the client fills itself (type `id`) or never shows (hidden). */
  hidden: string[];
  /** Palette words per language: every keyword split into words, folded, sorted, unique. */
  words: { en: string[]; et: string[] };
  sections: SectionSnapshot[];
}

/** The width the snapshots are taken at: three columns. */
export const SNAPSHOT_WIDTH = 1280;

const split = (texts: readonly string[] | undefined): string[] =>
  [...new Set((texts ?? []).flatMap((t) => foldText(t).split(/[\s./_-]+/).filter(Boolean)))].sort();

function child(f: FieldMeta): ChildSnapshot {
  return {
    name: f.name,
    type: f.type,
    ...(f.currencyField ? { currencyField: f.currencyField } : {}),
    ...(f.reference ? { reference: f.reference.entity } : {}),
    ...(f.scale !== undefined ? { scale: f.scale } : {}),
  };
}

/** The generated form (no designed view) of one command, as a snapshot. */
export function formSnapshot(command: CommandMeta): FormSnapshot {
  const layout = layoutForm(command, { width: SNAPSHOT_WIDTH });
  return {
    name: command.name,
    hidden: command.fields.filter((f) => f.type === 'id' || f.hints?.hidden).map((f) => f.name),
    words: { en: split(command.keywords?.en), et: split(command.keywords?.et) },
    sections: layout.sections.map((s) => ({
      id: s.id,
      collapsed: s.collapsed,
      items: s.items.map((i) => ({
        path: i.path,
        widget: i.widget,
        type: i.field.type,
        span: i.span,
        ...(i.field.currencyField ? { currencyField: i.field.currencyField } : {}),
        ...(i.field.reference ? { reference: i.field.reference.entity } : {}),
        ...(i.field.scale !== undefined ? { scale: i.field.scale } : {}),
        ...(i.field.fields ? { fields: i.field.fields.map(child) } : {}),
      })),
    })),
  };
}

/** Every command's generated form, by name order. */
export function catalogSnapshot(catalog: ContractCatalog): FormSnapshot[] {
  return [...catalog.commands].sort((a, b) => (a.name < b.name ? -1 : a.name > b.name ? 1 : 0)).map(formSnapshot);
}
