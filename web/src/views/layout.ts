import type { CommandMeta, FieldMeta, LocalizedText, QueryMeta, WidgetType } from '../contracts/types';
import type { ViewDefinition } from './viewDefinition';

/** One field placed in a form. */
export interface LayoutItem {
  field: FieldMeta;
  /** JSON path in the command payload; for top-level fields the field name. */
  path: string;
  widget: WidgetType;
  label: LocalizedText;
  /** Columns the item spans: 1, or the section's column count for wide items. */
  span: number;
}

export interface LayoutSection {
  id: string;
  title?: LocalizedText;
  /** Effective columns after narrowing for the available width. */
  columns: number;
  items: LayoutItem[];
  /** True for the "More fields" section of tertiary fields. */
  collapsed: boolean;
}

export interface FormLayout {
  command: CommandMeta;
  sections: LayoutSection[];
}

export interface LayoutOptions {
  /** Available width in CSS pixels. */
  width: number;
  /** A designed view for this command. When absent the algorithm groups the fields itself. */
  view?: ViewDefinition;
}

export interface GridColumnLayout {
  field: FieldMeta;
  widget: WidgetType;
  label: LocalizedText;
  /** Numbers and money align right. */
  align: 'left' | 'right';
}

export interface GridLayout {
  query: QueryMeta;
  columns: GridColumnLayout[];
}

/** Section id of the ungrouped fields (first section, no title). */
export const MAIN_SECTION_ID = 'main';
/** Section id of tertiary fields (last section, collapsed). */
export const MORE_SECTION_ID = 'more';
/** Section id where a designed view's missing required fields are appended. */
export const OTHER_SECTION_ID = 'other';

export const MORE_SECTION_TITLE: LocalizedText = { et: 'Rohkem välju', en: 'More fields' };
export const OTHER_SECTION_TITLE: LocalizedText = { et: 'Muud väljad', en: 'Other fields' };

export { columnsForWidth, layoutForm, layoutGrid } from './layoutAlgorithm';
