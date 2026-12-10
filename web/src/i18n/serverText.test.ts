import type { ExplainFact, MessageCatalog, TypedError } from '../contracts/types';
import { adaptCatalog, adaptError } from '../api/adapt';
import { formatDate } from '../format/date';
import { formatDecimal } from '../format/decimal';
import { factLabel, factValue, localizeError } from './serverText';

// docs/specs/explain-palette-et.md E18, E19, E27 (#242, #244): what the server says is shown in the UI language by
// its stable code, from the catalogue that comes with the UI metadata, with the error's named arguments formatted
// like the rest of the screen. The server's English message is the last resort, never a raw "{date}".

const catalog: MessageCatalog = {
  errors: {
    'period.not-open': {
      message: { en: 'No open accounting period covers {date:date}.', et: 'Kuupäeva {date:date} jaoks pole avatud raamatupidamisperioodi.' },
      nextStep: { en: 'Open the fiscal year that covers {date:date}.', et: 'Ava majandusaasta, mis hõlmab kuupäeva {date:date}.' },
    },
    'customer.name-required': { message: { en: 'The customer needs a name.', et: 'Kliendil peab olema nimi.' } },
    'invoice.quantity-invalid': { message: { en: 'The quantity must be greater than 0; got {value:number}.', et: 'Kogus peab olema suurem kui 0; sisestati {value:number}.' } },
    'invoice.amount-too-large': { message: { en: 'The total {total:amount} is too large.' } },
    'auth.missing-scope': {
      message: {
        en: 'You do not have permission to {command:command} ({scope:scope}). Ask an administrator of this company to give it to you.',
        et: 'Sul pole õigust toimingule {command:command} ({scope:scope}). Palu seda selle ettevõtte administraatorilt.',
      },
    },
    'currency.not-found': {
      message: { en: 'Currency {currency} does not exist.', et: 'Valuutat {currency} pole.' },
      nextStep: { en: 'Create the currency {currency} first.', et: 'Loo kõigepealt valuuta {currency}.' },
    },
  },
  facts: {
    'tax.treatment': { label: { en: 'Tax treatment', et: 'Maksustamise viis' }, kind: 'enum' },
    'tax.date': { label: { en: 'Tax date', et: 'Maksukuupäev' }, kind: 'date' },
    'tax.rate': { label: { en: 'Tax rate (%)', et: 'Maksumäär (%)' }, kind: 'number' },
    'posting.source-line': { label: { en: 'Document line', et: 'Dokumendi rida' }, kind: 'amount' },
    'posting.setup': { label: { en: 'Posting setup', et: 'Konteerimise seadistus' }, kind: 'text' },
    'document.due-date': { label: { en: 'Due date' }, kind: 'date' },
  },
  values: { 'tax.treatment': { normal: { en: 'Normal', et: 'Tavaline' }, 'reverse-charge': { en: 'Reverse charge' } } },
  scopes: { 'setup.admin': { en: 'Company setup', et: 'Ettevõtte seadistus' } },
};

const commandLabel = (name: string) => ({ 'account.create': 'Loo pearaamatukonto', 'company.open-fiscal-year': 'Ava majandusaasta' })[name] ?? name;

const notOpen: TypedError = {
  code: 'period.not-open',
  message: 'No accounting period covers the posting date 2027-01-01.',
  field: 'postingDate',
  rule: 'period-open',
  suggestion: { command: 'company.open-fiscal-year', reason: 'Open a period covering 2027-01-01.' },
  args: { date: '2027-01-01' },
};

const fact = (code: string, value: string, label = `server ${code}`): ExplainFact => ({ code, label, value, source: 'x/y' });

