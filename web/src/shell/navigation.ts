import type { LocalizedText, QueryMeta } from '../contracts/types';
import { appPagePath, type ViewDefinition } from '../views/viewDefinition';

/** A group of sidebar links (spec ui-polish U48). The main section has id `main` and no title. */
export interface NavSection {
  id: string;
  title: LocalizedText | null;
  views: ViewDefinition[];
}

/**
 * The sidebar (spec ui-polish U48; reports-and-navigation-ui RN64): grid and page views, never forms. First the views
 * without a section (id `main`, untitled), then the sections by their `order` (a section without one after those with
 * one; ties in the order of their first view), each titled by its first view's section title. Inside a section the
 * views by `navOrder` (views without one last, in their order). A view whose `scope` the user lacks is left out; a
 * section left empty is not returned. The order depends on the data only, not on which module registered first.
 */
export function navigationSections(views: readonly ViewDefinition[], scopes: readonly string[]): NavSection[] {
  const main: NavSection = { id: 'main', title: null, views: [] };
  const sections: (NavSection & { order: number | undefined; first: number })[] = [];
  views.forEach((view, index) => {
    if (view.kind !== 'grid' && view.kind !== 'page') return;
    if (view.scope !== undefined && !scopes.includes(view.scope)) return;
    if (!view.section) {
      main.views.push(view);
      return;
    }
    let section = sections.find((s) => s.id === view.section!.id);
    if (!section) {
      section = { id: view.section.id, title: view.section.title, views: [], order: view.section.order, first: index };
      sections.push(section);
    }
    section.views.push(view);
  });
  const byOrder = (a: number | undefined, b: number | undefined) => (a === undefined ? (b === undefined ? 0 : 1) : b === undefined ? -1 : a - b);
  // Array.prototype.sort is stable: equal keys keep their first-view order.
  const ordered = [...sections].sort((a, b) => byOrder(a.order, b.order) || a.first - b.first);
  return [main, ...ordered.map(({ id, title, views: entries }) => ({ id, title, views: [...entries].sort((a, b) => byOrder(a.navOrder, b.navOrder)) }))].filter(
    (s) => s.views.length > 0,
  );
}

/**
 * Where a navigation entry links (spec reports-and-navigation-ui RN64): a grid view to `/views/{id}`, a page view to its
 * page (`reports` → `/reports`).
 */
export function navPath(view: ViewDefinition): string {
  if (view.kind === 'page') {
    const path = appPagePath(view.page);
    if (path !== undefined) return path;
  }
  return `/views/${encodeURIComponent(view.id)}`;
}

/**
 * The list a record belongs to (spec ui-polish U54, U55, amended by operations-web OW6, OW6a): among the grid views whose
 * query lists the entity, the first in navigation order (the main section first, then the sections by `order`, then
 * `navOrder`) that the person may see (`scopes`); when every one is hidden from her, the first in navigation order
 * regardless. Without `scopes` every view counts as visible. Null when no list shows it.
 */
export function listViewForEntity(entity: string, views: readonly ViewDefinition[], queries: readonly QueryMeta[], scopes?: readonly string[]): ViewDefinition | null {
  const lists = views.filter((v) => v.kind === 'grid' && queries.some((q) => q.name === v.query && q.entity === entity));
  if (lists.length === 0) return null;
  const ordered = inNavigationOrder(lists);
  const visible = scopes === undefined ? ordered : ordered.filter((v) => v.scope === undefined || scopes.includes(v.scope));
  return visible[0] ?? ordered[0] ?? null;
}

/** Views in the sidebar's order (see navigationSections), hidden ones included. */
function inNavigationOrder(views: readonly ViewDefinition[]): ViewDefinition[] {
  const scopes = [...new Set(views.map((v) => v.scope).filter((s): s is string => s !== undefined))];
  return navigationSections(views, scopes).flatMap((s) => s.views);
}
