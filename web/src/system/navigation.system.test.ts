import type { ViewDefinition } from '../views/viewDefinition';
import { appPagePath } from '../views/viewDefinition';
import { navigationSections, navPath } from '../shell/navigation';

// docs/specs/system-modules.md SM35 (#408): the page view `system.modules` the system module registers (SM23) is an entry
// of the Setup section for every member (no scope) and opens /setup/system.

const SETUP = { id: 'setup', title: { en: 'Setup', et: 'Seadistus' }, order: 90 };

/** The page view as SystemModule registers it (spec §5); no `scope`. */
const SYSTEM_MODULES_VIEW: ViewDefinition = {
  id: 'system.modules',
  version: 1,
  kind: 'page',
  title: { en: 'System and modules', et: 'Süsteem ja moodulid' },
  page: 'system-modules',
  section: SETUP,
  navOrder: 120,
};

describe('SM35 System and modules in the Setup section', () => {
  it('the app page system-modules is /setup/system', () => {
    expect(appPagePath('system-modules')).toBe('/setup/system');
    expect(navPath(SYSTEM_MODULES_VIEW)).toBe('/setup/system');
  });

  it('a person with no scopes sees it in Setup, after the setup lists', () => {
    const numberSeries: ViewDefinition = { id: 'number-series.list', version: 1, kind: 'grid', title: { en: 'Number series', et: 'Numbriseeriad' }, query: 'number-series.list', section: SETUP, navOrder: 70, scope: 'setup.admin' };

    const none = navigationSections([SYSTEM_MODULES_VIEW, numberSeries], []);
    const admin = navigationSections([SYSTEM_MODULES_VIEW, numberSeries], ['setup.admin']);

    expect(none.map((s) => [s.id, s.views.map((v) => v.id)])).toEqual([['setup', ['system.modules']]]);
    expect(admin.map((s) => [s.id, s.views.map((v) => v.id)])).toEqual([['setup', ['number-series.list', 'system.modules']]]);
  });
});
