import * as Dialog from '@radix-ui/react-dialog';
import * as DropdownMenu from '@radix-ui/react-dropdown-menu';
import { IconBuilding, IconCheck, IconChevronDown, IconChevronRight, IconHome, IconList, IconLogout, IconMenu2, IconSearch, IconUser, IconX } from '@tabler/icons-react';
import { useCallback, useEffect, useId, useMemo, useRef, useState } from 'react';
import { Link, NavLink, Outlet, useLocation, useNavigate } from 'react-router';
import { useAuth } from '../auth/AuthProvider';
import { interpolate, useI18n, type MessageKey } from '../i18n';
import { MESSAGES } from '../i18n/messages';
import { EventLabelsContext, RuleProvidersContext, ServerTextContext } from '../i18n/serverText';
import { usePrincipal } from '../records/principals';
import { CommandPalette, type PaletteAction } from './CommandPalette';
import { ErrorBoundary } from './ErrorBoundary';
import { AskFirstContext, useAskFirst } from './LeaveGuard';
import { paletteEntries } from './paletteItems';
import { listViewForEntity, navigationSections, navPath, type NavSection } from './navigation';
import { CommandInfoContext, type CommandInfo } from '../widgets/commandInfo';
import type { ContractCatalog } from '../contracts/types';
import { appPagePath, type ViewDefinition } from '../views/viewDefinition';
import type { Company } from '../api/client';
import { isArchived } from './companies';
import { useSession, type ArchiveMove } from './session';

/** The command the archived company's banner opens (spec company-archive CA51). */
const UNARCHIVE = 'company.unarchive';

/** The Home page, where the app goes after an archive moved the person (CA53). */
const HOME = '/';

/** Opens the palette from anywhere with Ctrl+K (Cmd+K on macOS). */
function usePaletteShortcut(setOpen: (open: boolean) => void) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        setOpen(true);
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [setOpen]);
}

const NO_EVENTS: never[] = [];
const NO_RULE_PROVIDERS: never[] = [];
/**
 * The navigation entry a page belongs to: the list open, the list of the record open (spec ui-polish U54), or the page
 * view of an app page (`/reports/...` is Reports, spec reports-and-navigation-ui RN65).
 */
function currentEntryId(pathname: string, views: ViewDefinition[], queries: ContractCatalog['queries'], scopes: readonly string[]): string | null {
  const decode = (part: string) => {
    try {
      return decodeURIComponent(part);
    } catch {
      return part;
    }
  };
  const view = /^\/views\/([^/]+)/.exec(pathname);
  if (view) return decode(view[1]!);
  const record = /^\/records\/([^/]+)/.exec(pathname);
  if (record) return listViewForEntity(decode(record[1]!), views, queries, scopes)?.id ?? null;
  const page = views.find((v) => {
    const path = v.kind === 'page' ? appPagePath(v.page) : undefined;
    return path !== undefined && (pathname === path || pathname.startsWith(`${path}/`));
  });
  return page?.id ?? null;
}

/** Where the open and closed sections are remembered, per browser (RN67): `{ "<section id>": true | false }`. */
const SECTIONS_KEY = 'newday.nav.sections';

/** The remembered sections; anything but an object of booleans is ignored (RN67). */
function storedSections(): Record<string, boolean> {
  try {
    const raw = window.localStorage.getItem(SECTIONS_KEY);
    if (raw === null) return {};
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return {};
    const entries = Object.entries(parsed as Record<string, unknown>);
    return entries.every(([, v]) => typeof v === 'boolean') ? (Object.fromEntries(entries) as Record<string, boolean>) : {};
  } catch {
    return {};
  }
}

function storeSection(id: string, open: boolean) {
  try {
    window.localStorage.setItem(SECTIONS_KEY, JSON.stringify({ ...storedSections(), [id]: open }));
  } catch {
    // storage unavailable (private mode): the state lasts for this page only
  }
}

/**
 * The sections' open state (RN65-RN67): what the person opened or closed, remembered per browser, plus the section of
 * the page being shown, opened whenever the page changes (not remembered). The sidebar and the phone menu share it.
 */
