import { screen, within } from '@testing-library/react';
import type { MessageCatalog, TypedError } from '../contracts/types';
import { ServerTextContext } from '../i18n/serverText';
import { renderIn } from '../test/render';
import { CommandInfoContext, type CommandInfo } from './commandInfo';
import { ErrorDisplay } from './index';

// docs/specs/explain-palette-et.md E18 and E26 (#242, #244): a refusal on screen speaks the UI language (message and
// next step from the catalogue, the date as the screen shows dates) and offers the next step's button only when the
// user may run that command.

const catalog: MessageCatalog = {
  errors: {
    'period.not-open': {
      message: { en: 'No open accounting period covers {date:date}.', et: 'Kuupäeva {date:date} jaoks pole avatud raamatupidamisperioodi.' },
      nextStep: { en: 'Open the fiscal year that covers {date:date}.', et: 'Ava majandusaasta, mis hõlmab kuupäeva {date:date}.' },
    },
  },
  facts: {},
  values: {},
  scopes: {},
};

const notOpen: TypedError = {
  code: 'period.not-open',
  message: 'No accounting period covers the posting date 2027-01-01.',
  field: 'postingDate',
  rule: 'period-open',
  suggestion: { command: 'company.open-fiscal-year', reason: 'Open a period covering 2027-01-01.' },
  args: { date: '2027-01-01' },
};

function renderError(available: boolean) {
  const info: CommandInfo = { label: (c) => (c === 'company.open-fiscal-year' ? 'Ava majandusaasta' : c), isAvailable: () => available };
  return renderIn(
    <ServerTextContext.Provider value={catalog}>
      <CommandInfoContext.Provider value={info}>
        <ErrorDisplay variant="summary" errors={[notOpen]} onSuggestion={() => {}} />
      </CommandInfoContext.Provider>
    </ServerTextContext.Provider>,
    'et',
  );
}

describe('ErrorDisplay in Estonian (E18)', () => {
  it('shows the Estonian message and next step with dd.mm.yyyy dates, and no English or ISO date', () => {
    renderError(true);
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Kuupäeva 01.01.2027 jaoks pole avatud raamatupidamisperioodi.');
    expect(alert).toHaveTextContent('Järgmine samm: Ava majandusaasta, mis hõlmab kuupäeva 01.01.2027.');
    expect(alert).not.toHaveTextContent('No accounting period');
    expect(alert).not.toHaveTextContent('Open a period');
    expect(alert).not.toHaveTextContent('2027-01-01');
    expect(within(alert).getByRole('button', { name: 'Ava majandusaasta' })).toBeInTheDocument();
  });

  it('E26: the next step is told without a button when the user may not run its command', () => {
    renderError(false);
    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Ava majandusaasta, mis hõlmab kuupäeva 01.01.2027.');
    expect(within(alert).queryByRole('button')).not.toBeInTheDocument();
  });

  it('without a catalogue (an older server) the server message is shown as before', () => {
    renderIn(<ErrorDisplay variant="summary" errors={[notOpen]} />, 'et');
    expect(screen.getByRole('alert')).toHaveTextContent('No accounting period covers the posting date 2027-01-01.');
  });
});
