import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import type { ApiClient, Company } from '../api/client';
import { ApiError, changesContracts, HttpApiClient } from '../api/http';
import { useAuth } from '../auth/AuthProvider';
import { operationPermittedBy, permittedBy } from '../auth/permissions';
import type { ContractCatalog } from '../contracts/types';
import { useI18n } from '../i18n';
import { cachedResolver, PrincipalProvider } from '../records/principals';
import { validateView, type ViewDefinition } from '../views/viewDefinition';
import { byName, currentCompany, firstActive } from './companies';
import { CREATE_COMPANY, FirstCompany } from './FirstCompany';

const COMPANY_KEY = 'newday.company';

/**
 * The app moved the person after the company they were in was archived (spec company-archive CA53): the names of the
 * archived company and of the company they are now in, for the notice.
 */
export interface ArchiveMove {
  archived: string;
  now: string;
}

export interface Session {
  client: ApiClient;
  catalog: ContractCatalog;
  views: ViewDefinition[];
  /**
   * Every company the person may see, archived ones too (each row's `archived`), by name (`byName`, spec company-archive
   * CA49, CA57). A test session may give them in any order.
   */
  companies: Company[];
  /** The company the app is in; it may be archived (CA51, CA56). */
  company: Company;
  switchCompany: (id: string) => void;
  /** The localized label of a contract name, or the name itself. */
  commandLabel: (name: string) => string;
  /** The signed-in user's scopes (always set by SessionProvider; optional for test sessions). */
  userScopes?: readonly string[];
  /**
   * Whether the user may run a command in the active company: it is in the catalogue and in the server's list for the
   * company (`GET /me/commands`, ui-permissions U66); when that read fails, their scopes cover it (explain-palette-et
   * decision 10). Always set by SessionProvider; a test session without it offers every catalogue command.
   */
  permitted?: (name: string) => boolean;
  /**
   * Whether the user may use a route operation that is not a command (`attachment.upload`, spec file-upload decision
   * 12): the server's list for the company decides. Always set by SessionProvider; a test session without it offers it.
   */
  operationPermitted?: (name: string) => boolean;
  /**
   * For commands that were found to have run in the active company, though no answer said so: reads again what they change,
   * as `client` does when it sees the answer. `own` tells that the person did it, whose answer was lost; when somebody else
   * archived the company, the app stays in it. Always set by SessionProvider.
   */
  foundCommitted?: (commands: readonly string[], own: boolean) => void;
  /**
   * The notice after an archive moved the person to another company (CA53), until they close it, move to another page
   * or switch company; null when there is none. Always set by SessionProvider; a test session without it has none.
   */
  archiveMove?: ArchiveMove | null;
  /** Closes the notice of `archiveMove`. */
  dismissArchiveMove?: () => void;
}

const SessionContext = createContext<Session | null>(null);

export function useSession(): Session {
  const value = useContext(SessionContext);
  if (!value) throw new Error('useSession must be used inside SessionProvider');
  return value;
}

interface Loaded {
  catalog: ContractCatalog;
  views: ViewDefinition[];
  companies: Company[];
}

/**
 * Views are untrusted data (an agent may have drafted one): only views that pass validateView reach
 * the navigation, the palette or a renderer. Rejected views are reported in the console.
 */
export function usableViews(views: readonly unknown[], catalog: ContractCatalog): ViewDefinition[] {
  return views.filter((view, index): view is ViewDefinition => {
    const issues = validateView(view, catalog, views);
    if (issues.length > 0) console.warn(`View #${index} was not loaded:`, issues);
    return issues.length === 0;
  });
}

/** The command that archives the company of its context (spec company-archive, CA53, CA54). */
const ARCHIVE = 'company.archive';

/**
 * Commands whose commit changes what `GET /companies` lists: the company's time zone (spec company-time-zone W8), its
 * country (spec parties section 9) and whether it is archived (spec company-archive section 6).
 */
const COMPANY_CHANGES: ReadonlySet<string> = new Set(['company.set-time-zone', 'company.set-country', ARCHIVE, 'company.unarchive']);

/** The one of `commands` that changes the company list: the archive when it is among them, as it decides where the app goes next. */
function companyChange(commands: readonly string[]): string | undefined {
  return commands.includes(ARCHIVE) ? ARCHIVE : commands.find((command) => COMPANY_CHANGES.has(command));
}

/**
 * `client` with one addition: when a command of COMPANY_CHANGES commits, by itself or because a person approved it
 * (`alsoRan`), `onCompaniesChanged` runs once with the command's name (`companyChange`) and the company it ran in. Every
 * other call goes to `client` unchanged.
 */