function useOpenSections(currentSection: string | null, pathname: string) {
  const [open, setOpen] = useState<Record<string, boolean>>(() => ({ ...storedSections(), ...(currentSection ? { [currentSection]: true } : {}) }));
  useEffect(() => {
    if (currentSection) setOpen((o) => (o[currentSection] ? o : { ...o, [currentSection]: true }));
  }, [currentSection, pathname]);
  const toggle = useCallback((id: string) => {
    setOpen((o) => {
      const next = !o[id];
      storeSection(id, next);
      return { ...o, [id]: next };
    });
  }, []);
  return { open, toggle };
}

/**
 * The navigation's links (spec ui-polish U48, reports-and-navigation-ui RN65-RN71): Home, the untitled entries, then
 * each section as a heading button that folds its list open and shut (aria-expanded, aria-controls); a closed
 * section's links are not rendered, so Tab passes from heading to heading.
 */
function NavLinks({
  sections,
  current,
  open,
  onToggle,
  onPick,
}: {
  sections: NavSection[];
  current: string | null;
  open: Record<string, boolean>;
  onToggle: (id: string) => void;
  onPick?: () => void;
}) {
  const { t, text } = useI18n();
  const instance = useId();
  const link = (view: ViewDefinition) => {
    const active = view.id === current;
    return (
      <li key={view.id}>
        <Link to={navPath(view)} className={active ? 'nav-link active' : 'nav-link'} aria-current={active ? 'page' : undefined} onClick={onPick}>
          <IconList size={16} stroke={1.75} aria-hidden="true" />
          <span>{text(view.title)}</span>
        </Link>
      </li>
    );
  };
  return (
    <ul>
      <li>
        <NavLink to="/" end className="nav-link" onClick={onPick}>
          <IconHome size={16} stroke={1.75} aria-hidden="true" />
          <span>{t('nav.home')}</span>
        </NavLink>
      </li>
      {sections.map((section) => {
        if (section.title === null) return section.views.map(link);
        const expanded = open[section.id] === true;
        const listId = `${instance}-section-${section.id}`;
        return (
          <li key={`section-${section.id}`} className="nav-section">
            <h2 className="nav-section-title">
              <button type="button" className="nav-section-toggle" aria-expanded={expanded} aria-controls={listId} onClick={() => onToggle(section.id)}>
                <IconChevronRight size={14} stroke={1.75} aria-hidden="true" className="nav-section-chevron" />
                <span>{text(section.title)}</span>
              </button>
            </h2>
            <ul id={listId} className="nav-section-list" hidden={!expanded}>
              {expanded && section.views.map(link)}
            </ul>
          </li>
        );
      })}
    </ul>
  );
}

/** A company in the switcher: a radio item, checked when the app is in it. */
function companyItem(company: Company) {
  return (
    <DropdownMenu.RadioItem key={company.id} value={company.id} className="menu-item">
      <span className="menu-check">
        <DropdownMenu.ItemIndicator>
          <IconCheck size={14} stroke={2} aria-hidden="true" />
        </DropdownMenu.ItemIndicator>
      </span>
      <span>{company.name}</span>
      {company.registrationNumber && <span className="menu-detail">{company.registrationNumber}</span>}
    </DropdownMenu.RadioItem>
  );
}

/**
 * The banner on every page while the company the app is in is archived (spec company-archive CA51, CA54, CA56, CA58),
 * with the action that opens the `company.unarchive` form when the person may run it. A status region: announced once
 * when it appears, not on every page.
 */
function ArchivedBanner({ mayUnarchive }: { mayUnarchive: boolean }) {
  const { t } = useI18n();
  return (
    <div className="notice notice-warning shell-notice" role="status">
      <p>{t('shell.archivedBanner')}</p>
      {mayUnarchive && (
        <Link to={`/commands/${UNARCHIVE}`} className="button">
          {t('shell.unarchiveCompany')}
        </Link>
      )}
    </div>
  );
}

/** The notice after an archive moved the person to another company (CA53), with a button that closes it. */
function ArchiveMoveNotice({ move, onClose }: { move: ArchiveMove; onClose: (() => void) | undefined }) {
  const { t } = useI18n();
  return (
    <div className="notice shell-notice" role="status">
      <p>{t('shell.archivedMoved', { archived: move.archived, now: move.now })}</p>
      {onClose && (
        <button type="button" className="button button-quiet" onClick={onClose} aria-label={t('shell.closeNotice')}>
          <IconX size={14} stroke={1.75} aria-hidden="true" />
        </button>
      )}
    </div>
  );
}