describe('localizeError (E18)', () => {
  it('Estonian: the catalogue text with the date as dd.mm.yyyy, and the Estonian next step', () => {
    const shown = localizeError(notOpen, catalog, 'et', { commandLabel });
    expect(shown.message).toBe('Kuupäeva 01.01.2027 jaoks pole avatud raamatupidamisperioodi.');
    expect(shown.nextStep).toBe('Ava majandusaasta, mis hõlmab kuupäeva 01.01.2027.');
    expect(shown.message).not.toContain('2027-01-01');
  });

  it('English: the catalogue text with the English date format, not the server wording', () => {
    const shown = localizeError(notOpen, catalog, 'en');
    expect(shown.message).toBe(`No open accounting period covers ${formatDate('2027-01-01', 'en')}.`);
    expect(shown.nextStep).toBe(`Open the fiscal year that covers ${formatDate('2027-01-01', 'en')}.`);
  });

  it('numbers in arguments are formatted for the locale', () => {
    const error: TypedError = { code: 'invoice.quantity-invalid', message: 'The quantity must be greater than 0 …; got -2.5.', field: 'lines[0].quantity', args: { value: '-2.5' } };
    expect(localizeError(error, catalog, 'et').message).toBe(`Kogus peab olema suurem kui 0; sisestati ${formatDecimal('-2.5', 'et')}.`);
    expect(formatDecimal('-2.5', 'et')).toContain(',');
  });

  it('a code without an Estonian text shows the English text, formatted for Estonian', () => {
    const error: TypedError = { code: 'invoice.amount-too-large', message: 'Too large.', args: { total: '1234.50' } };
    expect(localizeError(error, catalog, 'et').message).toBe(`The total ${formatDecimal('1234.50', 'et')} is too large.`);
  });

  it('an error without arguments in its text needs no args', () => {
    const error: TypedError = { code: 'customer.name-required', message: 'The customer needs a name.', field: 'name' };
    expect(localizeError(error, catalog, 'et')).toEqual({ message: 'Kliendil peab olema nimi.', nextStep: null });
  });

  // Amended after the review of #272 (spec decision 7): an Estonian screen never shows the suggestion's English
  // reason; without an Estonian next step it names the suggested command in a neutral Estonian sentence.
  it('a code the catalogue does not know shows the server message; its next step is neutral in Estonian, the reason in English', () => {
    const error: TypedError = { code: 'brand.new-code', message: 'Something new happened.', suggestion: { command: 'x.y', reason: 'Do x.' } };
    expect(localizeError(error, catalog, 'et')).toEqual({ message: 'Something new happened.', nextStep: 'Soovitatud toiming: x.y.' });
    expect(localizeError(error, null, 'et')).toEqual({ message: 'Something new happened.', nextStep: 'Soovitatud toiming: x.y.' });
    expect(localizeError(error, catalog, 'et', { commandLabel: () => 'Tee x' }).nextStep).toBe('Soovitatud toiming: Tee x.');
    expect(localizeError(error, catalog, 'en')).toEqual({ message: 'Something new happened.', nextStep: 'Do x.' });
  });

  it('a missing argument falls back to the server message, never a raw placeholder, and to a neutral Estonian next step', () => {
    const { args: _ignored, ...withoutArgs } = notOpen;
    const shown = localizeError(withoutArgs, catalog, 'et', { commandLabel });
    expect(shown.message).toBe(notOpen.message);
    expect(shown.nextStep).toBe('Soovitatud toiming: Ava majandusaasta.');
    expect(shown.message).not.toMatch(/\{\w+(:\w+)?\}/);
    expect(localizeError(withoutArgs, catalog, 'en').nextStep).toBe(notOpen.suggestion!.reason);
  });

  it('an error with a suggestion but no catalogue next step: a neutral Estonian sentence, never the English reason', () => {
    const error: TypedError = { code: 'customer.name-required', message: 'm', suggestion: { command: 'customer.update', reason: 'Name the customer.' } };
    expect(localizeError(error, catalog, 'et', { commandLabel: () => 'Muuda klienti' }).nextStep).toBe('Soovitatud toiming: Muuda klienti.');
    expect(localizeError(error, catalog, 'en').nextStep).toBe('Name the customer.');
  });

  it('the catalogue next step wins in every language, also without placeholders', () => {
    const error: TypedError = {
      code: 'setup.missing-posting-setup',
      message: "There is no general posting setup for business group 'DOMESTIC' and product group 'GOODS'.",
      suggestion: { command: 'posting.set-general-setup', reason: 'Set the sales account for business group DOMESTIC and product group GOODS.' },
    };
    const withGeneric: MessageCatalog = {
      ...catalog,
      errors: { 'setup.missing-posting-setup': { message: { en: 'The posting setup is missing.', et: 'Konteerimisseadistus puudub.' }, nextStep: { en: 'Set it up.', et: 'Seadista see.' } } },
    };
    expect(localizeError(error, withGeneric, 'en')).toEqual({ message: 'The posting setup is missing.', nextStep: 'Set it up.' });
    expect(localizeError(error, withGeneric, 'et')).toEqual({ message: 'Konteerimisseadistus puudub.', nextStep: 'Seadista see.' });
  });

  // Review of #272, round 2: English shows the catalogue sentence too, never the server's technical wording.
  it('English: the catalogue text of auth.not-permitted and auth.no-membership, not the server message', () => {
    const auth: MessageCatalog = {
      ...catalog,
      errors: {
        'auth.not-permitted': {
          message: {
            en: 'Your role in this company does not allow this action. Ask an administrator of this company.',
            et: 'Sinu roll selles ettevõttes ei luba seda toimingut. Pöördu selle ettevõtte administraatori poole.',
          },
        },
        'auth.no-membership': {
          message: { en: 'You no longer have access to this organisation.', et: 'Sul pole enam juurdepääsu sellele organisatsioonile.' },
        },
      },
    };
    const notPermitted: TypedError = {
      code: 'auth.not-permitted',
      message: "No role of the caller in company 3fa85f64-5717-4562-b3fc-2c963f66afa6 allows 'sales.post-invoice'.",
    };
    const noMembership: TypedError = { code: 'auth.no-membership', message: 'The token subject has no active membership in tenant 1.' };
    expect(localizeError(notPermitted, auth, 'en').message).toBe('Your role in this company does not allow this action. Ask an administrator of this company.');
    expect(localizeError(noMembership, auth, 'en').message).toBe('You no longer have access to this organisation.');
    expect(localizeError(notPermitted, auth, 'et').message).toBe('Sinu roll selles ettevõttes ei luba seda toimingut. Pöördu selle ettevõtte administraatori poole.');
  });

  it('English: a catalogue text without placeholders is shown, not the server message', () => {
    const error: TypedError = { code: 'customer.name-required', message: "Customer 'C-9' needs a name.", field: 'name' };
    expect(localizeError(error, catalog, 'en').message).toBe('The customer needs a name.');
  });

  it('square brackets around text that names no argument are shown as written', () => {
    const bracketed: MessageCatalog = { ...catalog, errors: { 'x.literal': { message: { en: 'Use [Ctrl] and {key}.', et: 'Kasuta [Ctrl] ja {key}.' } } } };
    const error: TypedError = { code: 'x.literal', message: 'm', args: { key: 'K' } };
    expect(localizeError(error, bracketed, 'en').message).toBe('Use [Ctrl] and K.');
    expect(localizeError(error, bracketed, 'et').message).toBe('Kasuta [Ctrl] ja K.');
  });

  it('an optional part [...] is shown only when the error has every argument it names', () => {
    const withOptional: MessageCatalog = {
      ...catalog,
      errors: {
        'account.not-found': {
          message: { en: 'Account[ {account}] does not exist.', et: 'Kontot[ {account}] pole.' },
          nextStep: { en: 'Create account[ {account}] first.', et: 'Loo kõigepealt konto[ {account}].' },
        },
        'period.closed': {
          message: { en: 'The period {from:date}–{to:date} is closed.', et: 'Periood {from:date}–{to:date} on suletud.' },
          nextStep: {
            en: 'Reopen the period {from:date}–{to:date}[, or use {firstOpen:date}, the first open date after it].',
            et: 'Ava periood {from:date}–{to:date} uuesti[ või kasuta kuupäeva {firstOpen:date}, mis on esimene avatud kuupäev pärast seda].',
          },
        },
      },
    };
    const suggestion = { command: 'account.create', reason: 'Create the account first.' };
    const named: TypedError = { code: 'account.not-found', message: "Account '9999' does not exist.", suggestion, args: { account: '9999' } };
    expect(localizeError(named, withOptional, 'et')).toEqual({ message: 'Kontot 9999 pole.', nextStep: 'Loo kõigepealt konto 9999.' });
    expect(localizeError(named, withOptional, 'en')).toEqual({ message: 'Account 9999 does not exist.', nextStep: 'Create account 9999 first.' });
    const unnamed: TypedError = { code: 'account.not-found', message: "Account '' does not exist.", suggestion };
    expect(localizeError(unnamed, withOptional, 'et')).toEqual({ message: 'Kontot pole.', nextStep: 'Loo kõigepealt konto.' });

    const closed = (args: Record<string, string>): TypedError => ({
      code: 'period.closed',
      message: 'm',
      suggestion: { command: 'period.reopen', reason: 'r' },
      args,
    });
    const period = { date: '2026-10-15', from: '2026-10-01', to: '2026-10-31' };
    expect(localizeError(closed({ ...period, firstOpen: '2026-11-01' }), withOptional, 'et').nextStep).toBe(
      'Ava periood 01.10.2026–31.10.2026 uuesti või kasuta kuupäeva 01.11.2026, mis on esimene avatud kuupäev pärast seda.',
    );
    expect(localizeError(closed(period), withOptional, 'et').nextStep).toBe('Ava periood 01.10.2026–31.10.2026 uuesti.');
    expect(localizeError(closed(period), withOptional, 'en').nextStep).not.toMatch(/[[\]{}]/);
  });

  it('plain {name} placeholders are filled as given', () => {
    const error: TypedError = { code: 'currency.not-found', message: 'Currency GBP does not exist.', suggestion: { command: 'currency.create', reason: 'r' }, args: { currency: 'GBP' } };
    expect(localizeError(error, catalog, 'et')).toEqual({ message: 'Valuutat GBP pole.', nextStep: 'Loo kõigepealt valuuta GBP.' });
  });

  it('E27: the missing-permission refusal names the command and the permission by their labels, no jargon', () => {
    const error: TypedError = {
      code: 'auth.missing-scope',
      message: "The command 'account.create' needs the scope 'setup.admin', which the token does not carry.",
      rule: 'setup.admin',
      args: { command: 'account.create', scope: 'setup.admin' },
    };
    const et = localizeError(error, catalog, 'et', { commandLabel }).message;
    expect(et).toBe('Sul pole õigust toimingule Loo pearaamatukonto (Ettevõtte seadistus). Palu seda selle ettevõtte administraatorilt.');
    const en = localizeError(error, catalog, 'en', { commandLabel: () => 'Create G/L account' }).message;
    expect(en).toBe('You do not have permission to Create G/L account (Company setup). Ask an administrator of this company to give it to you.');
    for (const text of [et, en]) {
      expect(text).not.toMatch(/token|scope|setup\.admin|account\.create/i);
    }
  });
});

