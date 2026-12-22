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
 * A tenant without a company (#698): a normal state, not a load failure. A person who may create a company gets the
 * `company.create` form, generated from its contract and run without a company; anyone else is told there is no
 * company yet and that an administrator creates the first one.
 */
export function FirstCompany({ catalog, client, canCreate, onCreated }: FirstCompanyProps) {
  const { t, text } = useI18n();
  const command = canCreate ? catalog.commands.find((c) => c.name === CREATE_COMPANY) : undefined;
  if (!command) {
    return (
      <div className="app-status" role="status">
        <p>{t('firstCompany.ask')}</p>
      </div>
    );
  }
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
