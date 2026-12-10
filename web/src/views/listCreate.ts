import { permittedBy } from '../auth/permissions';
import type { ContractCatalog, LocalizedText } from '../contracts/types';
import type { ViewDefinition } from './viewDefinition';

/** The create button a list shows next to its title (#221, ADR 0009 item 10). */
export interface ListCreateAction {
  /** The command the button's form submits, e.g. `sales.post-invoice`. */
  command: string;
  /** Where the button goes: `/views/<form view id>` for a named form, `/commands/<entity>.create` otherwise. */
  to: string;
  /** The button text: the named form view's title, else the create command's label. */
  label: LocalizedText;
}

/**
 * The create action of a grid view, or undefined when it has none or the user may not run its command.
 * A grid's `create.view` names the form (label from its title); without it, an `<entity>.create` command of
 * the query's entity is the fallback. The action is offered only when the user may run its command: the
 * session's `permitted` decides (the server's list, spec ui-permissions U69); without it, the palette's scope
 * rule (`canRun` with known scopes) over `userScopes`.
 */
export function listCreateAction(
  grid: ViewDefinition,
  views: readonly ViewDefinition[],
  catalog: ContractCatalog,
  userScopes: readonly string[],
  /** The session's `permitted` (spec ui-permissions U69); when given it decides instead of `userScopes`. */
  permitted?: (name: string) => boolean,
): ListCreateAction | undefined {
  // `create: false`: no New on this list (spec operations-web OW8).
  if (grid.kind !== 'grid' || grid.create === false) return undefined;
  const allowed = permitted ?? permittedBy(catalog.commands, userScopes, null);

  if (grid.create) {
    // A named form that is not among the usable views (missing or itself invalid) offers nothing: the list stays.
    const named = grid.create;
    const form = views.find((v) => v.id === named.view && v.kind === 'form');
    if (!form?.command || !allowed(form.command)) return undefined;
    return { command: form.command, to: `/views/${encodeURIComponent(form.id)}`, label: form.title };
  }

  const query = catalog.queries.find((q) => q.name === grid.query);
  if (!query) return undefined;
  const create = catalog.commands.find((c) => c.name === `${query.entity}.create`);
  if (!create || !allowed(create.name)) return undefined;
  return { command: create.name, to: `/commands/${encodeURIComponent(create.name)}`, label: create.label };
}