describe('factLabel and factValue (E19)', () => {
  it('labels come from the catalogue in the UI language, else English, else the server label', () => {
    expect(factLabel(fact('tax.rate', '24'), catalog, 'et')).toBe('Maksumäär (%)');
    expect(factLabel(fact('tax.rate', '24'), catalog, 'en')).toBe('Tax rate (%)');
    expect(factLabel(fact('document.due-date', '2026-11-19'), catalog, 'et')).toBe('Due date');
    expect(factLabel(fact('module.unknown', 'v', 'Server label'), catalog, 'et')).toBe('Server label');
    expect(factLabel(fact('tax.rate', '24', 'Tax rate (%)'), null, 'et')).toBe('Tax rate (%)');
  });

  it('enum values read as their labels; an unknown value as given', () => {
    expect(factValue(fact('tax.treatment', 'normal'), catalog, 'et')).toBe('Tavaline');
    expect(factValue(fact('tax.treatment', 'normal'), catalog, 'en')).toBe('Normal');
    expect(factValue(fact('tax.treatment', 'reverse-charge'), catalog, 'et')).toBe('Reverse charge');
    expect(factValue(fact('tax.treatment', 'exempt'), catalog, 'et')).toBe('exempt');
  });

  it('dates, numbers and amounts are formatted for the locale; text stays as it is', () => {
    expect(factValue(fact('tax.date', '2026-11-05'), catalog, 'et')).toBe('05.11.2026');
    expect(factValue(fact('posting.source-line', '1234.50'), catalog, 'et')).toBe(formatDecimal('1234.50', 'et'));
    expect(factValue(fact('posting.source-line', '300.00'), catalog, 'et')).toBe('300,00');
    expect(factValue(fact('tax.rate', '9.5'), catalog, 'et')).toBe('9,5');
    expect(factValue(fact('posting.setup', 'DOMESTIC × SERVICES'), catalog, 'et')).toBe('DOMESTIC × SERVICES');
    expect(factValue(fact('module.unknown', '2026-11-05'), null, 'en')).toBe('2026-11-05');
  });
});

describe('the catalogue and args on the wire', () => {
  it('adaptCatalog keeps the messages of GET /contracts', () => {
    const adapted = adaptCatalog({ version: 'v1', commands: [], queries: [], messages: catalog });
    expect(adapted.messages).toEqual(catalog);
  });

  it('adaptError keeps the named arguments', () => {
    const adapted = adaptError({ code: 'period.not-open', message: 'm', field: 'postingDate', args: { date: '2027-01-01' } });
    expect(adapted?.args).toEqual({ date: '2027-01-01' });
  });
});