export function refreshingCompanies(client: ApiClient, onCompaniesChanged: (command: string, companyId: string) => void): ApiClient {
  return new Proxy(client, {
    get(target, property, receiver) {
      if (property === 'execute') {
        return async (...args: Parameters<ApiClient['execute']>) => {
          const outcome = await target.execute(...args);
          const change = outcome.status === 'committed' ? companyChange([args[0], ...(outcome.alsoRan ?? [])]) : undefined;
          if (change) onCompaniesChanged(change, args[2]);
          return outcome;
        };
      }
      const value: unknown = Reflect.get(target, property, receiver);
      return typeof value === 'function' ? (value as (...a: unknown[]) => unknown).bind(target) : value;
    },
  });
}

/** Loads the contract metadata, views and companies once the person is signed in. */
export function SessionProvider({ apiBaseUrl, children }: { apiBaseUrl: string; children: ReactNode }) {
  const { service, signInAgain, user } = useAuth();
  const userScopes = user?.scopes;
  const { t, text, locale } = useI18n();
  const [loaded, setLoaded] = useState<Loaded | null>(null);
  // The views as the server sent them, so a new catalog (FF43) validates them again.
  const rawViews = useRef<readonly unknown[]>([]);
  // A feature switched on or off changes the tenant's contracts: the palette and forms follow without a reload.
  const contractsChanged = useCallback(
    (catalog: ContractCatalog) => setLoaded((previous) => (previous ? { ...previous, catalog, views: usableViews(rawViews.current, catalog) } : previous)),
    [],
  );
  const client = useMemo<ApiClient>(
    () =>
      new HttpApiClient({
        baseUrl: apiBaseUrl,
        getToken: async () => (await service.getUser())?.accessToken ?? null,
        // A rejected token: sign in again here and come back (RequireAuth keeps the page as returnTo).
        // Never end-session or revocation: that is Sign out, which the person chooses.
        onUnauthorized: () => {
          void signInAgain();
        },
        onContractsChanged: contractsChanged,
      }),
    [apiBaseUrl, service, signInAgain, contractsChanged],
  );

  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [companyId, setCompanyId] = useState<string | null>(() => window.localStorage.getItem(COMPANY_KEY));
  const [archiveMove, setArchiveMove] = useState<ArchiveMove | null>(null);
  // The company whose command list failed to load (see myCommands below).
  const [listFailedFor, setListFailedFor] = useState<string | null>(null);

  const switchCompany = useCallback((id: string) => {
    setCompanyId(id);
    setListFailedFor(null);
    setArchiveMove(null);
    window.localStorage.setItem(COMPANY_KEY, id);
  }, []);
  const dismissArchiveMove = useCallback(() => setArchiveMove(null), []);

  // What the list callback needs from the latest render: the company the app is in and the order by name.
  const current = useRef<{ company: Company | undefined; locale: typeof locale }>({ company: undefined, locale });

  // The client the app uses: after a committed company change the companies are fetched again, so "today" in forms
  // follows a new time zone (spec company-time-zone W8) and an archive or unarchive shows at once (company-archive
  // section 6). After an archive of the company the app is in, the app moves to the first active company by name,
  // remembers it and says so (CA53); with no other active company it stays, remembered, and shows the banner (CA54). It
  // stays too when it was not the person's `own` doing: what they look at is in that company (approval-review-card RVA44).
  const companiesChanged = useCallback(
    (command: string, commandCompany: string, own = true) => {
      client.listCompanies().then(
        (companies) => {
          if (companies.length === 0) return;
          setLoaded((loadedNow) => (loadedNow ? { ...loadedNow, companies } : loadedNow));
          const { company: was, locale: order } = current.current;
          if (!own || command !== ARCHIVE || was === undefined || was.id !== commandCompany) return;
          const next = firstActive(companies, order, commandCompany);
          switchCompany(next?.id ?? commandCompany);
          if (next) setArchiveMove({ archived: companies.find((c) => c.id === commandCompany)?.name ?? was.name, now: next.name });
        },
        () => undefined,
      );
    },
    [client, switchCompany],
  );
  const sessionClient = useMemo(() => refreshingCompanies(client, companiesChanged), [client, companiesChanged]);

  useEffect(() => {
    let live = true;
    setFailed(false);
    Promise.all([client.getContracts(), client.getViews(), client.listCompanies()]).then(
      ([catalog, views, companies]) => {
        if (!live) return;
        rawViews.current = views;
        setLoaded({ catalog, views: usableViews(views, catalog), companies });
      },
      () => live && setFailed(true),
    );
    return () => {
      live = false;
    };
  }, [client, attempt]);

  // What the person may run, per company (ui-permissions U66, U67, U80, U81). A list (or null: the server has no such
  // read, 404, so the scope rule decides) is kept per company. A transient failure (5xx, network) is not kept: it
  // permits nothing and is asked again on the next switch to that company, or on Try again of the first load.
  const [myCommands, setMyCommands] = useState<{ client: ApiClient; lists: Map<string, string[] | null> }>(() => ({ client, lists: new Map() }));
  const lists = myCommands.client === client ? myCommands.lists : null;
  // The company the app is in (company-archive CA56-CA58): the remembered one, archived or not; else the first active
  // one by name; else the first archived one by name.
  const active = loaded ? currentCompany(loaded.companies, companyId, locale) : undefined;
  const activeId = active?.id;
  useEffect(() => {
    current.current = { company: active, locale };
  }, [active, locale]);
  const known = activeId !== undefined && lists?.has(activeId) === true;
  const listFailed = activeId !== undefined && listFailedFor === activeId;
  // undefined while the list is asked for (or after a transient failure): nothing is permitted.
  const myList = known && activeId !== undefined ? (lists?.get(activeId) ?? null) : undefined;
  // Loading is for the first load only: once a first list has answered (a list or a 404), the app stays mounted, also
  // on a company switch (U80). A transient failure of the first read shows the load-failure notice with Try again.
  const [listed, setListed] = useState(false);

  useEffect(() => {
    if (activeId === undefined || known || listFailed) return;
    let live = true;
    const store = (list: string[] | null) => {
      if (!live) return;
      setListed(true);
      setMyCommands((current) => {
        const next = new Map(current.client === client ? current.lists : []);
        next.set(activeId, list);
        return { client, lists: next };
      });
    };
    if (!client.getMyCommands) store(null);
    else
      client.getMyCommands(activeId).then(store, (error: unknown) => {
        if (error instanceof ApiError && error.status === 404) store(null);
        else if (live) setListFailedFor(activeId);
      });
    return () => {
      live = false;
    };
  }, [client, activeId, known, listFailed]);

  const value = useMemo<Session | null>(() => {
    if (!loaded || !active || !listed) return null;
    const scopes = userScopes ?? [];
    return {
      client: sessionClient,
      ...loaded,
      companies: byName(loaded.companies, locale),
      company: active,
      switchCompany,
      foundCommitted: (commands, own) => {
        const change = companyChange(commands);
        if (change) companiesChanged(change, active.id, own);
        // A failed read keeps the contracts it has, as after an answer.
        if (commands.some(changesContracts)) client.getContracts().then(contractsChanged, () => undefined);
      },
      archiveMove,
      dismissArchiveMove,
      commandLabel: (name) => {
        const { commands, messages } = loaded.catalog;
        const label = commands.find((c) => c.name === name)?.label ?? messages?.commands?.[name];
        return label ? text(label) : name;
      },
      userScopes: scopes,
      // Until the company's list answers, nothing is offered (no buttons that would vanish a moment later).
      permitted: permittedBy(loaded.catalog.commands, scopes, myList === undefined ? [] : myList),
      operationPermitted: operationPermittedBy(myList === undefined ? [] : myList),
    };
  }, [loaded, active, locale, client, sessionClient, switchCompany, companiesChanged, contractsChanged, archiveMove, dismissArchiveMove, text, userScopes, myList, listed]);

  // Names of people and agents (ADR 0009 item 2): one request per id per company, cached for the session.
  const activeCompany = value?.company.id;
  const resolvePrincipal = useMemo(
    () => (activeCompany ? cachedResolver((id) => client.getPrincipal(id, activeCompany)) : null),
    [client, activeCompany],
  );

  // No company the person can work in (#698) is not a failure: the list is the person's own, so there may be companies they
  // have no access to. One is created here, or the person is told who can help (and may try again or sign out).
  if (!failed && loaded && loaded.companies.length === 0) {
    return (
      <FirstCompany
        catalog={loaded.catalog}
        client={client}
        canCreate={permittedBy(loaded.catalog.commands, userScopes ?? [], null)(CREATE_COMPANY)}
        onCreated={(created) => {
          if (created) switchCompany(created);
          // The app opens with the new company once the list has it; a failed read is the load failure with Try again.
          client.listCompanies().then(
            (companies) => setLoaded((loadedNow) => (loadedNow ? { ...loadedNow, companies } : loadedNow)),
            () => setFailed(true),
          );
        }}
      />
    );
  }
  if (failed || (!listed && listFailed)) {
    return (
      <div className="app-status" role="alert">
        <p>{t('app.loadFailed')}</p>
        <button
          type="button"
          className="button"
          onClick={() => {
            setListFailedFor(null);
            setAttempt((a) => a + 1);
          }}
        >
          {t('app.retry')}
        </button>
      </div>
    );
  }
  if (!value || !resolvePrincipal) return <p className="app-status">{t('app.loading')}</p>;
  return (
    <SessionContext.Provider value={value}>
      <PrincipalProvider resolve={resolvePrincipal}>{children}</PrincipalProvider>
    </SessionContext.Provider>
  );
}