/** A shell string in both languages, for palette items (they match either language). */
const both = (key: MessageKey, vars?: Record<string, string>) => ({ et: interpolate(MESSAGES.et[key], vars), en: interpolate(MESSAGES.en[key], vars) });

/** The app frame: top bar (company, palette, language, user), navigation, and the page. */
export function AppFrame() {
  const { t, locale, setLocale } = useI18n();
  const { user } = useAuth();
  const { catalog, views, companies, company, switchCompany, commandLabel, userScopes, permitted, archiveMove, dismissArchiveMove } = useSession();
  // The switch takes the page down: with unsaved work on it, the page asks first (#1009).
  const [askPlace, askFirst] = useAskFirst();
  // The company the app is in, chosen again, keeps the page and only reads a failed command list again (ui-permissions U81).
  const chooseCompany = useCallback(
    (id: string) => (id === company.id ? switchCompany(id) : askFirst(() => switchCompany(id))),
    [company.id, askFirst, switchCompany],
  );
  // The switcher's list split by `archived` (spec company-archive CA49, CA50), each part in the session's order (by name).
  const activeCompanies = useMemo(() => companies.filter((c) => !isArchived(c)), [companies]);
  const archivedCompanies = useMemo(() => companies.filter(isArchived), [companies]);
  // The archived group is closed whenever the switcher opens (CA49).
  const [archivedOpen, setArchivedOpen] = useState(false);
  const archivedGroupId = useId();
  // A next step's button only for a command this user may run (explain-palette-et E26).
  const commandInfo = useMemo<CommandInfo>(
    () => ({ label: commandLabel, isAvailable: (name) => (permitted ? permitted(name) : catalog.commands.some((c) => c.name === name)) }),
    [commandLabel, catalog.commands, permitted],
  );
  const navigate = useNavigate();
  const location = useLocation();
  const [paletteOpen, setPaletteOpen] = useState(false);
  usePaletteShortcut(setPaletteOpen);

  const [menuOpen, setMenuOpen] = useState(false);
  // The navigation (spec ui-polish U48, reports-and-navigation-ui RN64): untitled entries, then the sections by their
  // order; an entry whose scope the person lacks is not shown.
  const sections = useMemo(() => navigationSections(views, user?.scopes ?? []), [views, user?.scopes]);
  // The current entry: the list open, the list of the record open (U54), or the app page open (RN65).
  const currentList = useMemo(() => currentEntryId(location.pathname, views, catalog.queries, user?.scopes ?? []), [location.pathname, views, catalog.queries, user?.scopes]);
  const currentSection = useMemo(() => sections.find((s) => s.title !== null && s.views.some((v) => v.id === currentList))?.id ?? null, [sections, currentList]);
  const { open: openSections, toggle: toggleSection } = useOpenSections(currentSection, location.pathname);
  // A link picked in the phone menu closes it (U57); so does any other navigation.
  useEffect(() => setMenuOpen(false), [location.pathname]);
  // After an archive moved the person to another company (company-archive CA53) the app opens that company's Home, so
  // the Archive company form is not left open on the next company. The notice is shown there and lasts until the
  // person closes it or goes to another page themselves: the app's own move to Home does not close it.
  const noticePath = useRef<string | null>(null);
  useEffect(() => {
    if (!archiveMove) {
      noticePath.current = null;
      return;
    }
    noticePath.current = HOME;
    navigate(HOME);
  }, [archiveMove, navigate]);
  useEffect(() => {
    if (noticePath.current !== null && location.pathname !== noticePath.current) {
      noticePath.current = null;
      dismissArchiveMove?.();
    }
  }, [location.pathname, dismissArchiveMove]);
  // The signed-in person by name (ADR 0009 item 2); the email from the token or the principal read.
  const me = usePrincipal(user?.id ? { kind: 'person', id: user.id } : null);
  const userEmail = user?.email || me?.email || '';
  const userName = user?.name || me?.name || userEmail;

  const actions = useMemo<PaletteAction[]>(() => {
    const list: PaletteAction[] = [
      { id: 'nav.home', kind: 'navigation', label: both('nav.home'), keywords: { et: [MESSAGES.et['home.title']], en: [MESSAGES.en['home.title']] }, run: () => navigate('/') },
    ];
    // Views and commands the user may run (the session's permitted, ui-permissions U68), each form once; the widget
    // catalog in development only (E22–E25); not a command whose id nobody can pick here (the catalogue's lookups, #799).
    const scopes = userScopes ?? [...new Set(catalog.commands.flatMap((c) => c.scopes ?? []))];
    const source = { views, commands: catalog.commands, userScopes: scopes, developer: import.meta.env.DEV, ...(permitted ? { permitted } : {}), ...(catalog.lookups ? { lookups: catalog.lookups } : {}) };
    for (const { to, ...entry } of paletteEntries(source)) {
      list.push({ ...entry, run: () => navigate(to) });
    }
    for (const c of companies) {
      list.push({
        id: `company:${c.id}`,
        kind: 'company',
        label: both('palette.switchTo', { name: c.name }),
        keywords: { et: [c.name], en: [c.name] },
        detail: c.registrationNumber,
        run: () => chooseCompany(c.id),
      });
    }
    list.push(
      { id: 'setting:language-et', kind: 'setting', label: both('palette.languageEt'), run: () => setLocale('et') },
      { id: 'setting:language-en', kind: 'setting', label: both('palette.languageEn'), run: () => setLocale('en') },
      { id: 'setting:sign-out', kind: 'setting', label: both('auth.signOut'), run: () => navigate('/signout') },
    );
    return list;
  }, [views, catalog.commands, catalog.lookups, userScopes, permitted, companies, navigate, chooseCompany, setLocale]);

  return (
    <ServerTextContext.Provider value={catalog.messages ?? null}>
    <EventLabelsContext.Provider value={catalog.events ?? NO_EVENTS}>
    <RuleProvidersContext.Provider value={catalog.ruleProviders ?? NO_RULE_PROVIDERS}>
    <CommandInfoContext.Provider value={commandInfo}>
    <div className="app">
      <a className="skip-link" href="#main">
        {t('shell.skipToContent')}
      </a>
      <header className="topbar">
        <span className="brand">{t('app.name')}</span>

        <DropdownMenu.Root onOpenChange={(open) => !open && setArchivedOpen(false)}>
          <DropdownMenu.Trigger className="button button-quiet topbar-company" aria-label={`${t('shell.company')}: ${company.name}. ${t('shell.switchCompany')}`}>
            <IconBuilding size={16} stroke={1.75} aria-hidden="true" />
            <span className="topbar-label">{company.name}</span>
            <IconChevronDown size={14} stroke={1.75} aria-hidden="true" />
          </DropdownMenu.Trigger>
          <DropdownMenu.Portal>
            <DropdownMenu.Content className="menu" align="start" sideOffset={4}>
              <DropdownMenu.Label className="menu-label">{t('shell.switchCompany')}</DropdownMenu.Label>
              <DropdownMenu.RadioGroup value={company.id} onValueChange={chooseCompany}>
                {activeCompanies.map(companyItem)}
              </DropdownMenu.RadioGroup>
              {/* The archived companies below the active ones, in a group that folds open (company-archive CA49, CA50): a
                  menu item with aria-expanded; a closed group's companies are not rendered, so the arrow keys pass it. */}
              {archivedCompanies.length > 0 && (
                <>
                  <DropdownMenu.Separator className="menu-separator" />
                  <DropdownMenu.Item
                    className="menu-item menu-group-toggle"
                    aria-expanded={archivedOpen}
                    aria-controls={archivedGroupId}
                    onSelect={(event) => {
                      event.preventDefault(); // the menu stays open
                      setArchivedOpen((open) => !open);
                    }}
                  >
                    <span className="menu-check">
                      <IconChevronRight size={14} stroke={1.75} aria-hidden="true" className="menu-group-chevron" />
                    </span>
                    <span>{t('shell.archivedCompanies', { count: archivedCompanies.length })}</span>
                  </DropdownMenu.Item>
                  <DropdownMenu.RadioGroup id={archivedGroupId} value={company.id} onValueChange={chooseCompany} hidden={!archivedOpen}>
                    {archivedOpen && archivedCompanies.map(companyItem)}
                  </DropdownMenu.RadioGroup>
                </>
              )}
            </DropdownMenu.Content>
          </DropdownMenu.Portal>
        </DropdownMenu.Root>

        <Dialog.Root open={menuOpen} onOpenChange={setMenuOpen}>
          <Dialog.Trigger asChild>
            <button type="button" className="button button-quiet menu-button">
              <IconMenu2 size={16} stroke={1.75} aria-hidden="true" />
              <span>{t('shell.menu')}</span>
            </button>
          </Dialog.Trigger>
          <Dialog.Portal>
            <Dialog.Overlay className="overlay" />
            <Dialog.Content className="nav-drawer" aria-describedby={undefined}>
              <Dialog.Title className="visually-hidden">{t('shell.menu')}</Dialog.Title>
              <nav aria-label={t('shell.mainNav')}>
                <NavLinks sections={sections} current={currentList} open={openSections} onToggle={toggleSection} onPick={() => setMenuOpen(false)} />
              </nav>
            </Dialog.Content>
          </Dialog.Portal>
        </Dialog.Root>

        <button
          type="button"
          className="palette-trigger"
          onClick={() => setPaletteOpen(true)}
          aria-label={t('palette.open')}
          aria-keyshortcuts="Control+K"
        >
          <IconSearch size={16} stroke={1.75} aria-hidden="true" className="palette-trigger-icon" />
          <span>{t('palette.open')}</span>
          <kbd className="kbd">Ctrl K</kbd>
        </button>

        <div className="topbar-end">
          <div className="segmented" role="group" aria-label={t('shell.language')}>
            {(['et', 'en'] as const).map((l) => (
              <button key={l} type="button" className="segmented-item" aria-pressed={locale === l} onClick={() => setLocale(l)}>
                {l.toUpperCase()}
              </button>
            ))}
          </div>
          <DropdownMenu.Root>
            <DropdownMenu.Trigger className="button button-quiet" aria-label={`${t('shell.user')}: ${userName}`}>
              <IconUser size={16} stroke={1.75} aria-hidden="true" />
              <span className="topbar-label">{userName}</span>
            </DropdownMenu.Trigger>
            <DropdownMenu.Portal>
              <DropdownMenu.Content className="menu" align="end" sideOffset={4}>
                <DropdownMenu.Label className="menu-label">
                  <span className="menu-user-name">{userName}</span>
                  {userEmail && userEmail !== userName && <span className="menu-detail">{userEmail}</span>}
                </DropdownMenu.Label>
                <DropdownMenu.Item className="menu-item" onSelect={() => navigate('/signout')}>
                  <IconLogout size={14} stroke={1.75} aria-hidden="true" />
                  <span>{t('auth.signOut')}</span>
                </DropdownMenu.Item>
              </DropdownMenu.Content>
            </DropdownMenu.Portal>
          </DropdownMenu.Root>
        </div>
      </header>

      <div className="frame">
        <nav className="sidebar" aria-label={t('shell.mainNav')}>
          <NavLinks sections={sections} current={currentList} open={openSections} onToggle={toggleSection} />
        </nav>
        <main id="main" className="content" tabIndex={-1}>
          {archiveMove && <ArchiveMoveNotice move={archiveMove} onClose={dismissArchiveMove} />}
          {isArchived(company) && <ArchivedBanner mayUnarchive={commandInfo.isAvailable(UNARCHIVE)} />}
          {/* Remount pages on company switch so nothing from the previous company stays on screen. */}
          <ErrorBoundary key={`page-${company.id}-${location.pathname}`} fallback={<p className="notice notice-danger" role="alert">{t('app.renderFailed')}</p>}>
            <AskFirstContext.Provider value={askPlace}>
              <Outlet key={company.id} />
            </AskFirstContext.Provider>
          </ErrorBoundary>
        </main>
      </div>

      <ErrorBoundary fallback={null}>
        <CommandPalette open={paletteOpen} onOpenChange={setPaletteOpen} actions={actions} />
      </ErrorBoundary>
    </div>
    </CommandInfoContext.Provider>
    </RuleProvidersContext.Provider>
    </EventLabelsContext.Provider>
    </ServerTextContext.Provider>
  );
}
