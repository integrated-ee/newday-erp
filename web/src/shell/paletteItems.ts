import { permittedBy } from '../auth/permissions';
import type { CommandMeta, LookupMeta } from '../contracts/types';
import { MESSAGES } from '../i18n/messages';
import type { ViewDefinition } from '../views/viewDefinition';
import { navPath } from './navigation';
import type { PaletteItem } from './paletteSearch';

/** What the palette lists views and commands from. */
export interface PaletteSource {
  views: readonly ViewDefinition[];
  commands: readonly CommandMeta[];
  /** The signed-in user's scopes. */
  userScopes: readonly string[];
  /** A development build: developer pages (the widget catalog) are listed too. */
  developer: boolean;
  /**
   * Whether the user may run a command, from the session (the server's list, spec ui-permissions U66, U68). When
   * given it decides instead of the scope rule.
   */
  permitted?: (name: string) => boolean;
  /**
   * The entities that can be picked in a lookup (the catalogue's `lookups`, #799). When given, a command whose id nobody
   * can pick here is left out (see `paletteEntries`); an older server sends none, and every command is offered as before.
   */
  lookups?: readonly LookupMeta[];
}

/** True when a top-level reference of `command` must be filled in, is shown, and cannot be picked (no lookup in `pickable`; #799). */
const hasUnpickableReference = (command: CommandMeta, pickable: ReadonlySet<string>) =>
  command.fields.some((field) => field.required && !field.hints?.hidden && field.reference !== undefined && !pickable.has(field.reference.entity));

/** A palette entry with where it goes: `/views/<id>`, a page view's page (`/reports`), `/commands/<name>` or `/catalog`. */
export interface PaletteEntry extends PaletteItem {
  to: string;
}

type Keywords = NonNullable<PaletteItem['keywords']>;

/** Keyword lists merged per language, without empties or repeats. */
function mergeKeywords(...lists: (Keywords | undefined)[]): Keywords | undefined {
  const merged: Keywords = {};
  for (const language of ['en', 'et'] as const) {
    const words = [...new Set(lists.flatMap((list) => list?.[language] ?? []).filter((w) => w.trim() !== ''))];
    if (words.length > 0) merged[language] = words;
  }
  return merged.en || merged.et ? merged : undefined;
}

/**
 * The view, command and developer-page entries of the palette (docs/specs/explain-palette-et.md E22–E25):
 * - a view has id `view:<view id>`, a command its contract name, the widget catalog `nav.catalog` (development only);
 * - a command the user may not run is left out, and so is a form view of such a command;
 * - a command that has a form view is listed only as that view, which also carries the command's label (both
 *   languages) and keywords, so it is found by either;
 * - with `lookups`, a command without a form view is left out when a required, visible, top-level reference names an
 *   entity without a lookup: nobody could pick its id here (#799). It stays on its record, whose action fills the id in;
 * - every id is unique.
 */
export function paletteEntries(source: PaletteSource): PaletteEntry[] {
  const byName = new Map(source.commands.map((c) => [c.name, c]));
  const permitted = source.permitted ?? permittedBy(source.commands, source.userScopes, null);
  const entries: PaletteEntry[] = [];
  const seen = new Set<string>();
  const add = (entry: PaletteEntry) => {
    if (seen.has(entry.id)) return;
    seen.add(entry.id);
    entries.push(entry);
  };

  // Commands offered as a form: each is listed once, as its (first) form view.
  const withForm = new Set<string>();
  for (const view of source.views) {
    const formOf = view.kind === 'form' ? view.command : undefined;
    if (formOf !== undefined && !permitted(formOf)) continue;
    // A page view the user may not open is not offered (spec reports-and-navigation-ui RN72).
    if (view.kind === 'page' && view.scope !== undefined && !source.userScopes.includes(view.scope)) continue;
    const command = formOf !== undefined ? byName.get(formOf) : undefined;
    if (formOf !== undefined) withForm.add(formOf);
    const commandWords: Keywords | undefined = command ? { en: [command.label.en], et: [command.label.et] } : undefined;
    const keywords = mergeKeywords(view.keywords, commandWords, command?.keywords);
    add({
      id: `view:${view.id}`,
      kind: 'view',
      label: view.title,
      ...(keywords ? { keywords } : {}),
      detail: view.id,
      to: navPath(view),
    });
  }

  const pickable = source.lookups ? new Set(source.lookups.map((lookup) => lookup.entity)) : undefined;
  for (const command of source.commands) {
    if (withForm.has(command.name) || !permitted(command.name)) continue;
    if (pickable && hasUnpickableReference(command, pickable)) continue;
    add({
      id: command.name,
      kind: 'command',
      label: command.label,
      ...(command.keywords ? { keywords: command.keywords } : {}),
      detail: command.name,
      to: `/commands/${encodeURIComponent(command.name)}`,
    });
  }

  if (source.developer) {
    add({ id: 'nav.catalog', kind: 'navigation', label: { en: MESSAGES.en['catalog.title'], et: MESSAGES.et['catalog.title'] }, to: '/catalog' });
  }
  return entries;
}
