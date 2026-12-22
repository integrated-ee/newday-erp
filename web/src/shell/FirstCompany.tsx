import { Link, useInRouterContext, useLocation } from 'react-router';
import type { ApiClient } from '../api/client';
import type { CommandResult, ContractCatalog } from '../contracts/types';
import { useI18n } from '../i18n';
import { ServerTextContext } from '../i18n/serverText';
import { FormRenderer } from '../views/FormRenderer';

/** The command that creates a company. It is tenant-level: it runs without a company. */
export const CREATE_COMPANY = 'company.create';

/** The id of the company a committed `company.create` made (its event's `companyId`), when the result says. */
export function createdCompanyId(result: CommandResult): string | undefined {
  for (const event of result.events) {
    const id = event.data.companyId;
    if (typeof id === 'string' && id !== '') return id;
  }
  return undefined;
}

export interface FirstCompanyProps {
  catalog: ContractCatalog;
  client: ApiClient;
  /** The person may create a company (company.create is permitted to them). */
  canCreate: boolean;
  /** After the company was created: its id when the result names it. */
  onCreated: (companyId: string | undefined) => void;
}

/**
 * No company the person can work in (#698): a normal state, not a load failure. The list of companies is the person's
 * own, so it says nothing about the tenant: there may be companies they have no access to (review of #871). A person who
 * may create a company gets the `company.create` form, generated from its contract and run without a company; anyone
 * else is told that an administrator can create one or give them access, with Try again (the app loads again, as after
 * a failure of a page, so a company they were given since opens) and Sign out (another account).
 */
export function FirstCompany({ catalog, client, canCreate, onCreated }: FirstCompanyProps) {
  const { t, text } = useI18n();
  const command = canCreate ? catalog.commands.find((c) => c.name === CREATE_COMPANY) : undefined;
  if (!command) return <NoCompany />;
  const commandLabel = (name: string) => {
    const found = catalog.commands.find((c) => c.name === name);
    return found ? text(found.label) : name;
  };
  return (
    <ServerTextContext.Provider value={catalog.messages ?? null}>
      <main id="main" className="content first-company">
        <div className="page">
          <h1 className="page-title">{t('firstCompany.title')}</h1>
          <p>{t('firstCompany.intro')}</p>
          <FormRenderer command={command} client={client} companyId="" commandLabel={commandLabel} onDone={(result) => onCreated(createdCompanyId(result))} />
        </div>
      </main>
    </ServerTextContext.Provider>
  );
}

/** No company to work in and no right to create one: who can help, Try again and Sign out. */
function NoCompany() {
  const { t } = useI18n();
  const routed = useInRouterContext();
  return (
    <div className="app-status" role="status">
      <p>{t('firstCompany.ask')}</p>
      <p className="button-row">
        {routed ? <ReloadLink /> : <a className="button" href="/">{t('app.retry')}</a>}
        {routed ? (
          <Link className="button" to="/signout">
            {t('auth.signOut')}
          </Link>
        ) : (
          <a className="button" href="/signout">
            {t('auth.signOut')}
          </a>
        )}
      </p>
    </div>
  );
}

/** Try again: the same address loaded again, so the session reads the person's companies anew. */
function ReloadLink() {
  const { t } = useI18n();
  const { pathname, search, hash } = useLocation();
  return (
    <a className="button button-primary" href={`${pathname}${search}${hash}`}>
      {t('app.retry')}
    </a>
  );
}
